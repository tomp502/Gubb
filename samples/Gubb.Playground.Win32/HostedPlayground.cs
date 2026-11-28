using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Hosting.Vulkan;
using Gubb.Playground.Shared;
using Gubb.Playground;
using Gubb.Playground.Win32;
using Gubb.Styling;
using Gubb.Testing;
using Gubb.Ui;

namespace Gubb.Playground;

internal static class HostedPlayground
{
    internal static int RunHostedVulkan(IReadOnlyList<ControlPlacement> placements,
        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> layout, string frameName, UiFrameMode frame,
        bool showDiagnostics = false)
    {
        var root = new UiRoot();
        UiContext? context = null;
        bool rootReturned = false;
        IDisposable? testing = null;
        Exception? failure = null;
        try
        {
            foreach (ControlPlacement placement in placements) root.Add(placement.Control);
            context = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
            UiWindow window = context.OpenWindow(UiContent.Manual(root, layout),
                new UiWindowOptions($"Gubb Hosted Vulkan — frame: {frameName}", 800, 500, Frame: frame)
                { ShowDiagnostics = showDiagnostics });
            window.Closed += (_, _) => rootReturned = true;
            testing = GubbTestHost.ConnectIfRequested(window);
            IDisposable closeShortcut = Gubb.Shortcuts.Hotkeys.Register(window,
                new(Gubb.Shortcuts.Hotkey.F12), window.RequestClose);
            window.Closed += (_, _) => closeShortcut.Dispose();
            context.Run();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try { context?.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
            try { testing?.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
            if (rootReturned)
                try { root.Dispose(); }
                catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    internal static int RunFlat(IReadOnlyList<ControlPlacement> placements, bool useGdi = false,
        bool clientFrame = false, string title = "Gubb Playground", double width = 800, double height = 500)
    {
        var root = new UiRoot();
        try
        {
            foreach (ControlPlacement placement in placements)
                root.Add(placement.Control);
            UiContent content = UiContent.Manual(root, viewport => placements);
            return Run(content, Rendering(useGdi), new UiWindowOptions(title, width, height,
                Frame: clientFrame ? UiFrameMode.GubbDrawn : UiFrameMode.Native));
        }
        finally { root.Dispose(); }
    }

    internal static int RunManual(UiRoot root, Func<LogicalBounds, IReadOnlyList<ControlPlacement>> layout, string title = "Gubb Playground",
        double width = 800, double height = 500, UiFrameMode frame = UiFrameMode.Native, Action<UiWindow>? opened = null,
        Action? afterRun = null, bool showDiagnostics = false, bool useGdi = false,
        bool connectTestingHost = true)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(layout);
        return Run(UiContent.Manual(root, layout), Rendering(useGdi),
            new UiWindowOptions(title, width, height, Frame: frame) { ShowDiagnostics = showDiagnostics }, opened, afterRun,
            connectTestingHost);
    }

    internal static int RunAutomatic(UiRoot root, string title = "Gubb Playground", double width = 800, double height = 500,
        UiFrameMode frame = UiFrameMode.Native, Action<UiWindow>? opened = null, bool useGdi = false,
        bool showDiagnostics = false, double? minimumContentWidth = null, double? minimumContentHeight = null,
        bool connectTestingHost = true)
    {
        ArgumentNullException.ThrowIfNull(root);
        return Run(UiContent.Automatic(root), Rendering(useGdi), new UiWindowOptions(title, width, height, Frame: frame)
        {
            ShowDiagnostics = showDiagnostics,
            MinimumContentWidth = minimumContentWidth,
            MinimumContentHeight = minimumContentHeight
        }, opened, connectTestingHost: connectTestingHost);
    }

    internal static int RunCombinedThemes(CombinedThemesFormSample sample, bool useGdi = false,
        UiFrameMode frame = UiFrameMode.GubbDrawn, bool captionThemeSwitchTestProof = false)
    {
        ArgumentNullException.ThrowIfNull(sample);
        UiContext? context = null;
        UiWindow? owner = null;
        UiWindow? child = null;
        CombinedThemesDialogSample? childSample = null;
        Win32AppearanceObserver? appearance = null;
        IDisposable? menu = null, shortcut = null, expanderShortcut = null;
        IDisposable? testing = null;
        IDisposable? childShortcut = null;
        Action? openRequested = null, themeChanged = null, closeRequested = null;
        EventHandler? measureContent = null;
        bool ownerReturned = false, childReturned = false, unreturnedChild = false;
        Exception? failure = null;
        try
        {
            context = Win32Hosting.CreateContext(Rendering(useGdi), new UiContextOptions());
            owner = context.OpenWindow(UiContent.Automatic(sample.Root),
                new UiWindowOptions("Gubb Combined Themes", 960, 660, Frame: frame)
                { MinimumContentWidth = 720, MinimumContentHeight = 540 });
            UiWindow ownerWindow = owner;
            owner.Closed += (_, _) => ownerReturned = true;
            measureContent = (_, _) => sample.MeasureViewportHeight();
            owner.GeometryChanged += measureContent;
            sample.MeasureViewportHeight();
            testing = GubbTestHost.ConnectIfRequested(owner);
            owner.Closed += (_, _) => testing?.Dispose();
            sample.AttachMessageDialogMenu(owner);
            menu = owner.RegisterContextMenu(sample.Menu.Target, () => sample.Menu.Actions);
            closeRequested = owner.RequestClose;
            sample.Menu.CloseRequested += closeRequested;
            shortcut = Gubb.Shortcuts.Hotkeys.Register(owner, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme);
            expanderShortcut = Gubb.Shortcuts.Hotkeys.Register(owner, new(Gubb.Shortcuts.Hotkey.F7), sample.ToggleTabsExpanded);
            owner.SetFrameThemeStyleSheets(sample.Root.ThemeStyleSheets);
            themeChanged = () =>
            {
                if (ownerWindow.State == UiWindowState.Open) ownerWindow.SetFrameThemeStyleSheets(sample.Root.ThemeStyleSheets);
                if (child is { State: UiWindowState.Open }) child.SetFrameThemeStyleSheets(childSample!.Root.ThemeStyleSheets);
            };
            sample.ThemeChanged += themeChanged;
            if (captionThemeSwitchTestProof)
            {
                if (testing is null)
                    throw new InvalidOperationException("The held-caption theme proof requires the opted-in read-only Gubb test host.");
                bool themeAdvanceConsumed = false;
                owner.SetTestingCaptionButtonPressedCallback((button, generation) =>
                {
                    if (themeAdvanceConsumed || button != 2 || ownerWindow.State != UiWindowState.Open ||
                        ownerWindow.CaptionLayoutGeneration != generation || sample.CurrentThemeName != "Windows XP Blue")
                        return;
                    themeAdvanceConsumed = true;
                    ownerWindow.SetTestingCaptionButtonPressedCallback(null);
                    sample.SelectNextTheme();
                    if (sample.CurrentThemeName != "Windows 7")
                        throw new InvalidOperationException("The held XP Blue Maximise press did not advance to Windows 7.");
                });
            }
            openRequested = () =>
            {
                if (ownerWindow.State != UiWindowState.Open || child is not null) return;
                CombinedThemesDialogSample model = sample.CreateDialog();
                unreturnedChild = true;
                UiWindow next;
                try
                {
                    next = context.OpenWindow(UiContent.Automatic(model.Root),
                        new UiWindowOptions("Gubb Combined Themes - Dialog", 800, 500, Owner: ownerWindow, Frame: frame));
                }
                catch { throw; }
                unreturnedChild = false;
                child = next;
                childSample = model;
                childReturned = false;
                next.Closing += (_, _) =>
                {
                    sample.BeginClosing(model);
                    if (model.Outcome is null)
                        model.TryComplete(ownerWindow.State == UiWindowState.Closing
                            ? OwnedDialogSample.OutcomeKind.OwnerClosed
                            : OwnedDialogSample.OutcomeKind.UserClosed);
                };
                next.Closed += (_, _) =>
                {
                    childReturned = true;
                    childShortcut?.Dispose();
                    childShortcut = null;
                    model.Dispose();
                    if (model.Outcome is { } result) sample.Complete(result, ownerWindow.State == UiWindowState.Open);
                    child = null;
                    childSample = null;
                };
                model.Completed += () => { if (next.State == UiWindowState.Open) next.RequestClose(); };
                next.SetFrameThemeStyleSheets(model.Root.ThemeStyleSheets);
                childShortcut = Gubb.Shortcuts.Hotkeys.Register(next, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme);
            };
            sample.OpenRequested += openRequested;
            owner.Closing += (_, _) =>
            {
                appearance?.Dispose();
                if (child is { State: UiWindowState.Open } && childSample is { } model)
                {
                    sample.BeginClosing(model);
                    model.RequestOwnerClose();
                }
            };
            appearance = new Win32AppearanceObserver(owner.Posts, sample.ReportOsAppearance);
            Console.WriteLine($"Combined themes renderer: {(useGdi ? "GDI" : "Vulkan")}; frame: {frame}.");
            context.Run();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (ownerReturned)
            {
                if (measureContent is not null && owner is not null) owner.GeometryChanged -= measureContent;
                if (openRequested is not null) sample.OpenRequested -= openRequested;
                if (themeChanged is not null) sample.ThemeChanged -= themeChanged;
                if (closeRequested is not null) sample.Menu.CloseRequested -= closeRequested;
            }
            try { appearance?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (ownerReturned)
            {
                try { shortcut?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
                try { expanderShortcut?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
                try { menu?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            }
            if (childReturned)
                try { childShortcut?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { context?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (ownerReturned && !unreturnedChild && (child is null || childReturned))
                try { sample.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    internal static int RunWinFormsTheme(WinFormsThemeSample sample)
    {
        UiRoot root = sample.Root;
        using UiContext context = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
        UiWindow window = context.OpenWindow(UiContent.Automatic(root),
            new UiWindowOptions("Gubb - WinForms theme", 800, 500));
        using IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (window.Geometry is { } geometry)
            Console.WriteLine($"Gubb theme: scale={geometry.Scale:0.##}; content={geometry.ContentBounds.Width:0.#}x{geometry.ContentBounds.Height:0.#} logical units.");
        var instance = root.Children.OfType<UiInstance>().Single();
        foreach (string id in new[] { "heading", "name-label", "name", "location", "locked", "apply", "reset", "toggle", "unavailable", "summary" })
        {
            var element = instance.Find<UiElement>(id)!;
            if (root.TryGetLayout(element, out var box))
                Console.WriteLine($"  {id}: border={box.BorderBox}; content={box.ContentBox}.");
        }
        context.Run();
        return 0;
    }

    internal static int RunResponsive(IReadOnlyList<ControlPlacement> initial,
        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> layout, string title = "Gubb Playground",
        bool useGdi = false) => RunFlatResponsive(initial, layout, title, useGdi);

    private static int RunFlatResponsive(IReadOnlyList<ControlPlacement> initial,
        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> layout, string title, bool useGdi)
    {
        var root = new UiRoot();
        try
        {
            foreach (ControlPlacement placement in initial) root.Add(placement.Control);
            return Run(UiContent.Manual(root, layout), Rendering(useGdi), new UiWindowOptions(title, 800, 500));
        }
        finally { root.Dispose(); }
    }

    internal static int RunTwoResponsive(
        (IReadOnlyList<ControlPlacement> Placements, Func<LogicalBounds, IReadOnlyList<ControlPlacement>> Layout) first,
        (IReadOnlyList<ControlPlacement> Placements, Func<LogicalBounds, IReadOnlyList<ControlPlacement>> Layout) second,
        Action<Func<Action, bool>>? started = null)
    {
        var firstRoot = new UiRoot();
        var secondRoot = new UiRoot();
        try
        {
            Add(firstRoot, first.Placements);
            Add(secondRoot, second.Placements);
            using UiContext context = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
            UiWindow a = context.OpenWindow(UiContent.Manual(firstRoot, first.Layout), new UiWindowOptions("Gubb Two Windows — A", 800, 500));
            UiWindow b = context.OpenWindow(UiContent.Manual(secondRoot, second.Layout), new UiWindowOptions("Gubb Two Windows — B", 800, 500));
            using IDisposable? testing = GubbTestHost.ConnectIfRequested(a);
            if (started is not null) started(a.Posts.TryPost);
            context.Run();
            return 0;
        }
        finally
        {
            firstRoot.Dispose();
            secondRoot.Dispose();
        }
    }

    internal static int RunOwnedDialog(OwnedDialogSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        UiRoot? ownerRoot = null;
        UiContext? context = null;
        UiWindow? child = null;
        UiRoot? childRoot = null;
        IDisposable? testing = null;
        Action? openRequested = null;
        try
        {
            ownerRoot = new UiRoot();
            Add(ownerRoot, sample.Placements);
            context = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
            UiWindow owner = context.OpenWindow(UiContent.Manual(ownerRoot, sample.Layout), new UiWindowOptions("Gubb Owned Dialog — Owner", 800, 500));
            testing = GubbTestHost.ConnectIfRequested(owner);
            openRequested = () =>
            {
                if (child is not null) return;
                var dialog = sample.CreateDialog();
                var root = new UiRoot();
                Add(root, dialog.Placements);
                try
                {
                    UiWindow next = context.OpenWindow(UiContent.Manual(root, dialog.Layout),
                        new UiWindowOptions("Gubb Owned Dialog — Dialog", 800, 500, owner));
                    child = next;
                    childRoot = root;
                    dialog.Completed += () => { if (next.State == UiWindowState.Open) next.RequestClose(); };
                    next.Closing += (_, _) =>
                    {
                        if (dialog.Outcome is null)
                            dialog.TryComplete(owner.State == UiWindowState.Closing
                                ? OwnedDialogSample.OutcomeKind.OwnerClosed
                                : OwnedDialogSample.OutcomeKind.UserClosed);
                    };
                    next.Closed += (_, _) =>
                    {
                        UiRoot detachedRoot = childRoot!;
                        childRoot = null;
                        detachedRoot.Dispose();
                        child = null;
                        if (dialog.Outcome is { } outcome)
                            sample.Complete(outcome, owner.State == UiWindowState.Open);
                    };
                }
                catch { root.Dispose(); throw; }
            };
            sample.OpenRequested += openRequested;
            context.Run();
            return 0;
        }
        finally
        {
            if (openRequested is not null) sample.OpenRequested -= openRequested;
            try { testing?.Dispose(); }
            finally
            {
                try { context?.Dispose(); }
                finally
                {
                    try { childRoot?.Dispose(); }
                    finally { ownerRoot?.Dispose(); }
                }
            }
        }
    }

    internal static int RunOwnedToolWindow(OwnedToolWindowSample sample, bool captionTestProof = false, StyleSheet? theme = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        UiRoot? ownerRoot = null;
        UiRoot? paletteRoot = null;
        UiContext? context = null;
        UiWindow? palette = null;
        IDisposable? paletteTesting = null;
        IDisposable? ownerTesting = null;
        Action? openRequested = null;
        Exception? failure = null;
        try
        {
            ownerRoot = new UiRoot();
            Add(ownerRoot, sample.Placements);
            UiContext activeContext = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
            context = activeContext;
            UiWindow owner = activeContext.OpenWindow(UiContent.Manual(ownerRoot, sample.Layout),
                new UiWindowOptions("Gubb Tool Window — Owner", 700, 300, Frame: UiFrameMode.GubbDrawn) { Icon = sample.Icon });
            if (!captionTestProof) ownerTesting = GubbTestHost.ConnectIfRequested(owner);
            openRequested = () =>
            {
                if (palette is not null) return;
                var root = new UiRoot();
                if (theme is not null) root.SetThemeStyleSheets([theme]);
                IReadOnlyList<ControlPlacement> placements = sample.CreatePalette();
                Add(root, placements);
                try
                {
                    UiWindow next = activeContext.OpenWindow(UiContent.Manual(root, _ => placements),
                        new UiWindowOptions("Gubb Palette", 272, 128, Owner: owner, Frame: UiFrameMode.GubbDrawn)
                        { ToolWindow = true, Icon = sample.Icon });
                    palette = next;
                    paletteRoot = root;
                    if (theme is not null) next.SetFrameThemeStyleSheets(root.ThemeStyleSheets);
                    next.Closed += (_, _) =>
                    {
                        paletteTesting?.Dispose();
                        paletteTesting = null;
                        UiRoot? detachedRoot = paletteRoot;
                        paletteRoot = null;
                        palette = null;
                        if (detachedRoot is { IsDisposed: false }) detachedRoot.Dispose();
                        if (captionTestProof && owner.State == UiWindowState.Open) owner.RequestClose();
                    };
                    if (captionTestProof) paletteTesting = GubbTestHost.ConnectIfRequested(next);
                }
                catch (Exception primary)
                {
                    try
                    {
                        if (!activeContext.IsRetained && !root.IsDisposed) root.Dispose();
                    }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException("Opening the tool window and disposing its detached root both failed.", primary, cleanup);
                    }
                    throw;
                }
            };
            sample.OpenRequested += openRequested;
            if (captionTestProof) openRequested();
            activeContext.Run();
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (openRequested is not null) sample.OpenRequested -= openRequested;
            try { context?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { ownerTesting?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { paletteTesting?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (context?.IsRetained != true && paletteRoot is { IsDisposed: false })
                try { paletteRoot.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (context?.IsRetained != true && ownerRoot is { IsDisposed: false })
                try { ownerRoot.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    private static int Run(UiContent content, UiRendering rendering, UiWindowOptions options, Action<UiWindow>? opened = null,
        Action? afterRun = null, bool connectTestingHost = true, Action<UiWindow>? afterOpen = null)
    {
        UiContext? context = null;
        IDisposable? testing = null;
        bool rootReturned = false;
        Exception? failure = null;
        try
        {
            context = Win32Hosting.CreateContext(rendering, new UiContextOptions());
            UiWindow window = context.OpenWindow(content, options);
            window.Closed += (_, _) => rootReturned = true;
            opened?.Invoke(window);
            if (connectTestingHost) testing = GubbTestHost.ConnectIfRequested(window);
            afterOpen?.Invoke(window);
            context.Run();
            afterRun?.Invoke();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try { context?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { testing?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (rootReturned)
                try { content.Root.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    private static UiRendering Rendering(bool useGdi) => useGdi
        ? Win32Hosting.CreateGdiRendering()
        : VulkanHosting.CreateRendering();

    private static void Add(UiRoot root, IReadOnlyList<ControlPlacement> placements)
    {
        foreach (ControlPlacement placement in placements) root.Add(placement.Control);
    }

    private static Exception Combine(Exception? first, Exception second) =>
        first is null ? second : ReferenceEquals(first, second) ? first : new AggregateException(first, second);
}
