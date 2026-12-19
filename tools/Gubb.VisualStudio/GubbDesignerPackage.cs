using System;
using System.ComponentModel.Design;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Task = System.Threading.Tasks.Task;

namespace Gubb.VisualStudio;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[InstalledProductRegistration("Gubb Designer", "Open Gubb HTML forms in the Visual Studio editor", "0.1.13")]
[ProvideEditorFactory(typeof(GubbDesignerEditorFactory), 101)]
[ProvideMenuResource("Menus.ctmenu", 1)]
[ProvideToolWindow(typeof(GubbToolboxToolWindow), Style = VsDockStyle.Tabbed, Window = ToolWindowGuids.Toolbox, Orientation = ToolWindowOrientation.Left, Width = 220, Height = 380)]
[ProvideToolWindow(typeof(GubbPropertiesToolWindow), Style = VsDockStyle.Tabbed, Window = ToolWindowGuids.PropertyBrowser, Orientation = ToolWindowOrientation.Right, Width = 320, Height = 520)]
[ProvideToolWindow(typeof(GubbDocumentTreeToolWindow), Style = VsDockStyle.Tabbed, Window = ToolWindowGuids.PropertyBrowser, Orientation = ToolWindowOrientation.Right, Width = 320, Height = 520)]
[Guid(PackageGuidString)]
public sealed class GubbDesignerPackage : AsyncPackage
{
    public const string PackageGuidString = "49b2c796-4078-475d-a85b-49f2bb93f781";
    internal static readonly Guid CommandSetGuid = new("a0726243-80c1-4d6e-b03d-cb48a7e2ca42");
    private const int OpenInDesignerCommandId = 0x0100;
    private const int ShowToolboxCommandId = 0x0101;
    private const int ShowPropertiesCommandId = 0x0102;
    private const int ShowDocumentTreeCommandId = 0x0103;
    private IVsMonitorSelection? _monitorSelection;
    private IVsEditorAdaptersFactoryService? _editorAdapters;
    private ITextDocumentFactoryService? _documents;
    private IVsRunningDocumentTable? _runningDocuments;
    private IVsRunningDocumentTable4? _runningDocuments4;
    private IComponentModel? _componentModel;
    internal CSharpCodeBehindService CodeBehind { get; private set; } = null!;
    internal IComponentModel? ComponentModel => _componentModel;
    internal IVsLinkedUndoTransactionManager? LinkedUndoManager { get; private set; }
    internal ITextDocumentFactoryService? DocumentFactory => _documents;
    internal IVsRunningDocumentTable? RunningDocumentTable => _runningDocuments;

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        _monitorSelection = await GetServiceAsync(typeof(SVsShellMonitorSelection)) as IVsMonitorSelection;
        _componentModel = await GetServiceAsync(typeof(SComponentModel)) as IComponentModel;
        if (_componentModel is null)
            throw new InvalidOperationException("Visual Studio did not provide its editor component model.");
        _editorAdapters = _componentModel.GetService<IVsEditorAdaptersFactoryService>();
        if (_editorAdapters is null)
            throw new InvalidOperationException("Visual Studio did not provide its editor adapter service.");
        _documents = _componentModel.GetService<ITextDocumentFactoryService>();
        Microsoft.VisualStudio.Text.Operations.ITextUndoHistoryRegistry? undoHistories =
            _componentModel.GetService<Microsoft.VisualStudio.Text.Operations.ITextUndoHistoryRegistry>();
        if (undoHistories is null)
            throw new InvalidOperationException("Visual Studio did not provide its text undo history registry.");
        CodeBehind = new CSharpCodeBehindService(this, _editorAdapters, undoHistories);
        _runningDocuments = await GetServiceAsync(typeof(SVsRunningDocumentTable)) as IVsRunningDocumentTable;
        _runningDocuments4 = _runningDocuments as IVsRunningDocumentTable4;
        LinkedUndoManager = await GetServiceAsync(typeof(SVsLinkedUndoTransactionManager)) as IVsLinkedUndoTransactionManager;

        RegisterEditorFactory(new GubbDesignerEditorFactory(this, _editorAdapters, undoHistories));

        if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
        {
            var command = new OleMenuCommand(OpenSelectedForm, new CommandID(CommandSetGuid, OpenInDesignerCommandId));
            command.BeforeQueryStatus += UpdateCommandVisibility;
            commands.AddCommand(command);
            commands.AddCommand(new OleMenuCommand(ShowToolbox, new CommandID(CommandSetGuid, ShowToolboxCommandId)));
            commands.AddCommand(new OleMenuCommand(ShowProperties, new CommandID(CommandSetGuid, ShowPropertiesCommandId)));
            commands.AddCommand(new OleMenuCommand(ShowDocumentTree, new CommandID(CommandSetGuid, ShowDocumentTreeCommandId)));
        }
    }

    private void UpdateCommandVisibility(object sender, EventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (sender is OleMenuCommand command)
        {
            command.Visible = TryGetSelectedHtmlPath(out _, out _);
            command.Enabled = command.Visible;
        }
    }

    private void OpenSelectedForm(object sender, EventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TryGetSelectedHtmlPath(out string path, out string projectRoot))
        {
            return;
        }
        if (string.IsNullOrEmpty(projectRoot))
        {
            ShowDesignerUnavailable("Visual Studio did not provide the selected project's directory, so Gubb Designer cannot resolve its CSS files.");
            return;
        }

        try
        {
            VsShellUtilities.OpenDocumentWithSpecificEditor(this, path, GetEditorFactoryGuid(), Guid.Empty,
                out _, out _, out IVsWindowFrame windowFrame);
            Marshal.ThrowExceptionForHR(windowFrame.Show());
            if (windowFrame.GetProperty((int)__VSFPROPID.VSFPROPID_pszMkDocument, out object monikerValue) < 0 ||
                monikerValue is not string openedMoniker || !SamePath(openedMoniker, path))
            {
                ShowDesignerUnavailable("Visual Studio opened a different document from the selected form.");
                return;
            }
            if (windowFrame.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out object paneValue) < 0 ||
                paneValue is not GubbDesignerDocumentPane pane || !SamePath(pane.FormPath, path))
            {
                ShowDesignerUnavailable("Visual Studio opened the form without the Gubb Designer document pane.");
                return;
            }
            pane.Configure(projectRoot, _runningDocuments, _runningDocuments4, _documents);
            ShowToolbox(this, EventArgs.Empty);
            ShowProperties(this, EventArgs.Empty);
            ShowDocumentTree(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            VsShellUtilities.ShowMessageBox(
                this,
                $"Visual Studio could not open the selected form.\n{ex.Message}",
                "Gubb Designer",
                OLEMSGICON.OLEMSGICON_WARNING,
                OLEMSGBUTTON.OLEMSGBUTTON_OK,
                OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }
    }

    private static Guid GetEditorFactoryGuid() => typeof(GubbDesignerEditorFactory).GUID;

    private void ShowToolbox(object sender, EventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var window = FindToolWindow(typeof(GubbToolboxToolWindow), 0, create: true) as GubbToolboxToolWindow;
        if (window?.Frame is not IVsWindowFrame frame)
        {
            ShowDesignerUnavailable("Visual Studio could not open the Gubb Toolbox window.");
            return;
        }

        window.Configure(_monitorSelection, _editorAdapters);
        frame.Show();
    }

    private void ShowProperties(object sender, EventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var window = FindToolWindow(typeof(GubbPropertiesToolWindow), 0, create: true) as GubbPropertiesToolWindow;
        if (window?.Frame is not IVsWindowFrame frame)
        {
            ShowDesignerUnavailable("Visual Studio could not open the Gubb Properties window.");
            return;
        }

        window.Configure(_monitorSelection);
        frame.Show();
    }

    private void ShowDocumentTree(object sender, EventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var window = FindToolWindow(typeof(GubbDocumentTreeToolWindow), 0, create: true) as GubbDocumentTreeToolWindow;
        if (window?.Frame is not IVsWindowFrame frame)
        {
            ShowDesignerUnavailable("Visual Studio could not open the Gubb Document tree window.");
            return;
        }

        window.Configure(_monitorSelection);
        frame.Show();
    }

    private void ShowDesignerUnavailable(string message)
    {
        VsShellUtilities.ShowMessageBox(
            this,
            message,
            "Gubb Designer",
            OLEMSGICON.OLEMSGICON_WARNING,
            OLEMSGBUTTON.OLEMSGBUTTON_OK,
            OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
    }

    private static bool SamePath(string left, string right)
    {
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
    }

    private bool TryGetSelectedHtmlPath(out string path, out string projectRoot)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        path = string.Empty;
        projectRoot = string.Empty;
        if (_monitorSelection is null)
            return false;

        IntPtr hierarchyPointer = IntPtr.Zero;
        IntPtr selectionContainerPointer = IntPtr.Zero;
        try
        {
            int selectionResult = _monitorSelection.GetCurrentSelection(out hierarchyPointer, out uint itemId, out _, out selectionContainerPointer);
            if (selectionResult < 0 || hierarchyPointer == IntPtr.Zero ||
                itemId == VSConstants.VSITEMID_SELECTION ||
                itemId == VSConstants.VSITEMID_NIL ||
                itemId == VSConstants.VSITEMID_ROOT)
                return false;

            IVsHierarchy? hierarchy = Marshal.GetObjectForIUnknown(hierarchyPointer) as IVsHierarchy;
            if (hierarchy is not IVsProject project || project.GetMkDocument(itemId, out string candidate) < 0 ||
                string.IsNullOrEmpty(candidate) || !File.Exists(candidate) ||
                !(Path.GetExtension(candidate).Equals(".html", StringComparison.OrdinalIgnoreCase) ||
                  Path.GetExtension(candidate).Equals(".htm", StringComparison.OrdinalIgnoreCase)))
                return false;

            path = Path.GetFullPath(candidate);
            if (hierarchy.GetProperty(VSConstants.VSITEMID_ROOT, (int)__VSHPROPID.VSHPROPID_ProjectDir, out object projectDirectory) >= 0 && projectDirectory is string directory && !string.IsNullOrWhiteSpace(directory))
                projectRoot = Path.GetFullPath(directory);
            else if (project.GetMkDocument(VSConstants.VSITEMID_ROOT, out string projectMoniker) >= 0 && !string.IsNullOrWhiteSpace(projectMoniker))
            {
                string fullProject = Path.GetFullPath(projectMoniker);
                projectRoot = Directory.Exists(fullProject) ? fullProject : Path.GetDirectoryName(fullProject) ?? string.Empty;
            }
            return true;
        }
        finally
        {
            if (hierarchyPointer != IntPtr.Zero)
                Marshal.Release(hierarchyPointer);
            if (selectionContainerPointer != IntPtr.Zero)
                Marshal.Release(selectionContainerPointer);
        }
    }
}
