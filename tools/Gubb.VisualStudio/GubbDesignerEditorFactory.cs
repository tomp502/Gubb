using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Linq;
using Gubb.Designer.CanvasProtocol;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.Design.Serialization;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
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
    public int Close() => VSConstants.S_OK;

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
            }
            else if (existing is IVsTextBufferProvider bufferProvider)
            {
                int bufferResult = bufferProvider.GetTextBuffer(out lines);
                if (bufferResult < 0)
                    return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
                primaryDocData = existing;
            }
            else
            {
                return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
            }
        }
        else
        {
            if (_oleSite is null)
                return VSConstants.E_FAIL;
            object adaptedBuffer = _adapters.CreateVsTextBufferAdapter(_oleSite);
            lines = adaptedBuffer as IVsTextLines ?? throw new InvalidOperationException("Visual Studio did not create an editable text buffer.");
            primaryDocData = lines;
        }

        GubbDesignerDocumentPane pane;
        try
        {
            pane = new GubbDesignerDocumentPane(_package, _adapters, _undoHistories, _oleSite!, hierarchy, itemId, documentMoniker, lines, primaryDocData);
        }
        catch (Exception ex)
        {
            ActivityLog.LogError("Gubb Designer", ex.ToString());
            return VSConstants.E_FAIL;
        }
        if (existingDocData != IntPtr.Zero)
            Marshal.AddRef(existingDocData);
        try
        {
            docView = Marshal.GetIUnknownForObject(pane);
            docData = existingDocData != IntPtr.Zero ? existingDocData : Marshal.GetIUnknownForObject(lines);
        }
        catch
        {
            if (existingDocData != IntPtr.Zero)
                Marshal.Release(existingDocData);
            throw;
        }
        caption = string.Empty;
        commandUi = VSConstants.GUID_TextEditorFactory;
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
    private readonly IVsHierarchy _hierarchy;
    private readonly uint _itemId;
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
    private bool _htmlSourceLoadQueued;
    private bool _closed;
    public DesignerSurface? Surface => _surface;
    public string FormPath => _formPath;

    public bool NavigateToCssDeclaration(string path, int line, int column, out string failure)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        failure = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || line < 1 || column < 1)
        {
            failure = "The CSS declaration has no usable source location.";
            return false;
        }

        if (_surface?.Mode == DesignerViewMode.Design)
            _surface.SetMode(DesignerViewMode.Split);

        SourceTab tab = GetOrCreateCssTab(path);
        SelectSource(tab);
        if (tab.Source is null || !tab.Source.TryNavigateTo(line, column, _adapters, out failure))
            return false;
        return true;
    }

    public bool ApplySharedCssEdit(long frameId, int nodeIndex, CanvasSharedCssEdit edit,
        Func<bool> targetIsActive, Action<bool, string> completed)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        SourceTab tab = GetOrCreateCssTab(edit.Path);
        SelectSource(tab);
        ITextBuffer? buffer = tab.Source?.GetTextBuffer(_adapters);
        if (buffer is null || _surface is null)
        {
            completed(false, "Visual Studio did not provide the open CSS editor buffer. No source was changed.");
            return false;
        }

        _surface.ApplySharedCssPropertyEdit(frameId, nodeIndex, edit, buffer, targetIsActive, completed);
        return true;
    }

    private SourceTab GetOrCreateCssTab(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string fullPath = Path.GetFullPath(path);
        if (!_sourceTabs.TryGetValue(fullPath, out SourceTab? tab))
        {
            tab = new SourceTab(fullPath, isHtml: false);
            _sourceTabs.Add(fullPath, tab);
            AddTab(tab);
        }

        return tab;
    }

    public GubbDesignerDocumentPane(GubbDesignerPackage package, IVsEditorAdaptersFactoryService adapters, ITextUndoHistoryRegistry undoHistories,
        OLEServiceProvider oleSite, IVsHierarchy hierarchy, uint itemId, string formPath, IVsTextLines lines, object primaryDocData) : base(null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _package = package;
        _adapters = adapters;
        _undoHistories = undoHistories;
        _oleSite = oleSite;
        _hierarchy = hierarchy;
        _itemId = itemId;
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
        _root.Children.Add(_sourceWorkspace);
        Content = _root;
        htmlTab.Source.Element.Loaded += OnHtmlSourceLoaded;
        if (TryGetProjectRoot(hierarchy, out string projectRoot))
        {
            _projectRoot = projectRoot;
        }
        else
        {
            _sourceStatus.Text = "Visual Studio did not provide the project directory needed to resolve linked CSS files.";
            _sourceContent.Children.Add(_sourceStatus);
        }
    }

    private void OnHtmlSourceLoaded(object sender, RoutedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (sender is FrameworkElement element)
            element.Loaded -= OnHtmlSourceLoaded;
        _htmlSourceLoadQueued = true;
        TryInitializeSurface();
    }

    protected override void OnClose()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_closed) return;
        _closed = true;
        if (_sourceTabs.TryGetValue(_formPath, out SourceTab? htmlTab) && htmlTab.Source is not null)
            htmlTab.Source.Element.Loaded -= OnHtmlSourceLoaded;
        _surface?.Dispose();
        _surface = null;
        foreach (SourceTab tab in _sourceTabs.Values)
            tab.Source?.Dispose();
        _sourceTabs.Clear();
        _docDataService.Dispose();
        base.OnClose();
    }

    protected override bool PreProcessMessage(ref System.Windows.Forms.Message message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_selectedSource?.Source is SourceDocument source &&
            source.Element.IsVisible && source.Element.IsKeyboardFocusWithin &&
            source.TryTranslateAccelerator(message))
            return true;

        return base.PreProcessMessage(ref message);
    }

    public void Configure(string projectRoot, IVsRunningDocumentTable? runningDocuments, IVsRunningDocumentTable4? runningDocuments4,
        ITextDocumentFactoryService? documents)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _projectRoot = Path.GetFullPath(projectRoot);
        TryInitializeSurface();
    }

    private void TryInitializeSurface()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_closed || !_htmlSourceLoadQueued || _surface is not null || string.IsNullOrEmpty(_projectRoot))
            return;

        _htmlSourceLoadQueued = false;

        SourceDocument htmlSource = _sourceTabs[_formPath].Source!;
        if (!htmlSource.TryCreateView(_adapters, out IWpfTextView? view, out string? failure))
        {
            if (failure is not null)
            {
                ActivityLog.LogError("Gubb Designer", failure);
                _sourceStatus.Text = $"Gubb Designer could not prepare the designer view. {failure}";
                _sourceStatus.VerticalAlignment = VerticalAlignment.Top;
                _sourceStatus.Background = GubbDark.SurfaceBrush;
                if (!_sourceContent.Children.Contains(_sourceStatus))
                    _sourceContent.Children.Add(_sourceStatus);
            }
            return;
        }

        _root.Children.Remove(_sourceWorkspace);
        IWpfTextView htmlView = view ?? throw new InvalidOperationException("Visual Studio reported a successful editor view lookup without returning a text view.");
        _surface = new DesignerSurface(htmlView, htmlView.TextDataModel.DocumentBuffer, _formPath, _undoHistories,
            _package.CodeBehind, _hierarchy, _itemId, _sourceWorkspace);
        _root.Children.Add(_surface.VisualElement);
        _surface.CssPathsChanged += OnCssPathsChanged;
        _surface.HtmlSourceSelectionRequested += SetHtmlSourceSelected;
        _surface.ConfigureSource(_formPath, _projectRoot, _package.RunningDocumentTable,
            _package.RunningDocumentTable as IVsRunningDocumentTable4, _adapters, _package.DocumentFactory);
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
                if (staleTab.Source is not null && staleTab.Source.IsDirty != false)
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
        ThreadHelper.ThrowIfNotOnUIThread();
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
            return new SourceDocument(path, codeWindow, uiPane, lines, element, isHtml,
                _package.DocumentFactory, _adapters, UpdateTabCaptions);
        }
        catch
        {
            uiPane.CloseUIElementPane();
            throw;
        }
    }

    private void AddTab(SourceTab source)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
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
        _sourceContent.Children.Remove(_sourceStatus);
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
        ThreadHelper.ThrowIfNotOnUIThread();
        projectRoot = string.Empty;
        if (hierarchy.GetProperty(VSConstants.VSITEMID_ROOT, (int)__VSHPROPID.VSHPROPID_ProjectDir, out object value) < 0 ||
            value is not string directory || string.IsNullOrWhiteSpace(directory))
            return false;
        projectRoot = Path.GetFullPath(directory);
        return true;
    }

    private void UpdateTabCaptions()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        foreach (SourceTab source in _sourceTabs.Values)
        {
            if (source.TabButton is null) continue;
            source.TabButton.Content = TabCaption(source);
        }
    }

    private void RemoveTab(SourceTab tab)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (ReferenceEquals(_selectedSource, tab))
            SelectSource(_sourceTabs[_formPath]);
        _sourceTabs.Remove(tab.Path);
        if (tab.TabButton is not null)
            _tabStrip.Children.Remove(tab.TabButton);
        tab.Source?.Dispose();
    }

    private static IVsTextLines GetTextLines(object docData)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (docData is IVsTextLines lines) return lines;
        if (docData is IVsTextBufferProvider provider && provider.GetTextBuffer(out IVsTextLines provided) >= 0)
            return provided;
        throw new InvalidOperationException("Visual Studio did not provide a compatible CSS text buffer.");
    }

    int IVsHasRelatedSaveItems.GetRelatedSaveTreeItems(VSSAVETREEITEM parent, uint count, VSSAVETREEITEM[] items, out uint itemCount)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ((IVsHasRelatedSaveItems)_docDataService).GetRelatedSaveTreeItems(parent, count, items, out itemCount);
    }

    protected override object GetService(Type serviceType)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (serviceType == typeof(IVsHasRelatedSaveItems)) return _docDataService;
        return base.GetService(serviceType);
    }

    public int QueryStatus(ref Guid commandGroup, uint commandCount, OLECMD[] commands, IntPtr commandText)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_selectedSource?.IsHtml == false &&
            commandGroup == VSConstants.GUID_VSStandardCommandSet97 && commandCount > 0 &&
            commands[0].cmdID == 110)
        {
            commands[0].cmdf = (uint)(OLECMDF.OLECMDF_SUPPORTED | OLECMDF.OLECMDF_ENABLED);
            return VSConstants.S_OK;
        }
        if (_selectedSource?.Source is not null)
            return _selectedSource.Source.CommandTarget.QueryStatus(ref commandGroup, commandCount, commands, commandText);
        return VSConstants.E_NOTIMPL;
    }

    public int Exec(ref Guid commandGroup, uint commandId, uint executeOptions, IntPtr input, IntPtr output)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_selectedSource?.Source is not null)
        {
            if (!_selectedSource.IsHtml && commandGroup == VSConstants.GUID_VSStandardCommandSet97 && commandId == 110)
                return SaveSelectedCss();
            int result = _selectedSource.Source.CommandTarget.Exec(ref commandGroup, commandId, executeOptions, input, output);
            UpdateTabCaptions();
            return result;
        }
        return VSConstants.E_NOTIMPL;
    }

    private int SaveSelectedCss()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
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
        private readonly IVsCodeWindow _codeWindow;
        private readonly IOleCommandTarget _commandTarget;
        private readonly IVsUIElementPane _uiPane;
        private readonly IVsTextLines _lines;
        private readonly ITextDocumentFactoryService? _documents;
        private readonly IVsEditorAdaptersFactoryService? _adapters;
        private ITextDocument? _document;
        private readonly EventHandler _dirtyStateChanged;
        private readonly Action _refreshTabs;
        public SourceDocument(string path, IVsCodeWindow codeWindow, IVsUIElementPane uiPane,
            IVsTextLines lines, FrameworkElement element, bool isHtml,
            ITextDocumentFactoryService? documents, IVsEditorAdaptersFactoryService? adapters, Action refreshTabs)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Path = path;
            _codeWindow = codeWindow;
            _uiPane = uiPane;
            _lines = lines;
            Element = element;
            IsHtml = isHtml;
            _commandTarget = codeWindow as IOleCommandTarget ?? throw new InvalidOperationException("Visual Studio's code window does not handle editor commands.");
            _documents = documents;
            _adapters = adapters;
            _refreshTabs = refreshTabs;
            _dirtyStateChanged = (_, _) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                _refreshTabs();
            };
            TryAttachDocument();
        }
        public string Path { get; }
        public FrameworkElement Element { get; }
        public bool IsHtml { get; }
        public IOleCommandTarget CommandTarget => _commandTarget;
        public bool? IsDirty => _document?.IsDirty;
        public Button? TabButton { get; set; }

        public bool TryTranslateAccelerator(System.Windows.Forms.Message message)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var nativeMessage = new Microsoft.VisualStudio.OLE.Interop.MSG
            {
                hwnd = message.HWnd,
                message = unchecked((uint)message.Msg),
                wParam = message.WParam,
                lParam = message.LParam
            };
            return _uiPane.TranslateUIElementAccelerator(new[] { nativeMessage }) == VSConstants.S_OK;
        }

        public ITextBuffer? GetTextBuffer(IVsEditorAdaptersFactoryService adapters)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            TryAttachDocument();
            return adapters.GetDocumentBuffer(_lines);
        }

        public bool TryNavigateTo(int lineNumber, int columnNumber,
            IVsEditorAdaptersFactoryService adapters, out string failure)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            failure = string.Empty;
            if (!TryCreateView(adapters, out IWpfTextView? view, out string? viewFailure) || view is null)
            {
                failure = viewFailure ?? "Visual Studio could not create the CSS editor view.";
                return false;
            }

            ITextSnapshot snapshot = view.TextBuffer.CurrentSnapshot;
            int lineIndex = Math.Min(lineNumber - 1, snapshot.LineCount - 1);
            ITextSnapshotLine line = snapshot.GetLineFromLineNumber(lineIndex);
            int position = Math.Min(line.Start.Position + columnNumber - 1, line.End.Position);
            SnapshotPoint point = new(snapshot, position);
            view.Caret.MoveTo(point);
            view.ViewScroller.EnsureSpanVisible(new SnapshotSpan(point, 0));
            view.VisualElement.Focus();
            return true;
        }

        public bool TryCreateView(IVsEditorAdaptersFactoryService adapters, out IWpfTextView? view, out string? failure)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            view = null;
            failure = null;
            int viewResult = _codeWindow.GetPrimaryView(out IVsTextView nativeView);
            if (viewResult < 0)
            {
                failure = $"Could not get the Visual Studio editor view for '{Path}' (HRESULT 0x{viewResult:X8}).";
                return false;
            }

            view = adapters.GetWpfTextView(nativeView);
            if (view is null)
            {
                failure = $"Visual Studio did not provide a WPF text view for '{Path}'.";
                return false;
            }

            TryAttachDocument(view.TextBuffer);
            return true;
        }

        private void TryAttachDocument(ITextBuffer? buffer = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_documents is null || _document is not null)
                return;

            buffer ??= _adapters?.GetDocumentBuffer(_lines);
            if (buffer is not null && _documents.TryGetTextDocument(buffer, out ITextDocument document))
            {
                _document = document;
                _document.DirtyStateChanged += _dirtyStateChanged;
                _refreshTabs();
            }
        }

        public void Dispose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_document is not null)
                _document.DirtyStateChanged -= _dirtyStateChanged;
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
