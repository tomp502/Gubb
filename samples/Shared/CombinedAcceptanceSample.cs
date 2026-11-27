using Gubb.Controls;
using Gubb.Playground.Shared;

namespace Gubb.Playground;

internal sealed class CombinedAcceptanceSample
{
    private const double MoveDelaySeconds = 3;
    private bool targetAway;
    private bool movePending;
    private int targetClicks;
    private Func<Action, bool>? tryPost;

    private readonly Label title = new() { Text = "Combined acceptance scene", FontSize = 22 };
    private readonly Label instruction1 = new() { Text = "1. Resize/maximise/restore A; type ASCII and Read. Text survives; clicks match controls.", FontSize = 14 };
    private readonly Label instruction2 = new() { Text = "2. Restore normal width. Click Arm, press and hold target; keep the pointer still.", FontSize = 14 };
    private readonly Label instruction3 = new() { Text = "3. After 3 s target moves right; its pressed background clears. It returns 3 s later.", FontSize = 14 };
    private readonly Label instruction4 = new() { Text = "4. Release while away: count stays fixed. Repeat, hold through return, release to activate.", FontSize = 14 };
    private readonly Label instruction5 = new() { Text = "5. Post a background result; expect 500,000,500,000 after a short delay.", FontSize = 14 };
    private readonly Label instruction6 = new() { Text = "6. B has its own field and Read. Close either window and use its sibling; relaunch for reverse order.", FontSize = 14 };
    private readonly Label clickCount = new() { Text = "Target clicks: 0", FontSize = 16 };
    private readonly Label status = new() { Text = "Ready.", FontSize = 16 };
    private readonly Label result = new() { Text = "No background result yet.", FontSize = 16 };

    internal TextBox TextBox { get; }
    internal Button ReadButton { get; }
    internal Label Echo { get; }
    internal Button Target { get; }
    internal Button ArmMoveButton { get; }
    internal Button BackgroundButton { get; }
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal CombinedAcceptanceSample()
    {
        TextBox = new TextBox { Text = "A: type printable ASCII, then click Read" };
        ReadButton = new Button("Read A");
        Echo = new Label { Text = "A echo appears here after Read.", FontSize = 16 };
        ReadButton.Click += (_, _) => Echo.Text = TextBox.Text;

        Target = new Button("Captured target");
        Target.Click += (_, _) =>
        {
            clickCount.Text = $"Target clicks: {++targetClicks}";
            status.Text = "Target activated on release inside.";
        };

        ArmMoveButton = new Button("Arm move out / back");
        ArmMoveButton.Click += (_, _) => ArmMove();
        BackgroundButton = new Button("Post background result");
        BackgroundButton.Click += (_, _) => PostBackgroundResult();

        InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 500));
    }

    internal void AttachPosts(Func<Action, bool> post) => tryPost = post;

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double width = Math.Max(0, viewport.Width - 48);
        double textWidth = Math.Max(0, viewport.Width - 48 - 24 - 150);
        double targetX = targetAway ? Math.Min(244, Math.Max(24, viewport.Width - 204)) : 24;
        return Array.AsReadOnly<ControlPlacement>(
        [
            new(title, new LogicalBounds(24, 14, width, 32)),
            new(instruction1, new LogicalBounds(24, 48, width, 20)),
            new(instruction2, new LogicalBounds(24, 68, width, 20)),
            new(instruction3, new LogicalBounds(24, 88, width, 20)),
            new(instruction4, new LogicalBounds(24, 108, width, 20)),
            new(instruction5, new LogicalBounds(24, 128, width, 20)),
            new(instruction6, new LogicalBounds(24, 148, width, 20)),
            new(TextBox, new LogicalBounds(24, 176, textWidth, 40)),
            new(ReadButton, new LogicalBounds(48 + textWidth, 176, 150, 40)),
            new(Echo, new LogicalBounds(24, 222, width, 26)),
            new(Target, new LogicalBounds(targetX, 256, 180, 46)),
            new(ArmMoveButton, new LogicalBounds(24, 310, 220, 44)),
            new(clickCount, new LogicalBounds(24, 362, width, 22)),
            new(status, new LogicalBounds(24, 388, width, 22)),
            new(BackgroundButton, new LogicalBounds(24, 418, 220, 38)),
            new(result, new LogicalBounds(260, 423, Math.Max(0, width - 236), 28))
        ]);
    }

    private void ArmMove()
    {
        if (movePending) return;
        Func<Action, bool> ownerPosts = tryPost ?? throw new InvalidOperationException("The window post queue has not been attached.");
        movePending = true;
        status.Text = "Target moves right in 3 s; move back to it and hold.";
        _ = MoveTargetAwayAfterDelay(ownerPosts);
    }

    private async Task MoveTargetAwayAfterDelay(Func<Action, bool> ownerPosts)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(MoveDelaySeconds)).ConfigureAwait(false);
            bool accepted = ownerPosts(() =>
            {
                targetAway = true;
                status.Text = "Target moved right. Release now or hold for its return in 3 s.";
                _ = ReturnTargetAfterDelay(ownerPosts);
            });
            if (!accepted) Console.WriteLine("Target move-out post was rejected; the window queue has stopped.");
        }
        catch (Exception error) { Console.Error.WriteLine($"Target move-out worker failed: {error}"); }
    }

    private async Task ReturnTargetAfterDelay(Func<Action, bool> ownerPosts)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(MoveDelaySeconds)).ConfigureAwait(false);
            bool accepted = ownerPosts(() =>
            {
                targetAway = false;
                movePending = false;
                status.Text = "Target returned. The move check can be repeated.";
            });
            if (!accepted) Console.WriteLine("Target return post was rejected; the window queue has stopped.");
        }
        catch (Exception error) { Console.Error.WriteLine($"Target return worker failed: {error}"); }
    }

    private void PostBackgroundResult()
    {
        Func<Action, bool> ownerPosts = tryPost ?? throw new InvalidOperationException("The window post queue has not been attached.");
        result.Text = "Background calculation queued...";
        _ = CalculateBackgroundResult(ownerPosts);
    }

    private async Task CalculateBackgroundResult(Func<Action, bool> ownerPosts)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            long sum = 0;
            for (int value = 1; value <= 1_000_000; value++) sum += value;
            bool accepted = ownerPosts(() => result.Text = $"Background result: {sum:N0}");
            if (!accepted) Console.WriteLine("Background result post was rejected; the window queue has stopped.");
        }
        catch (Exception error) { Console.Error.WriteLine($"Background result worker failed: {error}"); }
    }
}
