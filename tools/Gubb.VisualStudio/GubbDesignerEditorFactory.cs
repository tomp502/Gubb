using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.Design.Serialization;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using OLEServiceProvider = Microsoft.VisualStudio.OLE.Interop.IServiceProvider;

namespace Gubb.VisualStudio;

[Guid("b2f81f1c-d9f8-4cbb-bdfb-24f3bd415738")]
internal sealed class GubbDesignerEditorFactory : IVsEditorFactory
{
    private readonly GubbDesignerPackage _package;
    private readonly IVsEditorAdaptersFactoryService _adapters;
    private readonly ITextUndoHistoryRegistry _undoHistories;
    private OLEServiceProvider? _oleSite;

    public GubbDesignerEditorFactory(GubbDesignerPackage package, IVsEditorAdaptersFactoryService adapters, ITextUndoHistoryRegistry undoHistories)
    {
        _package = package;
        _adapters = adapters;
        _undoHistories = undoHistories;
    }

    public int SetSite(OLEServiceProvider psp) { _oleSite = psp; return VSConstants.S_OK; }
    public void Close() { }

    public int MapLogicalView(ref Guid logicalView, out string physicalView)
    {
        physicalView = string.Empty;
        return logicalView == VSConstants.LOGVIEWID_Primary ? VSConstants.S_OK : VSConstants.E_NOTIMPL;
    }

    public int CreateEditorInstance(uint createFlags, string documentMoniker, string physicalView, IVsHierarchy hierarchy,
        uint itemId, IntPtr existingDocData, out IntPtr docView, out IntPtr docData, out string caption,
        out Guid commandUi, out int createDocumentWindow)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        docView = IntPtr.Zero;
        docData = IntPtr.Zero;
        caption = string.Empty;
        commandUi = Guid.Empty;
        createDocumentWindow = 0;

        if (!string.IsNullOrEmpty(physicalView))
            return VSConstants.E_INVALIDARG;

        IVsTextLines lines;
        object primaryDocData;
        if (existingDocData != IntPtr.Zero)
        {
            object existing = Marshal.GetObjectForIUnknown(existingDocData);
            if (existing is IVsTextLines existingLines)
            {
                lines = existingLines;
                primaryDocData = existing;
                docData = existingDocData;
            }
            else if (existing is IVsTextBufferProvider bufferProvider)
            {
                int bufferResult = bufferProvider.GetTextBuffer(out lines);
                if (bufferResult < 0)
                    return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
                primaryDocData = existing;
                docData = existingDocData;
            }
            else
            {
                return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
            }
        }
        else
        {
            lines = _adapters.CreateVsTextBufferAdapter(_oleSite);
            primaryDocData = lines;
        }

        GubbDesignerDocumentPane pane;
        try
        {
            pane = new GubbDesignerDocumentPane(_package, _adapters, _undoHistories, _oleSite!, hierarchy, itemId, documentMoniker, lines, primaryDocData);
        }
        catch
        {
            return VSConstants.E_FAIL;
        }
        if (existingDocData != IntPtr.Zero)
            Marshal.AddRef(existingDocData);
        docView = Marshal.GetIUnknownForObject(pane);
        if (existingDocData == IntPtr.Zero)
            docData = Marshal.GetIUnknownForObject(lines);
        caption = string.Empty;
        commandUi = GubbDesignerPackage.CommandSetGuid;
        createDocumentWindow = 0;
        return VSConstants.S_OK;
    }
}

internal sealed class GubbDesignerDocumentPane : WindowPane, IOleCommandTarget, IVsHasRelatedSaveItems
{
    private readonly GubbDesignerPackage _package;
    private readonly IVsEditorAdaptersFactoryService _adapters;
    private readonly ITextUndoHistoryRegistry _undoHistories;
    private readonly string _formPath;
    private readonly OLEServiceProvider _oleSite;
    private readonly DesignerDocDataService _docDataService;
    private readonly Grid _sourceWorkspace = new();
    private readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _tabScroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Grid _sourceContent = new();
    private readonly Dictionary<string, SourceTab> _sourceTabs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _linkedCssPaths = new(StringComparer.OrdinalIgnoreCase);
    private SourceTab? _selectedSource;
    private string _projectRoot = string.Empty;
    private readonly TextBlock _sourceStatus = new() { Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap };
    private readonly Grid _root = new();
    private DesignerSurface? _surface;
    private bool _closed;
    public DesignerSurface? Surface => _surface;
    public string FormPath => _formPath;

    public GubbDesignerDocumentPane(GubbDesignerPackage package, IVsEditorAdaptersFactoryService adapters, ITextUndoHistoryRegistry undoHistories,
        OLEServiceProvider oleSite, IVsHierarchy hierarchy, uint itemId, string formPath, IVsTextLines lines, object primaryDocData) : base(null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _package = package;
        _adapters = adapters;
        _undoHistories = undoHistories;
        _oleSite = oleSite;
        _formPath = Path.GetFullPath(formPath);

        _docDataService = new DesignerDocDataService(package, hierarchy, itemId, primaryDocData);
        _sourceWorkspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _sourceWorkspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _tabStrip.Background = GubbDark.SurfaceBrush;
        _tabScroller.Content = _tabStrip;
        _sourceWorkspace.Children.Add(_tabScroller);
        Grid.SetRow(_sourceContent, 1);
        _sourceWorkspace.Children.Add(_sourceContent);
        var htmlTab = new SourceTab(_formPath, isHtml: true);
        _sourceTabs.Add(_formPath, htmlTab);
        htmlTab.Source = CreateSourceDocument(_formPath, lines, isHtml: true);
        AddTab(htmlTab);
        SelectSource(htmlTab);
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Content = _root;
        if (TryGetProjectRoot(hierarchy, out string projectRoot))
        {
            _projectRoot = projectRoot;
            _sourceWorkspace.Loaded += OnSourceWorkspaceLoaded;
        }
        else
        {
            _sourceStatus.Text = "Visual Studio did not provide the project directory needed to resolve linked CSS files.";
            _sourceContent.Children.Add(_sourceStatus);
        }
    }

    private void OnSourceWorkspaceLoaded(object sender, RoutedEventArgs args)
    {
        _sourceWorkspace.Loaded -= OnSourceWorkspaceLoaded;
        Configure(_projectRoot, _package.RunningDocumentTable,
            _package.RunningDocumentTable as IVsRunningDocumentTable4, _package.DocumentFactory);
    }

    public override int QueryClose(out bool canClose)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        canClose = true;
        if (_closed) return VSConstants.S_OK;
        // Related CSS documents participate in Visual Studio's save prompt and Save All.
        return VSConstants.S_OK;
    }

    public override void OnClose()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_closed) return;
        _closed = true;
        _surface?.Dispose();
        _surface = null;
        foreach (SourceTab tab in _sourceTabs.Values)
            tab.Source?.Dispose();
        _sourceTabs.Clear();
        _docDataService.Dispose();
        base.OnClose();
    }

    public void Configure(string projectRoot, IVsRunningDocumentTable? runningDocuments, IVsRunningDocumentTable4? runningDocuments4,
        ITextDocumentFactoryService? documents)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _projectRoot = Path.GetFullPath(projectRoot);
        if (_surface is null)
        {
            SourceDocument htmlSource = _sourceTabs[_formPath].Source!;
            _surface = new DesignerSurface(htmlSource.Host, htmlSource.Host.TextView.TextDataModel.DocumentBuffer, _formPath, _undoHistories, _sourceWorkspace);
            _root.Children.Add(_surface.VisualElement);
            _surface.CssPathsChanged += OnCssPathsChanged;
        }
        _surface.ConfigureSource(_formPath, projectRoot, runningDocuments, runningDocuments4, _adapters, documents);
        _surface.ShowDesigner();
    }

    public void SetHtmlSourceSelected()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_sourceTabs.TryGetValue(_formPath, out SourceTab? htmlTab))
            SelectSource(htmlTab);
    }

    private void OnCssPathsChanged(IReadOnlyList<string> cssPaths, bool success)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var discovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pathValue in cssPaths)
        {
            string path = Path.GetFullPath(pathValue);
            if (!_sourceTabs.TryGetValue(path, out SourceTab? tab))
            {
                tab = new SourceTab(path, isHtml: false);
                _sourceTabs.Add(path, tab);
                AddTab(tab);
            }
            discovered.Add(path);
        }
        if (success)
        {
            _linkedCssPaths.Clear();
            _linkedCssPaths.UnionWith(discovered);
            foreach (SourceTab staleTab in _sourceTabs.Values.Where(tab => !tab.IsHtml && !discovered.Contains(tab.Path)).ToArray())
            {
                if (staleTab.Source?.IsDirty == true)
                {
                    continue;
                }
                RemoveTab(staleTab);
            }
        }
        else
            _linkedCssPaths.UnionWith(discovered);
        UpdateTabCaptions();
    }

    private SourceDocument CreateSourceDocument(string path, IVsTextLines lines, bool isHtml)
    {
        var codeWindow = _adapters.CreateVsCodeWindowAdapter(_oleSite);
        Marshal.ThrowExceptionForHR(codeWindow.SetBuffer(lines));
        IVsUIElementPane uiPane = (IVsUIElementPane)codeWindow;
        Marshal.ThrowExceptionForHR(uiPane.SetUIElementSite(_oleSite));
        Marshal.ThrowExceptionForHR(uiPane.CreateUIElementPane(out object nativeElement));
        try
        {
            FrameworkElement element = nativeElement as FrameworkElement ??
                (nativeElement is IVsUIWpfElement wpf && wpf.GetFrameworkElement(out object frameworkElement) >= 0 ? frameworkElement as FrameworkElement : null) ??
                throw new InvalidOperationException($"Visual Studio returned an unsupported code window element for '{path}'.");
            Marshal.ThrowExceptionForHR(codeWindow.GetPrimaryView(out IVsTextView nativeView));
            IWpfTextViewHost host = _adapters.GetWpfTextViewHost(nativeView) ??
                throw new InvalidOperationException($"Visual Studio did not provide an editor host for '{path}'.");
            return new SourceDocument(path, codeWindow, uiPane, nativeView, host, element, isHtml,
                _package.DocumentFactory, UpdateTabCaptions);
        }
        catch
        {
            uiPane.CloseUIElementPane();
            throw;
        }
    }

    private void AddTab(SourceTab source)
    {
        var button = new Button
        {
            Content = TabCaption(source),
            Margin = new Thickness(2, 2, 0, 2),
            Padding = new Thickness(9, 4, 9, 4),
            Tag = source,
            IsEnabled = true
        };
        GubbDark.ApplyButton(button);
        button.Click += (_, _) => SelectSource((SourceTab)button.Tag);
        _tabStrip.Children.Add(button);
        source.TabButton = button;
    }

    private void SelectSource(SourceTab source)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_selectedSource?.Source is not null)
            _sourceContent.Children.Remove(_selectedSource.Source.Element);
        if (_selectedSource?.TabButton is not null)
            _selectedSource.TabButton.IsEnabled = true;
        _selectedSource = source;
        if (source.TabButton is not null)
            source.TabButton.IsEnabled = false;
        _sourceStatus.Text = string.Empty;
        if (source.Source is null)
        {
            if (!File.Exists(source.Path))
            {
                _sourceStatus.Text = $"The linked CSS file '{GetRelativePath(_projectRoot, source.Path)}' could not be found.";
                _sourceContent.Children.Add(_sourceStatus);
            }
            else
            {
                try
                {
                    DocData child = _docDataService.GetFileDocData(source.Path, FileAccess.ReadWrite, createTemplate: null);
                    IVsTextLines lines = GetTextLines(child.Data);
                    source.Source = CreateSourceDocument(source.Path, lines, isHtml: false);
                }
                catch (Exception ex)
                {
                    _sourceStatus.Text = $"Visual Studio could not open '{GetRelativePath(_projectRoot, source.Path)}'. {ex.Message}";
                    _sourceContent.Children.Add(_sourceStatus);
                }
            }
        }
        if (source.Source is not null)
            _sourceContent.Children.Add(source.Source.Element);
        _surface?.SetHtmlSourceSelected(source.IsHtml);
        UpdateTabCaptions();
    }

    private string TabCaption(SourceTab source)
    {
        string caption = source.IsHtml ? Path.GetFileName(source.Path) : GetRelativePath(_projectRoot, source.Path);
        if (source.Source?.IsDirty == true) caption += " ●";
        if (!source.IsHtml && !_linkedCssPaths.Contains(source.Path)) caption += " (unlinked)";
        return caption;
    }

    private static string GetRelativePath(string root, string path)
    {
        string rootUriValue = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var rootUri = new Uri(rootUriValue);
        var fileUri = new Uri(Path.GetFullPath(path));
        return Uri.UnescapeDataString(rootUri.MakeRelativeUri(fileUri).ToString()).Replace('/', Path.DirectorySeparatorChar);
    }

    private static bool TryGetProjectRoot(IVsHierarchy hierarchy, out string projectRoot)
    {
        projectRoot = string.Empty;
        if (hierarchy.GetProperty(VSConstants.VSITEMID_ROOT, (int)__VSHPROPID.VSHPROPID_ProjectDir, out object value) < 0 ||
            value is not string directory || string.IsNullOrWhiteSpace(directory))
            return false;
        projectRoot = Path.GetFullPath(directory);
        return true;
    }

    private void UpdateTabCaptions()
    {
        foreach (SourceTab source in _sourceTabs.Values)
        {
            if (source.TabButton is null) continue;
            source.TabButton.Content = TabCaption(source);
        }
    }

    private void RemoveTab(SourceTab tab)
    {
        if (ReferenceEquals(_selectedSource, tab))
            SelectSource(_sourceTabs[_formPath]);
        _sourceTabs.Remove(tab.Path);
        if (tab.TabButton is not null)
            _tabStrip.Children.Remove(tab.TabButton);
        tab.Source?.Dispose();
    }

    private static IVsTextLines GetTextLines(object docData)
    {
        if (docData is IVsTextLines lines) return lines;
        if (docData is IVsTextBufferProvider provider && provider.GetTextBuffer(out IVsTextLines provided) >= 0)
            return provided;
        throw new InvalidOperationException("Visual Studio did not provide a compatible CSS text buffer.");
    }

    int IVsHasRelatedSaveItems.GetRelatedSaveTreeItems(VSSAVETREEITEM parent, uint count, VSSAVETREEITEM[] items, out uint itemCount)
    {
        return ((IVsHasRelatedSaveItems)_docDataService).GetRelatedSaveTreeItems(parent, count, items, out itemCount);
    }

    public override object GetService(Type serviceType)
    {
        if (serviceType == typeof(IVsHasRelatedSaveItems)) return _docDataService;
        return base.GetService(serviceType);
    }

    public int QueryStatus(ref Guid commandGroup, uint commandCount, OLECMD[] commands, IntPtr commandText)
    {
        if (_selectedSource?.IsHtml == false &&
            commandGroup == VSConstants.GUID_VSStandardCommandSet97 && commandCount > 0 &&
            commands[0].cmdID == 110)
        {
            commands[0].cmdf = (uint)(OLECMDF.OLECMDF_SUPPORTED | OLECMDF.OLECMDF_ENABLED);
            return VSConstants.S_OK;
        }
        if (_selectedSource?.Source is not null)
            return _selectedSource.Source.CommandTarget.QueryStatus(ref commandGroup, commandCount, commands, commandText);
        return VSConstants.OLECMDERR_E_UNKNOWNGROUP;
    }

    public int Exec(ref Guid commandGroup, uint commandId, uint executeOptions, IntPtr input, IntPtr output)
    {
        if (_selectedSource?.Source is not null)
        {
            if (!_selectedSource.IsHtml && commandGroup == VSConstants.GUID_VSStandardCommandSet97 && commandId == 110)
                return SaveSelectedCss();
            int result = _selectedSource.Source.CommandTarget.Exec(ref commandGroup, commandId, executeOptions, input, output);
            UpdateTabCaptions();
            return result;
        }
        return VSConstants.OLECMDERR_E_UNKNOWNGROUP;
    }

    private int SaveSelectedCss()
    {
        IVsRunningDocumentTable? table = _package.RunningDocumentTable;
        if (table is null || _selectedSource is null)
            return VSConstants.E_FAIL;
        int findResult = table.FindAndLockDocument(0, _selectedSource.Path,
            out IVsHierarchy hierarchy, out uint itemId, out IntPtr documentData, out uint cookie);
        if (documentData != IntPtr.Zero)
            Marshal.Release(documentData);
        if (findResult < 0) return findResult;
        int saveResult = table.SaveDocuments((uint)__VSRDTSAVEOPTIONS.RDTSAVEOPT_SaveIfDirty, hierarchy, itemId, cookie);
        UpdateTabCaptions();
        return saveResult;
    }

    private sealed class SourceDocument : IDisposable
    {
        private readonly IOleCommandTarget _commandTarget;
        private readonly IVsUIElementPane _uiPane;
        private readonly ITextDocumentFactoryService? _documents;
        private readonly EventHandler<TextContentChangedEventArgs> _bufferChanged;
        private readonly Action _refreshTabs;
        public SourceDocument(string path, IVsCodeWindow codeWindow, IVsUIElementPane uiPane,
            IVsTextView nativeView, IWpfTextViewHost host, FrameworkElement element, bool isHtml,
            ITextDocumentFactoryService? documents, Action refreshTabs)
        {
            Path = path;
            _uiPane = uiPane;
            NativeView = nativeView;
            Host = host;
            Element = element;
            IsHtml = isHtml;
            _commandTarget = codeWindow as IOleCommandTarget ?? (IOleCommandTarget)nativeView;
            _documents = documents;
            _refreshTabs = refreshTabs;
            _bufferChanged = (_, _) => _refreshTabs();
            host.TextView.TextBuffer.Changed += _bufferChanged;
        }
        public string Path { get; }
        public IVsTextView NativeView { get; }
        public IWpfTextViewHost Host { get; }
        public FrameworkElement Element { get; }
        public bool IsHtml { get; }
        public IOleCommandTarget CommandTarget => _commandTarget;
        public bool IsDirty => _documents is not null &&
            _documents.TryGetTextDocument(Host.TextView.TextDataModel.DocumentBuffer, out ITextDocument document) && document.IsDirty;
        public Button? TabButton { get; set; }
        public void Dispose()
        {
            Host.TextView.TextBuffer.Changed -= _bufferChanged;
            _uiPane.CloseUIElementPane();
        }
    }

    private sealed class SourceTab
    {
        public SourceTab(string path, bool isHtml)
        {
            Path = path;
            IsHtml = isHtml;
        }
        public string Path { get; }
        public bool IsHtml { get; }
        public SourceDocument? Source { get; set; }
        public Button? TabButton { get; set; }
    }
}
