using Gubb.UiPilot;

internal static class ButtonSemanticsCase
{
    internal static async Task RunSpaceAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement target = window.ById("button-semantics-target");
        GubbTestElement inspect = window.ById("button-semantics-inspect");
        GubbTestElement count = window.ById("button-semantics-click-count");

        await count.ExpectTextAsync("Clicks: 0", token);
        await target.ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 1", token);
        await target.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
        await count.ExpectTextAsync("Clicks: 2", token);

        await inspect.ClickAsync(token);
        await inspect.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
        await count.ExpectTextAsync("Clicks: 2", token);
    }

    internal static async Task RunPostedWorkAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement target = window.ById("posted-work-target");
        GubbTestElement status = window.ById("posted-work-status");

        await status.ExpectTextAsync("Ready", token);
        await target.ClickAsync(token);
        await target.ExpectFocusedAsync(token);
        await status.ExpectTextAsync("Posted work active", token);

        await window.PressAsync(GubbTestKey.Space, token);
        await status.ExpectTextAsync("Space accepted while posted work remained; queue drained", token);

        await window.PressAsync(GubbTestKey.Space, token);
        await status.ExpectTextAsync("Space accepted while idle", token);
    }

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement count = window.ById("button-semantics-click-count");
        GubbTestElement description = window.ById("button-semantics-description");

        await count.ExpectTextAsync("Clicks: 0", token);
        await window.ById("button-semantics-target").ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 1", token);

        await window.ById("button-semantics-invoke").ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 2", token);
        await description.ExpectTextAsync("Invoke accepted.", token);

        await window.ById("button-semantics-toggle-enabled").ClickAsync(token);
        await window.ById("button-semantics-inspect").ClickAsync(token);
        await description.ExpectTextAsync(
            "Role=Button; Name=[Activate target]; Enabled=False; CanInvoke=False", token);

        await window.ById("button-semantics-invoke").ClickAsync(token);
        await description.ExpectTextAsync("Invoke refused.", token);
        await count.ExpectTextAsync("Clicks: 2", token);

        await window.ById("button-semantics-toggle-enabled").ClickAsync(token);
        await window.ById("button-semantics-target").ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 3", token);
    }
}
