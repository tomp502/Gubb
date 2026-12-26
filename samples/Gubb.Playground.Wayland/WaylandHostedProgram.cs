using System.Diagnostics;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Wayland;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground;

internal static class WaylandHostedProgram
{
    internal static int RunPostedWorkInputProof()
    {
        var root = new UiRoot();
        var target = new Button("Start work, then press Space") { Id = "posted-work-target" };
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(360));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));

        var status = new Label { Id = "posted-work-status", Text = "Ready" };
        status.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(target);
        root.AddChild(status);

        UiPostHandle? posts = null;
        long startedAt = 0;
        const int Ready = 0;
        const int StartingPosts = 1;
        const int Posting = 2;
        const int StopRequested = 3;
        const int Drained = 4;
        const int IdleInvoked = 5;
        const int TimedOut = 6;
        int stage = Ready;

        void PostNextCallback()
        {
            if (stage == StopRequested)
            {
                stage = Drained;
                status.Text = "Space accepted while posted work remained; queue drained";
                return;
            }

            if (Stopwatch.GetElapsedTime(startedAt) >= TimeSpan.FromSeconds(5))
            {
                stage = TimedOut;
                status.Text = "Posted work complete";
                return;
            }

            if (posts is not { } handle || !handle.TryPost(PostNextCallback))
            {
                stage = TimedOut;
                status.Text = "Posted work stopped";
                return;
            }

            if (stage == StartingPosts)
            {
                stage = Posting;
                status.Text = "Posted work active";
            }
        }

        void OnTargetClick(object? sender, EventArgs args)
        {
            if (stage == Ready)
            {
                if (posts is not { } handle)
                {
                    status.Text = "Posted work could not start";
                    return;
                }

                stage = StartingPosts;
                startedAt = Stopwatch.GetTimestamp();
                if (!handle.TryPost(PostNextCallback))
                {
                    stage = TimedOut;
                    status.Text = "Posted work could not start";
                }
                return;
            }

            if (stage == Posting)
            {
                stage = StopRequested;
                return;
            }

            if (stage == Drained)
            {
                stage = IdleInvoked;
                status.Text = "Space accepted while idle";
            }
        }

        return Run("Gubb Posted Work Input Proof", root, UiContent.Automatic(root), 500, 220,
            UiFrameMode.GubbDrawn,
            opened: openedWindow =>
            {
                posts = openedWindow.Posts;
                target.Click += OnTargetClick;
            },
            contextOptions: new UiContextOptions
            {
                Theme = new UiThemeOptions
                {
                    Mode = UiThemeMode.Fixed,
                    FixedStyleSheets = [SuppliedThemes.GubbLight]
                }
            });
    }

    internal static int RunPlacements(string title, IReadOnlyList<ControlPlacement> placements,
        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> arrange, double width = 800, double height = 500,
        UiFrameMode frame = UiFrameMode.Native, Action<UiWindow>? opened = null, bool showDiagnostics = false)
    {
        UiRoot root = RootFor(placements);
        return Run(title, root, UiContent.Manual(root, arrange), width, height, frame, opened, showDiagnostics: showDiagnostics);
    }

    internal static int RunAutomatic(string title, UiRoot root, double width = 800, double height = 500,
        UiFrameMode frame = UiFrameMode.Native, Action<UiWindow>? opened = null, bool showDiagnostics = false,
        double? minimumContentWidth = null, double? minimumContentHeight = null,
        bool connectTesting = true, Renderer? renderer = null)
        => Run(title, root, UiContent.Automatic(root), width, height, frame, opened,
            showDiagnostics: showDiagnostics, minimumContentWidth: minimumContentWidth,
            minimumContentHeight: minimumContentHeight, connectTesting: connectTesting, renderer: renderer);

    internal static int RunManual(string title, UiRoot root, Func<LogicalBounds, IReadOnlyList<ControlPlacement>> arrange,
        double width = 800, double height = 500, UiFrameMode frame = UiFrameMode.Native, Action<UiWindow>? opened = null,
        Action? afterRun = null, bool showDiagnostics = false, Renderer? renderer = null)
        => Run(title, root, UiContent.Manual(root, arrange), width, height, frame, opened, afterRun, showDiagnostics,
            renderer: renderer);

    internal static int RunCombinedThemes(CombinedThemesFormSample sample, bool captionThemeSwitchTestProof = false)
    {
        ArgumentNullException.ThrowIfNull(sample);
        UiContext? context = null;
        UiWindow? owner = null, child = null;
        CombinedThemesDialogSample? childSample = null;
        IDisposable? menu = null, splitButtonMenu = null, expanderShortcut = null, captionThemeShortcut = null, testing = null;
        Action? openRequested = null, closeRequested = null, themeChanged = null;
        bool ownerReturned = false, childReturned = false, unreturnedChild = false;
        Exception? failure = null;
        try
        {
            context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
            owner = context.OpenWindow(UiContent.Automatic(sample.Root),
                new UiWindowOptions("Gubb Control Gallery", 1200, 800, Frame: UiFrameMode.GubbDrawn)
                { MinimumContentWidth = 1000, MinimumContentHeight = 680 });
            UiWindow ownerWindow = owner;
            sample.AttachWindow(ownerWindow);
            owner.Closed += (_, _) => ownerReturned = true;
            testing = GubbTestHost.ConnectIfRequested(owner);
            if (testing is not null) sample.SetSplitButtonUiPilotIds();
            sample.AttachMessageDialogMenu(owner);
            menu = owner.RegisterContextMenu(sample.Menu.Target, () => sample.Menu.Actions);
            splitButtonMenu = sample.RegisterSplitButtonMenu(owner);
            closeRequested = owner.RequestClose;
            sample.Menu.CloseRequested += closeRequested;
            if (captionThemeSwitchTestProof)
                captionThemeShortcut = Gubb.Shortcuts.Hotkeys.Register(owner, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme);
            expanderShortcut = Gubb.Shortcuts.Hotkeys.Register(owner, new(Gubb.Shortcuts.Hotkey.F7), sample.ToggleTabsExpanded);
            owner.SetFrameThemeStyleSheets(sample.FrameThemeStyleSheets);
            themeChanged = () =>
            {
                if (ownerWindow.State == UiWindowState.Open) ownerWindow.SetFrameThemeStyleSheets(sample.FrameThemeStyleSheets);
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
                        new UiWindowOptions("Gubb Control Gallery - Dialog", 800, 500, Owner: ownerWindow, Frame: UiFrameMode.GubbDrawn));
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
                    model.Dispose();
                    if (model.Outcome is { } result) sample.Complete(result, ownerWindow.State == UiWindowState.Open);
                    child = null;
                    childSample = null;
                };
                model.Completed += () => { if (next.State == UiWindowState.Open) next.RequestClose(); };
                next.SetFrameThemeStyleSheets(sample.FrameThemeStyleSheets);
            };
            sample.OpenRequested += openRequested;
            owner.Closing += (_, _) =>
            {
                if (child is { State: UiWindowState.Open } && childSample is { } model)
                {
                    sample.BeginClosing(model);
                    model.RequestOwnerClose();
                }
            };
            context.Run();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (ownerReturned)
            {
                if (openRequested is not null) sample.OpenRequested -= openRequested;
                if (themeChanged is not null) sample.ThemeChanged -= themeChanged;
                if (closeRequested is not null) sample.Menu.CloseRequested -= closeRequested;
                try { expanderShortcut?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
                try { captionThemeShortcut?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
                try { menu?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
                try { splitButtonMenu?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            }
            try { testing?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { context?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (ownerReturned && !unreturnedChild && (child is null || childReturned))
                try { sample.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    private static int Run(string title, UiRoot root, UiContent content, double width, double height, UiFrameMode frame,
        Action<UiWindow>? opened = null, Action? afterRun = null, bool showDiagnostics = false,
        double? minimumContentWidth = null, double? minimumContentHeight = null,
        bool connectTesting = true, UiContextOptions? contextOptions = null, Renderer? renderer = null)
    {
        UiContext? context = null;
        IDisposable? testing = null;
        bool rootReturned = false;
        Exception? failure = null;
        try
        {
            UiRendering rendering = GubbApplication.CreateRendering(renderer ?? Renderer.Vulkan);
            context = WaylandHosting.CreateContext(rendering, contextOptions ?? new UiContextOptions());
            UiWindow window = context.OpenWindow(content,
                new UiWindowOptions(title, width, height, Frame: frame)
                {
                    ShowDiagnostics = showDiagnostics,
                    MinimumContentWidth = minimumContentWidth,
                    MinimumContentHeight = minimumContentHeight
                });
            window.Closed += (_, _) => rootReturned = true;
            opened?.Invoke(window);
            if (connectTesting) testing = GubbTestHost.ConnectIfRequested(window);
            context.Run();
            afterRun?.Invoke();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try { testing?.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
            try { context?.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
            if (rootReturned)
                try { root.Dispose(); }
                catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    internal static int RunTwoManual(string firstTitle, UiRoot firstRoot,
        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> firstArrange,
        string secondTitle, UiRoot secondRoot,
        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> secondArrange,
        Action<UiWindow, UiWindow>? opened = null)
    {
        UiContext? context = null;
        IDisposable? testing = null;
        Exception? failure = null;
        try
        {
            UiRendering rendering = VulkanHosting.CreateRendering();
            context = WaylandHosting.CreateContext(rendering, new UiContextOptions());
            UiWindow first = context.OpenWindow(UiContent.Manual(firstRoot, firstArrange),
                new UiWindowOptions(firstTitle, 800, 500));
            UiWindow second = context.OpenWindow(UiContent.Manual(secondRoot, secondArrange),
                new UiWindowOptions(secondTitle, 800, 500));
            opened?.Invoke(first, second);
            testing = GubbTestHost.ConnectIfRequested(first);
            context.Run();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try { testing?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { context?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { secondRoot.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { firstRoot.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    internal static int RunOwnedDialog(OwnedDialogSample sample)
    {
        var ownerRoot = new UiRoot();
        UiRoot? dialogRoot = null;
        UiContext? context = null;
        IDisposable? testing = null;
        Exception? failure = null;
        try
        {
            foreach (ControlPlacement placement in sample.Placements) ownerRoot.AddChild(placement.Control);
            UiRendering rendering = VulkanHosting.CreateRendering();
            context = WaylandHosting.CreateContext(rendering, new UiContextOptions());
            UiWindow owner = context.OpenWindow(UiContent.Manual(ownerRoot, sample.Layout),
                new UiWindowOptions("Gubb Owned Dialog — Owner", 800, 500));
            testing = GubbTestHost.ConnectIfRequested(owner);
            UiWindow? child = null;
            bool completionPublished = false;

            void OpenDialog()
            {
                if (child is not null) return;
                OwnedDialogSample.Dialog model = sample.CreateDialog();
                UiRoot root = RootFor(model.Placements);
                UiWindow opened;
                try
                {
                    opened = context.OpenWindow(UiContent.Manual(root, model.Layout),
                        new UiWindowOptions("Gubb Owned Dialog — Dialog", 800, 500, Owner: owner));
                }
                catch
                {
                    root.Dispose();
                    throw;
                }
                dialogRoot = root;
                child = opened;
                completionPublished = false;
                model.Completed += () =>
                {
                    if (child?.State == UiWindowState.Open) child.RequestClose();
                };
                opened.Closing += (_, _) =>
                {
                    if (model.Outcome is null)
                        model.TryComplete(owner.State == UiWindowState.Open
                            ? OwnedDialogSample.OutcomeKind.UserClosed
                            : OwnedDialogSample.OutcomeKind.OwnerClosed);
                };
                opened.Closed += (_, _) =>
                {
                    if (!completionPublished && model.Outcome is { } result)
                    {
                        completionPublished = true;
                        sample.Complete(result, owner.State == UiWindowState.Open);
                    }
                    dialogRoot?.Dispose();
                    dialogRoot = null;
                    child = null;
                };
            }

            sample.OpenRequested += OpenDialog;
            try { context.Run(); }
            finally { sample.OpenRequested -= OpenDialog; }
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try { testing?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { context?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { dialogRoot?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { ownerRoot.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    internal static int RunOwnedToolWindow(OwnedToolWindowSample sample, bool captionTestProof = false,
        StyleSheet? theme = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        UiRoot ownerRoot = RootFor(sample.Placements);
        UiRoot? paletteRoot = null;
        UiContext? context = null;
        UiWindow? palette = null;
        IDisposable? testing = null;
        IDisposable? paletteTesting = null;
        Action? openRequested = null;
        Exception? failure = null;
        try
        {
            UiContext activeContext = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
            context = activeContext;
            UiWindow owner = activeContext.OpenWindow(UiContent.Manual(ownerRoot, sample.Layout),
                new UiWindowOptions("Gubb Tool Window — Owner", 700, 300, Frame: UiFrameMode.GubbDrawn) { Icon = sample.Icon });
            if (!captionTestProof) testing = GubbTestHost.ConnectIfRequested(owner);
            openRequested = () =>
            {
                if (palette is not null) return;
                IReadOnlyList<ControlPlacement> placements = sample.CreatePalette();
                UiRoot root = RootFor(placements);
                if (theme is not null) root.SetThemeStyleSheets([theme]);
                UiWindow opened;
                try
                {
                    opened = activeContext.OpenWindow(UiContent.Manual(root, _ => placements),
                        new UiWindowOptions("Gubb Palette", 272, 128, Owner: owner, Frame: UiFrameMode.GubbDrawn)
                        { ToolWindow = true, Icon = sample.Icon });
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
                paletteRoot = root;
                palette = opened;
                if (theme is not null) opened.SetFrameThemeStyleSheets(root.ThemeStyleSheets);
                opened.Closed += (_, _) =>
                {
                    paletteTesting?.Dispose();
                    paletteTesting = null;
                    UiRoot? detachedRoot = paletteRoot;
                    paletteRoot = null;
                    palette = null;
                    if (detachedRoot is { IsDisposed: false }) detachedRoot.Dispose();
                    if (captionTestProof && owner.State == UiWindowState.Open) owner.RequestClose();
                };
                if (captionTestProof) paletteTesting = GubbTestHost.ConnectIfRequested(opened);
            };
            sample.OpenRequested += openRequested;
            if (captionTestProof) openRequested();
            try { activeContext.Run(); }
            finally { sample.OpenRequested -= openRequested; }
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            try { paletteTesting?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { testing?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            try { context?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (context?.IsRetained != true && paletteRoot is { IsDisposed: false })
                try { paletteRoot.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (context?.IsRetained != true && !ownerRoot.IsDisposed)
                try { ownerRoot.Dispose(); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    internal static UiRoot RootFor(IReadOnlyList<ControlPlacement> placements)
    {
        var root = new UiRoot();
        try
        {
            foreach (ControlPlacement placement in placements) root.AddChild(placement.Control);
            return root;
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    private static Exception Combine(Exception? first, Exception second) =>
        first is null ? second : ReferenceEquals(first, second) ? first : new AggregateException(first, second);
}
