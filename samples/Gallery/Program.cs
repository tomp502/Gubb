using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Playground;
using Gubb.Ui;

#if WINDOWS
using Gubb.Hosting.Win32;
#else
using Gubb.Hosting.Wayland;
#endif

if (args.Length != 0)
{
    Console.Error.WriteLine("The Gallery sample takes no arguments.");
    return 2;
}

var sample = new CombinedThemesFormSample();
return RunGallery(sample);

static int RunGallery(CombinedThemesFormSample sample)
{
    UiContext? context = null;
    UiWindow? owner = null;
    UiWindow? child = null;
    CombinedThemesDialogSample? childSample = null;
    IDisposable? contextMenu = null;
    IDisposable? splitButtonMenu = null;
    Action? closeRequested = null;
    Action? openRequested = null;
    Action? themeChanged = null;
    bool ownerReturned = false;
    bool childReturned = true;
    bool childWindowOpenFailed = false;
    Exception? failure = null;

    try
    {
        context = CreateContext();
        owner = context.OpenWindow(UiContent.Automatic(sample.Root),
            new UiWindowOptions("Gubb Control Gallery", 1200, 800, Frame: UiFrameMode.GubbDrawn)
            {
                MinimumContentWidth = 1000,
                MinimumContentHeight = 680
            });
        UiWindow ownerWindow = owner;
        owner.Closed += (_, _) => ownerReturned = true;
        sample.AttachWindow(ownerWindow);
        sample.AttachMessageDialogMenu(ownerWindow);
        contextMenu = owner.RegisterContextMenu(sample.Menu.Target, () => sample.Menu.Actions);
        splitButtonMenu = sample.RegisterSplitButtonMenu(ownerWindow);
        owner.SetFrameThemeStyleSheets(sample.FrameThemeStyleSheets);

        closeRequested = owner.RequestClose;
        sample.Menu.CloseRequested += closeRequested;
        themeChanged = () =>
        {
            var frameTheme = sample.FrameThemeStyleSheets;
            if (ownerWindow.State == UiWindowState.Open)
                ownerWindow.SetFrameThemeStyleSheets(frameTheme);
            if (child is { State: UiWindowState.Open } openChild)
                openChild.SetFrameThemeStyleSheets(frameTheme);
        };
        sample.ThemeChanged += themeChanged;

        openRequested = () =>
        {
            if (ownerWindow.State != UiWindowState.Open || child is not null)
                return;

            CombinedThemesDialogSample model = sample.CreateDialog();
            childReturned = false;
            UiWindow next;
            try
            {
                next = context.OpenWindow(UiContent.Automatic(model.Root),
                    new UiWindowOptions("Gubb Control Gallery - Dialog", 800, 500,
                        Owner: ownerWindow, Frame: UiFrameMode.GubbDrawn));
            }
            catch
            {
                childWindowOpenFailed = true;
                model.Dispose();
                childReturned = true;
                throw;
            }

            child = next;
            childSample = model;
            next.Closing += (_, _) =>
            {
                sample.BeginClosing(model);
                if (model.Outcome is null)
                {
                    model.TryComplete(ownerWindow.State == UiWindowState.Closing
                        ? OwnedDialogSample.OutcomeKind.OwnerClosed
                        : OwnedDialogSample.OutcomeKind.UserClosed);
                }
            };
            next.Closed += (_, _) =>
            {
                childReturned = true;
                model.Dispose();
                if (model.Outcome is { } result)
                    sample.Complete(result, ownerWindow.State == UiWindowState.Open);
                child = null;
                childSample = null;
            };
            model.Completed += () =>
            {
                if (next.State == UiWindowState.Open)
                    next.RequestClose();
            };
            next.SetFrameThemeStyleSheets(sample.FrameThemeStyleSheets);
        };
        sample.OpenRequested += openRequested;
        owner.Closing += (_, _) =>
        {
            if (child is not { State: UiWindowState.Open } || childSample is not { } model)
                return;

            sample.BeginClosing(model);
            model.RequestOwnerClose();
        };

        context.Run();
    }
    catch (Exception error)
    {
        failure = error;
    }
    finally
    {
        if (ownerReturned)
        {
            if (openRequested is not null)
                sample.OpenRequested -= openRequested;
            if (themeChanged is not null)
                sample.ThemeChanged -= themeChanged;
            if (closeRequested is not null)
                sample.Menu.CloseRequested -= closeRequested;
        }

        try { contextMenu?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }
        try { splitButtonMenu?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }
        try { context?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }

        if (ownerReturned || owner is null || childWindowOpenFailed)
        {
            if (childReturned)
            {
                try { sample.Dispose(); }
                catch (Exception error) { failure = Combine(failure, error); }
            }
        }
    }

    if (failure is not null)
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

    return 0;
}

static UiContext CreateContext()
{
#if WINDOWS
    return Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#else
    return WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#endif
}

static Exception Combine(Exception? accumulated, Exception next) =>
    accumulated is null ? next : new AggregateException(accumulated, next);
