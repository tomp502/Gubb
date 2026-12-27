using System.Reflection;
using Gubb.UiPilot;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class DashboardPanelPlacementTests
{
    private static readonly Func<GubbTestWindowPlacement, GubbTestWindowPlacement, bool,
        (int Left, int Top)> ChooseDestination = Assembly.Load("Gubb.UiPilot.Runner")
        .GetType("DashboardPanelCase", throwOnError: true)!
        .GetMethod("ChoosePanelDestination", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<GubbTestWindowPlacement, GubbTestWindowPlacement, bool, (int Left, int Top)>>();
    private static readonly Func<GubbTestWindowPlacement, GubbTestWindowPlacement, bool, bool> HasClearance =
        Assembly.Load("Gubb.UiPilot.Runner").GetType("DashboardPanelCase", throwOnError: true)!
            .GetMethod("PanelHasClearance", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<GubbTestWindowPlacement, GubbTestWindowPlacement, bool, bool>>();

    [Test]
    public void Already_clear_panel_needs_no_caption_move_even_when_resize_is_planned()
    {
        GubbTestWindowPlacement owner = Placement(100, 100, 600, 500, 0, 0, 1000, 800, 120);
        GubbTestWindowPlacement panel = Placement(762, 100, 962, 350, 0, 0, 1000, 800, 120);

        Assert.That(HasClearance(owner, panel, true), Is.True);
        Assert.That(HasClearance(owner, panel, false), Is.True);
    }

    [Test]
    public void Panel_that_clears_current_owner_but_not_its_planned_resize_still_needs_moving()
    {
        GubbTestWindowPlacement owner = Placement(100, 100, 600, 500, 0, 0, 1000, 800, 120);
        GubbTestWindowPlacement panel = Placement(702, 100, 902, 350, 0, 0, 1000, 800, 120);

        Assert.That(HasClearance(owner, panel, false), Is.True);
        Assert.That(HasClearance(owner, panel, true), Is.False);
    }

    private static readonly Func<TimeSpan, TimeSpan> RemainingBurstWindow = Assembly.Load("Gubb.UiPilot.Runner")
        .GetType("DashboardPanelCase", throwOnError: true)!
        .GetMethod("RemainingBurstWindow", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<TimeSpan, TimeSpan>>();

    [Test]
    public void Destination_reserves_the_requested_owner_resize_on_the_right()
    {
        GubbTestWindowPlacement owner = Placement(100, 100, 600, 500, 0, 0, 1000, 800, 120);
        GubbTestWindowPlacement panel = Placement(200, 200, 400, 350, 0, 0, 1000, 800, 120);

        (int left, int top) = Choose(owner, panel, resize: true);

        Assert.That((left, top), Is.EqualTo((762, 100)));
    }

    [Test]
    public void Destination_uses_the_left_when_the_expanded_owner_leaves_no_room_on_the_right()
    {
        GubbTestWindowPlacement owner = Placement(300, 100, 900, 500, 0, 0, 1000, 800, 96);
        GubbTestWindowPlacement panel = Placement(350, 180, 550, 330, 0, 0, 1000, 800, 96);

        (int left, int top) = Choose(owner, panel, resize: true);

        Assert.That((left, top), Is.EqualTo((88, 100)));
    }

    [Test]
    public void Destination_uses_vertical_clearance_when_neither_horizontal_side_fits()
    {
        GubbTestWindowPlacement owner = Placement(100, 100, 500, 500, 0, 0, 600, 800, 96);
        GubbTestWindowPlacement panel = Placement(150, 150, 350, 300, 0, 0, 600, 800, 96);

        (int left, int top) = Choose(owner, panel, resize: true);

        Assert.That((left, top), Is.EqualTo((100, 512)));
    }

    [Test]
    public void Destination_fails_when_no_side_fits_the_current_work_area()
    {
        GubbTestWindowPlacement owner = Placement(50, 50, 550, 550, 0, 0, 600, 600, 96);
        GubbTestWindowPlacement panel = Placement(100, 100, 500, 300, 0, 0, 600, 600, 96);

        Assert.Throws<InvalidOperationException>(() =>
            Choose(owner, panel, resize: true));
    }

    [Test]
    public void Burst_wait_counts_interactions_towards_its_scheduled_window()
    {
        Assert.That(RemainingBurstWindow(TimeSpan.FromSeconds(22)), Is.EqualTo(TimeSpan.FromSeconds(8)));
        Assert.That(RemainingBurstWindow(TimeSpan.FromSeconds(30)), Is.EqualTo(TimeSpan.Zero));
        Assert.That(RemainingBurstWindow(TimeSpan.FromSeconds(34)), Is.EqualTo(TimeSpan.Zero));
    }

    private static GubbTestWindowPlacement Placement(int left, int top, int right, int bottom,
        int workLeft, int workTop, int workRight, int workBottom, uint dpi)
        => new(left, top, right, bottom, workLeft, workTop, workRight, workBottom, dpi);

    private static (int Left, int Top) Choose(GubbTestWindowPlacement owner,
        GubbTestWindowPlacement panel, bool resize) => ChooseDestination(owner, panel, resize);
}
