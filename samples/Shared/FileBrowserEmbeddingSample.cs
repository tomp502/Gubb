using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class FileBrowserEmbeddingSample : IDisposable
{
    private readonly string _fixturePath;
    private readonly UiRoot _root = new();
    private readonly SplitContainer _split;
    private readonly UiFileBrowser _browser = UiFileBrowser.CreateOwnedBrowser();
    private readonly Label _selectedPath;
    private readonly Label _activationCount;
    private readonly Label _siblingResult;
    private readonly Label _browserStatus;
    private readonly Button _mountButton;
    private IDisposable? _mount;
    private IDisposable? _retiredMount;
    private UiWindow? _window;
    private int _activations;
    private bool _vetoClose;

    internal UiRoot Root => _root;

    internal FileBrowserEmbeddingSample()
    {
        _fixturePath = Path.Combine(Path.GetTempPath(), $"Gubb file browser {Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_fixturePath, "nested folder"));
        File.WriteAllText(Path.Combine(_fixturePath, "nested folder", "inside.txt"), "fixture");
        for (int i = 0; i < 80; i++)
        {
            string extension = i < 10 ? new[] { ".txt", ".md", ".log" }[i % 3] : $".type{i - 10:00}";
            File.WriteAllText(Path.Combine(_fixturePath, $"sample {i + 1:00}{extension}"), "fixture");
        }

        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _root.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        _root.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _root.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _split = new SplitContainer
        {
            Id = "file-browser-split",
            Orientation = SplitOrientation.LeftRight,
            PreferredFirstSize = 420,
            FirstPaneMinimum = 200,
            SecondPaneMinimum = 180,
            DividerThickness = 8
        };
        _split.FirstPane.Tag = "div";
        _split.SecondPane.Tag = "div";
        _split.FirstPane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        _split.SecondPane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        _split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        _split.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        _split.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        _split.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _split.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _root.AddChild(_split);

        _browser.Location.Text = _fixturePath;
        _browser.Id = "file-browser-browser";
        _browser.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _browser.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        _browser.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _browser.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        foreach (UiElement element in EnumerateElements(_browser))
        {
            if (element is ListBox) element.Id = "file-browser-list";
            if (element is ScrollBar) element.Id = "file-browser-scrollbar";
        }
        _split.FirstPane.AddChild(_browser);

        var right = new UiElement { Tag = "div" };
        right.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        right.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        right.LocalStyle.Set(LayoutProperties.Gap, 8d);
        right.LocalStyle.Set(LayoutProperties.PaddingLeft, 12d);
        right.LocalStyle.Set(LayoutProperties.PaddingRight, 12d);
        right.LocalStyle.Set(LayoutProperties.PaddingTop, 12d);
        right.LocalStyle.Set(LayoutProperties.PaddingBottom, 12d);
        right.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        right.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        right.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        right.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _split.SecondPane.AddChild(right);
        right.AddChild(new Label { Text = "Application pane" });
        _browserStatus = new Label { Text = "Browser status: starting" };
        _browserStatus.Id = "file-browser-status";
        right.AddChild(_browserStatus);
        _selectedPath = new Label { Text = "Selected path: (none)" };
        _selectedPath.Id = "file-browser-selected-path";
        _selectedPath.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Percentage(100));
        right.AddChild(_selectedPath);
        _activationCount = new Label { Text = "File activations: 0" };
        right.AddChild(_activationCount);
        int siblingClicks = 0;
        var sibling = new Button("Sibling button (0)");
        sibling.Click += (_, _) =>
        {
            siblingClicks++;
            sibling.Caption = $"Sibling button ({siblingClicks})";
        };
        right.AddChild(sibling);
        var siblingText = new TextBox { Placeholder = "Type, then press Enter" };
        right.AddChild(siblingText);
        _siblingResult = new Label { Text = "Sibling Enter submissions: 0" };
        right.AddChild(_siblingResult);
        int siblingSubmissions = 0;
        siblingText.Submitted += (_, _) =>
        {
            siblingSubmissions++;
            _siblingResult.Text = $"Sibling Enter submissions: {siblingSubmissions}";
        };
        _mountButton = new Button("Detach browser");
        _mountButton.Click += (_, _) => ToggleMount();
        right.AddChild(_mountButton);
        var veto = new Button("Allow close");
        veto.Click += (_, _) =>
        {
            _vetoClose = !_vetoClose;
            veto.Caption = _vetoClose ? "Veto close" : "Allow close";
        };
        right.AddChild(veto);

        _browser.SelectionChangedInternal += entry => _selectedPath.Text = $"Selected path: {entry?.FullPath ?? "(none)"}";
        _browser.StatusChanged += message => _browserStatus.Text = $"Browser status: {message}";
        _browser.FileActivationRequested += ActivateFile;
    }

    internal void Attach(UiWindow window)
    {
        if (_window is not null) throw new InvalidOperationException("The sample is already attached.");
        _window = window;
        _window.CloseRequested += OnCloseRequested;
        _mount = window.MountFileBrowser(_browser);
    }

    private bool ActivateFile(FilePickerDirectoryEntry entry, Func<bool> isCurrent)
    {
        if (!isCurrent()) return false;
        _selectedPath.Text = $"Selected path: {entry.FullPath}";
        _activations++;
        _activationCount.Text = $"File activations: {_activations}";
        return true;
    }

    private void ToggleMount()
    {
        UiWindow? window = _window;
        if (window is null || window.State != UiWindowState.Open) return;
        if (_mount is not null)
        {
            if (!_split.FirstPane.RemoveChild(_browser)) throw new InvalidOperationException("The browser could not be detached.");
            _retiredMount = _mount;
            _mount = null;
            _mountButton.Caption = "Remount browser";
            return;
        }
        _split.FirstPane.AddChild(_browser);
        try
        {
            _mount = window.MountFileBrowser(_browser);
            _retiredMount?.Dispose();
            _retiredMount = null;
        }
        catch
        {
            _split.FirstPane.RemoveChild(_browser);
            throw;
        }
        _mountButton.Caption = "Detach browser";
    }

    private void OnCloseRequested(object? sender, System.ComponentModel.CancelEventArgs args)
    {
        if (_vetoClose) args.Cancel = true;
    }

    private static IEnumerable<UiElement> EnumerateElements(UiElement root)
    {
        foreach (UiNode child in root.Children)
        {
            if (child is not UiElement element) continue;
            yield return element;
            foreach (UiElement descendant in EnumerateElements(element)) yield return descendant;
        }
    }

    public void Dispose()
    {
        if (_window is { } window) window.CloseRequested -= OnCloseRequested;
        _mount?.Dispose();
        _mount = null;
        _retiredMount?.Dispose();
        _retiredMount = null;
        _window = null;
        try
        {
            if (Directory.Exists(_fixturePath)) Directory.Delete(_fixturePath, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
