using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CalendarDatePickerTests
{
    [Test]
    public void SelectedDayUsesCompiledDefaultThenThemeAndAuthorStylesAndRestoresNormalCascade()
    {
        DateOnly selectedDate = new(2026, 11, 23);
        var calendar = new Calendar(selectedDate) { SelectedDate = selectedDate };
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.AddChild(calendar);
        var resolver = new StyleResolver();
        Assert.That(calendar.TryGetVisibleDay(selectedDate, out Button? day), Is.True);
        Button selectedDay = day!;

        resolver.Update(root);
        AssertBackground(selectedDay, new RgbaColor(51, 102, 204, 255), StyleOrigin.Framework);
        Assert.That(calendar.SelectedDate, Is.EqualTo(selectedDate));
        Assert.That(calendar.TryGetPartDate(selectedDay, out DateOnly mappedDate), Is.True);
        Assert.That(mappedDate, Is.EqualTo(selectedDate));

        StyleSheet[] suppliedThemes =
        [
            SuppliedThemes.GubbLight, SuppliedThemes.GubbDark,
            SuppliedThemes.WindowsXpBlue, SuppliedThemes.Windows7
        ];
        foreach (StyleSheet suppliedTheme in suppliedThemes)
        {
            RgbaColor expectedThemeColour = ReferenceEquals(suppliedTheme, SuppliedThemes.GubbLight)
                ? new RgbaColor(49, 93, 146, 255)
                : ReferenceEquals(suppliedTheme, SuppliedThemes.GubbDark)
                    ? new RgbaColor(0x8d, 0x56, 0x3b, 255)
                    : new RgbaColor(51, 102, 204, 255);
            root.SetThemeStyleSheets([suppliedTheme]);
            resolver.Update(root);
            AssertBackground(selectedDay, expectedThemeColour, StyleOrigin.Theme);

            selectedDay.SetInteractionState(focused: true, focusVisible: true);
            resolver.Update(root);
            AssertBackground(selectedDay, expectedThemeColour, StyleOrigin.Theme);
            selectedDay.SetInteractionState(focused: false);
            resolver.Update(root);

            calendar.IsEnabled = false;
            resolver.Update(root);
            AssertBackground(selectedDay,
                ReferenceEquals(suppliedTheme, SuppliedThemes.GubbDark)
                    ? new RgbaColor(32, 63, 85, 255)
                    : expectedThemeColour,
                StyleOrigin.Theme);
            if (ReferenceEquals(suppliedTheme, SuppliedThemes.GubbDark))
            {
                Assert.That(selectedDay.TryGetEffectiveStyle(StyleProperties.Color, out var disabledText), Is.True);
                Assert.That(disabledText.Value, Is.EqualTo(new RgbaColor(158, 182, 199, 255)));
                Assert.That(disabledText.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
            }
            calendar.IsEnabled = true;
        }

        RgbaColor customButtonColour = new(68, 82, 101, 255);
        root.SetThemeStyleSheets([new StyleSheet([BackgroundRule("button", customButtonColour)])]);
        resolver.Update(root);
        AssertBackground(selectedDay, customButtonColour, StyleOrigin.Theme);

        RgbaColor themeColour = new(30, 150, 90, 255);
        root.SetThemeStyleSheets([new StyleSheet([
            BackgroundRule("button", customButtonColour),
            BackgroundRule(".calendar-day-selected", themeColour)
        ], ThemeAppearance.Dark)]);
        resolver.Update(root);
        AssertBackground(selectedDay, themeColour, StyleOrigin.Theme);

        RgbaColor normalColour = new(238, 238, 238, 255);
        RgbaColor authorColour = new(190, 45, 50, 255);
        root.SetStyleSheets([new StyleSheet([
            BackgroundRule(".calendar-day", normalColour),
            BackgroundRule(".calendar-day.calendar-day-selected", authorColour)
        ])]);
        resolver.Update(root);
        AssertBackground(selectedDay, authorColour, StyleOrigin.Author);
        Assert.That(calendar.SelectedDate, Is.EqualTo(selectedDate));
        Assert.That(calendar.TryGetVisibleDay(selectedDate, out Button? sameDay), Is.True);
        Assert.That(sameDay, Is.SameAs(selectedDay));

        calendar.SelectedDate = null;
        resolver.Update(root);
        AssertBackground(selectedDay, normalColour, StyleOrigin.Author);
        Assert.That(calendar.SelectedDate, Is.Null);
        Assert.That(calendar.TryGetVisibleDay(selectedDate, out sameDay), Is.True);
        Assert.That(sameDay, Is.SameAs(selectedDay));
        Assert.That(calendar.TryGetPartDate(selectedDay, out mappedDate), Is.True);
        Assert.That(mappedDate, Is.EqualTo(selectedDate));
    }

    [Test]
    public void GubbDarkCalendarDaysUseTransparentFacesAndDistinctStates()
    {
        var calendar = new Calendar(new DateOnly(2024, 2, 1))
        {
            SelectedDate = new DateOnly(2024, 2, 1)
        };
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        root.AddChild(calendar);
        var resolver = new StyleResolver();
        resolver.Update(root);

        Button[] cells = calendar.Children.OfType<UiElement>()
            .SelectMany(row => row.Children.OfType<Button>())
            .ToArray();
        Button idleDay = cells.Single(button => button.Caption == "2");
        Button blankDay = cells.First(button => button.Caption.Length == 0);
        Button selectedDay = cells.Single(button => button.Caption == "1");

        Assert.That(idleDay.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> idleBackground), Is.True);
        Assert.That(idleBackground.Value, Is.EqualTo(new RgbaColor(0, 0, 0, 0)));
        Assert.That(idleDay.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> idleEdge), Is.True);
        Assert.That(idleEdge.Value, Is.EqualTo(new RgbaColor(0, 0, 0, 0)));
        Assert.That(blankDay.IsEnabled, Is.False);
        Assert.That(blankDay.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> blankBackground), Is.True);
        Assert.That(blankBackground.Value, Is.EqualTo(new RgbaColor(0, 0, 0, 0)));

        idleDay.SetInteractionState(hovered: true);
        selectedDay.SetInteractionState(hovered: true, focused: true, focusVisible: true);
        resolver.Update(root);
        Assert.That(idleDay.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> hoverBackground), Is.True);
        Assert.That(hoverBackground.Value, Is.EqualTo(new RgbaColor(40, 70, 90, 255)));
        Assert.That(selectedDay.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> selectedBackground), Is.True);
        Assert.That(selectedBackground.Value, Is.EqualTo(new RgbaColor(141, 86, 59, 255)));
        Assert.That(selectedDay.TryGetEffectiveStyle(StyleProperties.Outline,
            out EffectiveStyle<OutlineStyle?> focusOutline), Is.True);
        Assert.That(focusOutline.Value, Is.Not.Null);
    }

    [Test]
    public void CalendarBrowsingPreservesCandidateDayAcrossLeapFebruary()
    {
        var calendar = new Calendar(new DateOnly(2024, 1, 31)) { SelectedDate = new DateOnly(2024, 1, 31) };

        calendar.Browse(1);
        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2024, 2, 1)));
        Assert.That(calendar.TryGetCandidateDay(out Button? februaryDay), Is.True);
        Assert.That(februaryDay!.Caption, Is.EqualTo("29"));
        calendar.Browse(1);
        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2024, 3, 1)));
        Assert.That(calendar.TryGetCandidateDay(out Button? marchDay), Is.True);
        Assert.That(marchDay!.Caption, Is.EqualTo("29"));
    }

    [Test]
    public void TodayMarkerRemainsVisibleBesideSelectionAndFocusInEverySuppliedTheme()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        using var calendar = new Calendar(today) { SelectedDate = today };
        var root = new UiRoot();
        root.AddChild(calendar);
        var resolver = new StyleResolver();
        Assert.That(calendar.TryGetVisibleDay(today, out Button? todayButton), Is.True);

        (StyleSheet Theme, RgbaColor UnselectedMarker)[] themes =
        [
            (SuppliedThemes.GubbDark, new RgbaColor(183, 123, 92, byte.MaxValue)),
            (SuppliedThemes.GubbLight, new RgbaColor(154, 98, 0, byte.MaxValue)),
            (SuppliedThemes.Windows7, new RgbaColor(139, 90, 0, byte.MaxValue)),
            (SuppliedThemes.WindowsXpBlue, new RgbaColor(139, 90, 0, byte.MaxValue))
        ];
        foreach ((StyleSheet theme, RgbaColor unselectedMarker) in themes)
        {
            root.SetThemeStyleSheets([theme]);
            resolver.Update(root);
            Assert.That(todayButton!.HasClass("calendar-day-today"), Is.True);
            Assert.That(todayButton.HasClass("calendar-day-selected"), Is.True);
            todayButton.SetInteractionState(focused: true, focusVisible: true);
            resolver.Update(root);
            if (ReferenceEquals(theme, SuppliedThemes.GubbDark))
            {
                Assert.That(todayButton.TryGetEffectiveStyle(StyleProperties.Outline,
                    out EffectiveStyle<OutlineStyle?> outline), Is.True);
                Assert.That(outline.Value, Is.EqualTo(new OutlineStyle(1,
                    new RgbaColor(240, 198, 170, byte.MaxValue))));
                Assert.That(todayButton.TryGetEffectiveStyle(LayoutProperties.BorderBottomColor,
                    out EffectiveStyle<RgbaColor?> marker), Is.True);
                Assert.That(marker.Value, Is.EqualTo(new RgbaColor(255, 221, 160, byte.MaxValue)));
            }
            else
            {
                Assert.That(todayButton.TryGetEffectiveStyle(LayoutProperties.BorderBottomColor,
                    out EffectiveStyle<RgbaColor?> border), Is.True);
                Assert.That(border.Value, Is.EqualTo(new RgbaColor?(new RgbaColor(255, 240, 166, byte.MaxValue))));
            }
            Assert.That(todayButton.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
                out EffectiveStyle<RgbaColor?> background), Is.True);
            Assert.That(background.Value, Is.Not.Null);
            todayButton.SetInteractionState(focused: false);

            calendar.SelectedDate = null;
            resolver.Update(root);
            if (ReferenceEquals(theme, SuppliedThemes.GubbDark))
            {
                Assert.That(todayButton.TryGetEffectiveStyle(StyleProperties.Outline,
                    out EffectiveStyle<OutlineStyle?> outline), Is.True);
                Assert.That(outline.Value, Is.EqualTo(new OutlineStyle(1, unselectedMarker)));
            }
            else
            {
                Assert.That(todayButton.TryGetEffectiveStyle(LayoutProperties.BorderBottomColor,
                    out EffectiveStyle<RgbaColor?> border), Is.True);
                Assert.That(border.Value, Is.EqualTo(new RgbaColor?(unselectedMarker)));
            }
            calendar.SelectedDate = today;
        }
    }

    [Test]
    public void BrowsingAwayDoesNotMarkAnAdjacentBlankSelectedDateAndReturningDoesNotRaiseSelectionChanged()
    {
        DateOnly selected = new(2024, 1, 31);
        using var calendar = new Calendar(selected) { SelectedDate = selected };
        var changes = new List<CalendarSelectionChangedEventArgs>();
        calendar.SelectionChanged += (_, args) => changes.Add(args);

        calendar.Browse(1);

        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2024, 2, 1)));
        Button januaryCell = calendar.Children.OfType<UiElement>()
            .SelectMany(row => row.Children.OfType<Button>())
            .Single(button => calendar.TryGetPartDate(button, out DateOnly date) && date == selected);
        Assert.That(januaryCell.Caption, Is.Empty);
        Assert.That(januaryCell.IsEnabled, Is.False);
        Assert.That(januaryCell.HasClass("calendar-day-selected"), Is.False);
        Assert.That(januaryCell.HasClass("calendar-day-today"), Is.False);
        Button[] blankCells = calendar.Children.OfType<UiElement>()
            .SelectMany(row => row.Children.OfType<Button>())
            .Where(button => button.Caption.Length == 0)
            .ToArray();
        Assert.That(blankCells, Is.Not.Empty);
        Assert.That(blankCells.All(button => !button.HasClass("calendar-day-selected") &&
            !button.HasClass("calendar-day-today")), Is.True);
        Assert.That(calendar.SelectedDate, Is.EqualTo(selected), "Browsing changes the displayed month, not the selected value.");
        Assert.That(changes, Is.Empty);

        calendar.Browse(-1);

        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2024, 1, 1)));
        Assert.That(calendar.TryGetVisibleDay(selected, out Button? returnedCell), Is.True);
        Assert.That(returnedCell!.Caption, Is.EqualTo("31"));
        Assert.That(calendar.TryGetPartDate(returnedCell, out DateOnly returnedDate), Is.True);
        Assert.That(returnedDate, Is.EqualTo(selected));
        Assert.That(returnedCell.HasClass("calendar-day-selected"), Is.True);
        Assert.That(changes, Is.Empty, "Showing the selected date again does not publish another selection event.");
    }

    [Test]
    public void CalendarSpaceReleaseCannotSelectAFormerlyEligibleDayAfterRangeChanges()
    {
        DateOnly initial = new(2026, 1, 10);
        DateOnly focusedDate = new(2026, 1, 15);
        DateOnly firstAllowed = new(2026, 1, 20);
        var calendar = new Calendar(initial) { SelectedDate = initial };
        var selectionChanges = new List<CalendarSelectionChangedEventArgs>();
        calendar.SelectionChanged += (_, args) => selectionChanges.Add(args);
        using var root = new UiRoot();
        root.AddChild(calendar);
        TextContentMeasurer measureText = (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: measureText);
        var viewport = new LogicalBounds(0, 0, 420, 360);
        coordinator.Update(viewport);

        Assert.That(calendar.TryGetVisibleDay(focusedDate, out Button? oldDay), Is.True);
        Assert.That(oldDay, Is.Not.Null);
        Assert.That(calendar.TryGetPartDate(oldDay!, out DateOnly mappedBeforePress), Is.True);
        Assert.That(mappedBeforePress, Is.EqualTo(focusedDate));
        Assert.That(coordinator.SetKeyboardTarget(oldDay!), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(oldDay));
        coordinator.SpacePressed(isRepeat: false);
        Assert.That(coordinator.HasInputInteraction, Is.True);

        calendar.SetRange(firstAllowed, new DateOnly(2026, 2, 28));
        coordinator.Update(viewport);
        Assert.That(calendar.SelectedDate, Is.Null);
        Assert.That(oldDay!.IsEnabled, Is.False);
        Assert.That(calendar.TryGetVisibleDay(firstAllowed, out Button? currentDay), Is.True);
        Assert.That(currentDay!.IsEnabled, Is.True);
        Assert.That(selectionChanges.Select(change => (change.OldDate, change.NewDate)), Is.EqualTo(new[] { ((DateOnly?)initial, (DateOnly?)null) }));

        coordinator.SpaceReleased();
        Assert.That(calendar.SelectedDate, Is.Null,
            "Releasing the Space press captured for the now unavailable day must not select another date.");
        Assert.That(coordinator.HasInputInteraction, Is.False);
        Assert.That(selectionChanges.Select(change => (change.OldDate, change.NewDate)), Is.EqualTo(new[] { ((DateOnly?)initial, (DateOnly?)null) }));

        Assert.That(coordinator.SetKeyboardTarget(currentDay), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(currentDay));
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(calendar.SelectedDate, Is.EqualTo(firstAllowed),
            "A fresh Space press on the explicitly focused, in-range day remains eligible.");
        Assert.That(selectionChanges.Select(change => (change.OldDate, change.NewDate)), Is.EqualTo(new[]
        {
            ((DateOnly?)initial, (DateOnly?)null),
            ((DateOnly?)null, (DateOnly?)firstAllowed)
        }));
    }

    [Test]
    public void CalendarRangeClampsNavigationAndClearsExcludedSelectionOnce()
    {
        var calendar = new Calendar(new DateOnly(2026, 4, 1)) { SelectedDate = new DateOnly(2026, 4, 4) };
        var changes = new List<CalendarSelectionChangedEventArgs>();
        calendar.SelectionChanged += (_, args) => changes.Add(args);
        calendar.SetRange(new DateOnly(2026, 4, 10), new DateOnly(2026, 4, 12));

        Assert.That(calendar.SelectedDate, Is.Null);
        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2026, 4, 1)));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].OldDate, Is.EqualTo(new DateOnly(2026, 4, 4)));
        Assert.That(changes[0].NewDate, Is.Null);
        Assert.That(calendar.Navigate(EditorKey.Home, out _), Is.True);
        Assert.That(calendar.Navigate(EditorKey.Left, out _), Is.True);
        Assert.That(calendar.Navigate(EditorKey.End, out _), Is.True);
        Assert.That(calendar.TryGetCandidateDay(out Button? day), Is.True);
        Assert.That(day!.Caption, Is.EqualTo("12"));
    }

    [Test]
    public void CalendarRejectsNonIntersectingMonthWithoutChangingRangeOrSelection()
    {
        var calendar = new Calendar(new DateOnly(2025, 2, 1)) { SelectedDate = new DateOnly(2025, 2, 14) };
        calendar.SetRange(new DateOnly(2025, 2, 10), new DateOnly(2025, 2, 20));

        Assert.That(() => calendar.DisplayMonth = new DateOnly(2025, 1, 1), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2025, 2, 1)));
        Assert.That(calendar.SelectedDate, Is.EqualTo(new DateOnly(2025, 2, 14)));
        Assert.That(() => calendar.SetRange(new DateOnly(2025, 3, 1), new DateOnly(2025, 2, 1)), Throws.TypeOf<ArgumentException>());
        Assert.That(calendar.MinimumDate, Is.EqualTo(new DateOnly(2025, 2, 10)));
        Assert.That(calendar.MaximumDate, Is.EqualTo(new DateOnly(2025, 2, 20)));
    }

    [Test]
    public void DatePickerRangeChangeClearsExcludedSelectionAfterCommittingRange()
    {
        var picker = new DatePicker(new DateOnly(2026, 8, 15));
        var changes = new List<CalendarSelectionChangedEventArgs>();
        picker.SelectionChanged += (_, args) =>
        {
            Assert.That(picker.SelectedDate, Is.Null);
            Assert.That(picker.MinimumDate, Is.EqualTo(new DateOnly(2026, 9, 1)));
            Assert.That(picker.MaximumDate, Is.EqualTo(new DateOnly(2026, 9, 30)));
            changes.Add(args);
        };

        picker.SetRange(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30));

        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].OldDate, Is.EqualTo(new DateOnly(2026, 8, 15)));
        Assert.That(changes[0].NewDate, Is.Null);
    }

    [Test]
    public void DatePickerRejectsOutOfRangeAndReversedRangeWithoutPublishing()
    {
        var picker = new DatePicker(new DateOnly(2026, 8, 15));
        int changes = 0;
        picker.SelectionChanged += (_, _) => changes++;
        picker.SetRange(new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));

        Assert.That(() => picker.SelectedDate = new DateOnly(2026, 9, 1), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(() => picker.SetRange(new DateOnly(2026, 9, 1), new DateOnly(2026, 8, 1)), Throws.TypeOf<ArgumentException>());

        Assert.That(picker.SelectedDate, Is.EqualTo(new DateOnly(2026, 8, 15)));
        Assert.That(picker.MinimumDate, Is.EqualTo(new DateOnly(2026, 8, 1)));
        Assert.That(picker.MaximumDate, Is.EqualTo(new DateOnly(2026, 8, 31)));
        Assert.That(changes, Is.Zero);
    }

    [Test]
    public void MaskedDatePickerRejectsOutOfRangeDraftAndEnterClearsSelectionOnce()
    {
        DateOnly initial = new(2026, 6, 15);
        var picker = new DatePicker(initial, PickerInputMode.Masked);
        var editor = picker.Children.OfType<TextBox>().Single();
        picker.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        picker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        picker.SetRange(new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30));
        var otherTarget = new Button("Other target");
        otherTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        otherTarget.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        otherTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        using var root = new UiRoot();
        root.AddChild(picker);
        root.AddChild(otherTarget);
        TextContentMeasurer measureText = (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: measureText);
        coordinator.Update(new LogicalBounds(0, 0, 420, 160));
        var changes = new List<CalendarSelectionChangedEventArgs>();
        picker.SelectionChanged += (_, args) => changes.Add(args);

        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.EditorKeyPressed(EditorKey.SelectAll, shift: false, control: true), Is.True);
        coordinator.InputText("20260701");
        Assert.That(editor.Text, Is.EqualTo("2026-07-01"));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(picker.SelectedDate, Is.EqualTo(initial), "A complete date outside the inclusive range must not commit.");
        Assert.That(changes, Is.Empty);

        Assert.That(coordinator.SetKeyboardTarget(otherTarget), Is.True,
            "Moving ordinary focus away must restore the rejected draft from the committed value.");
        Assert.That(editor.Text, Is.EqualTo("2026-06-15"));
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        Assert.That(coordinator.EditorKeyPressed(EditorKey.SelectAll, shift: false, control: true), Is.True);
        Assert.That(coordinator.EditorKeyPressed(EditorKey.Delete, shift: false, control: false), Is.True);
        Assert.That(editor.Text, Is.EqualTo("____-__-__"));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);

        Assert.That(picker.SelectedDate, Is.Null);
        Assert.That(editor.Text, Is.EqualTo("____-__-__"));
        Assert.That(changes.Select(change => (change.OldDate, change.NewDate)),
            Is.EqualTo(new[] { ((DateOnly?)initial, (DateOnly?)null) }),
            "Clearing the masked value must publish exactly one selection change.");
    }

    [Test]
    public void DatePickerSessionCommitsNavigatedCalendarDayThroughInMemoryContext()
    {
        using var fixture = new DatePickerFixture(new DateOnly(2024, 2, 28));
        var changes = new List<CalendarSelectionChangedEventArgs>();
        fixture.Picker.SelectionChanged += (_, args) => changes.Add(args);
        fixture.Open();
        fixture.Picker.DisplayFormat = "dd MMM yyyy";
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("28 Feb 2024"));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 28)));

        PopupRouteResult moved = fixture.Session.RouteKey(fixture.Context, PopupKey.Right, false, false, false, false, false);
        Assert.That(moved.Route, Is.EqualTo(PopupRoute.Consumed));
        fixture.ObserveOverlay();
        Assert.That(fixture.Session.TestingCalendar!.CandidateDate, Is.EqualTo(new DateOnly(2024, 2, 29)));
        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context, PopupKey.Enter, false, false, false, false, false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));

        fixture.Session.CommitPending(fixture.Context);

        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 29)));
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("29 Feb 2024"));
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.BeforeCommitCalls, Is.EqualTo(1));
        Assert.That(changes.Select(change => (change.OldDate, change.NewDate)),
            Is.EqualTo([(new DateOnly(2024, 2, 28), (DateOnly?)new DateOnly(2024, 2, 29))]));
    }

    [Test]
    public void DatePickerKeyboardNavigationShowsCueAfterPointerInput()
    {
        using var fixture = new DatePickerFixture(new DateOnly(2024, 2, 28));
        fixture.Open();
        ControlCoordinator overlay = fixture.Session.Controls!;
        overlay.SetShowFocusCues(show: false);
        Assert.That(overlay.FocusedControl?.IsFocusVisible, Is.False);

        fixture.Session.RouteKey(fixture.Context, PopupKey.Right, false, false, false, false, false);

        Assert.That(overlay.FocusedControl?.IsFocusVisible, Is.True);
    }

    [Test]
    public void DatePickerBackUsesItsAllocatedButtonAndEscapeReturnsOneLevelBeforeClosing()
    {
        using var fixture = new DatePickerFixture(new DateOnly(2024, 2, 29));
        var changes = new List<CalendarSelectionChangedEventArgs>();
        fixture.Picker.SelectionChanged += (_, args) => changes.Add(args);
        fixture.Open();

        Calendar calendar = fixture.Session.TestingCalendar!;
        ControlCoordinator controls = fixture.Session.Controls!;
        Button heading = (Button)((UiElement)calendar.InternalChildren[0]).InternalChildren[1];
        Click(controls, heading);
        fixture.ObserveOverlay();
        Assert.That(calendar.TryGetCandidateCell(out Button? month), Is.True);
        Assert.That(month!.Caption, Is.EqualTo("Feb"));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 29)));
        Assert.That(changes, Is.Empty);

        var backRow = (UiElement)calendar.InternalChildren[2];
        Button back = backRow.Children.OfType<Button>().Single();
        Assert.That(controls.TryGetDisplayPlacement(back, out LogicalBounds backBounds,
            out LogicalBounds backClip, completedLayoutOnly: true), Is.True);
        LogicalBounds visibleBack = backBounds.Intersect(backClip);
        double backX = visibleBack.X + visibleBack.Width / 2;
        double backY = visibleBack.Y + visibleBack.Height / 2;
        Assert.That(controls.TryGetActualHitPlacement(backX, backY, out Control? actualBack, out _, out _, out _,
            completedLayoutOnly: true), Is.True);
        Assert.That(actualBack, Is.SameAs(back));
        controls.PointerPressed(backX, backY);
        controls.PointerReleased(backX, backY);
        fixture.ObserveOverlay();
        Assert.That(calendar.TryGetCandidateDay(out Button? day), Is.True);
        Assert.That(day!.Caption, Is.EqualTo("29"));
        Assert.That(fixture.Session.Controls!.FocusedControl, Is.SameAs(day));

        Click(controls, heading);
        fixture.ObserveOverlay();
        controls.SetKeyboardTarget(heading);
        controls.SetKeyboardFocus(true);
        PopupRouteResult enterYears = fixture.Session.RouteKey(fixture.Context, PopupKey.Enter,
            false, false, false, false, false);
        Assert.That(enterYears.Route, Is.EqualTo(PopupRoute.Consumed));
        fixture.ObserveOverlay();
        Assert.That(fixture.Session.TestingCalendar!.TryGetCandidateCell(out Button? year), Is.True);
        Assert.That(year!.Caption, Is.EqualTo("2024"));

        PopupRouteResult backToMonths = fixture.Session.RouteKey(fixture.Context, PopupKey.Escape,
            false, false, false, false, false);
        Assert.That(backToMonths.Route, Is.EqualTo(PopupRoute.Consumed));
        fixture.ObserveOverlay();
        Assert.That(fixture.Session.TestingCalendar!.TryGetCandidateCell(out Button? returnedMonth), Is.True);
        Assert.That(returnedMonth!.Caption, Is.EqualTo("Feb"));
        PopupRouteResult backToDays = fixture.Session.RouteKey(fixture.Context, PopupKey.Escape,
            false, false, false, false, false);
        Assert.That(backToDays.Route, Is.EqualTo(PopupRoute.Consumed));
        fixture.ObserveOverlay();
        Assert.That(fixture.Session.TestingCalendar!.TryGetCandidateDay(out Button? returnedDay), Is.True);
        Assert.That(returnedDay!.Caption, Is.EqualTo("29"));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 29)));
        Assert.That(changes, Is.Empty);

        PopupRouteResult dismiss = fixture.Session.RouteKey(fixture.Context, PopupKey.Escape,
            false, false, false, false, false);
        Assert.That(dismiss.Route, Is.EqualTo(PopupRoute.Cancel));
        fixture.Session.Dismiss(fixture.Context, restoreFocus: true);
        Assert.That(fixture.Session.IsOpen, Is.False);
    }

    [Test]
    public void StandaloneCalendarEscapeReturnsFromYearsToMonthsAndMonthsToSelectedDay()
    {
        DateOnly selected = new(2024, 2, 29);
        using var root = new UiRoot();
        var calendar = new Calendar(selected) { SelectedDate = selected };
        root.AddChild(calendar);
        TextContentMeasurer measureText = (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: measureText);
        coordinator.Update(new LogicalBounds(0, 0, 420, 360));
        coordinator.SetKeyboardFocus(true);
        var changes = new List<CalendarSelectionChangedEventArgs>();
        calendar.SelectionChanged += (_, args) => changes.Add(args);

        Button heading = (Button)((UiElement)calendar.InternalChildren[0]).InternalChildren[1];
        Click(coordinator, heading);
        coordinator.Update(new LogicalBounds(0, 0, 420, 360));
        Assert.That(calendar.TryGetCandidateCell(out Button? selectedMonth), Is.True);
        Assert.That(selectedMonth!.Caption, Is.EqualTo("Feb"));
        Click(coordinator, heading);
        coordinator.Update(new LogicalBounds(0, 0, 420, 360));
        Assert.That(calendar.TryGetCandidateCell(out Button? selectedYear), Is.True);
        Assert.That(selectedYear!.Caption, Is.EqualTo("2024"));
        Assert.That(coordinator.SetKeyboardTarget(selectedYear), Is.True);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Escape, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(calendar.TryGetCandidateCell(out Button? returnedMonth), Is.True);
        Assert.That(returnedMonth!.Caption, Is.EqualTo("Feb"));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(returnedMonth));
        coordinator.Update(new LogicalBounds(0, 0, 420, 360));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Escape, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(calendar.TryGetCandidateDay(out Button? returnedDay), Is.True);
        Assert.That(returnedDay!.Caption, Is.EqualTo("29"));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(returnedDay));
        Assert.That(calendar.SelectedDate, Is.EqualTo(selected));
        Assert.That(changes, Is.Empty, "Changing calendar views does not publish a selected date.");
    }

    [Test]
    public void CalendarNavigationMovesFocusToTheNewDateAndKeepsCallbackFocus()
    {
        DateOnly marchThirtyFirst = new(2025, 3, 31);
        DateOnly aprilFirst = new(2025, 4, 1);
        var calendar = new Calendar(marchThirtyFirst) { SelectedDate = marchThirtyFirst };
        var otherTarget = new Button("Other target");
        otherTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        otherTarget.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        otherTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        using var root = new UiRoot();
        root.AddChild(calendar);
        root.AddChild(otherTarget);
        TextContentMeasurer measureText = (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: measureText);
        coordinator.Update(new LogicalBounds(0, 0, 420, 360));
        Assert.That(calendar.TryGetVisibleDay(marchThirtyFirst, out Button? marchThirtyFirstButton), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(marchThirtyFirstButton!), Is.True);
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(calendar.CandidateDate, Is.EqualTo(aprilFirst));
        Assert.That(calendar.TryGetVisibleDay(aprilFirst, out Button? aprilFirstButton), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(aprilFirstButton));

        calendar.SelectionChanged += (_, _) => Assert.That(coordinator.SetKeyboardTarget(otherTarget), Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(calendar.SelectedDate, Is.EqualTo(aprilFirst));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(otherTarget));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.False);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(otherTarget));
    }

    private static void Click(ControlCoordinator controls, Button button)
    {
        Assert.That(controls.TryGetDisplayPlacement(button, out LogicalBounds bounds,
            out LogicalBounds clip, completedLayoutOnly: true), Is.True);
        LogicalBounds visible = bounds.Intersect(clip);
        double x = visible.X + visible.Width / 2;
        double y = visible.Y + visible.Height / 2;
        Assert.That(controls.TryGetActualHitPlacement(x, y, out Control? actual, out _, out _, out _,
            completedLayoutOnly: true), Is.True);
        Assert.That(actual, Is.SameAs(button));
        controls.PointerPressed(x, y);
        controls.PointerReleased(x, y);
    }

    [Test]
    public void DatePickerFormatChangeDuringOpenDraftDoesNotSelectUntilCommitAndInvalidFormatIsAtomic()
    {
        using var fixture = new DatePickerFixture(new DateOnly(2024, 2, 28));
        var changes = new List<CalendarSelectionChangedEventArgs>();
        fixture.Picker.SelectionChanged += (_, args) => changes.Add(args);
        fixture.Open();

        fixture.Session.RouteKey(fixture.Context, PopupKey.Right, false, false, false, false, false);
        fixture.Picker.DisplayFormat = "dd/MM/yyyy";
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("28/02/2024"));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 28)));
        Assert.That(changes, Is.Empty);
        Assert.That(() => fixture.Picker.DisplayFormat = "not-a-format-zzz", Throws.TypeOf<FormatException>());
        Assert.That(fixture.Picker.DisplayFormat, Is.EqualTo("dd/MM/yyyy"));
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("28/02/2024"));

        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context, PopupKey.Enter, false, false, false, false, false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
        fixture.Session.CommitPending(fixture.Context);
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 29)));
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("29/02/2024"));
        Assert.That(changes.Select(change => (change.OldDate, change.NewDate)),
            Is.EqualTo([(new DateOnly(2024, 2, 28), (DateOnly?)new DateOnly(2024, 2, 29))]));
    }

    [Test]
    public void DatePickerSessionEscapeCancelsTentativeDayWithoutChangingSelection()
    {
        using var fixture = new DatePickerFixture(new DateOnly(2024, 2, 28));
        var changes = new List<CalendarSelectionChangedEventArgs>();
        fixture.Picker.SelectionChanged += (_, args) => changes.Add(args);
        fixture.Open();
        Assert.That(fixture.MainKeyboardFocused, Is.False);
        fixture.Session.RouteKey(fixture.Context, PopupKey.Right, false, false, false, false, false);

        PopupRouteResult escape = fixture.Session.RouteKey(fixture.Context, PopupKey.Escape, false, false, false, false, false);
        Assert.That(escape.Route, Is.EqualTo(PopupRoute.Cancel));
        fixture.Session.Dismiss(fixture.Context, restoreFocus: true);

        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 28)));
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.MainKeyboardFocused, Is.True);
        Assert.That(changes, Is.Empty);
    }

    [Test]
    public void DatePickerOutsidePressConsumesOnlyTheMatchingReleaseAfterCancellation()
    {
        DateOnly selected = new(2026, 11, 3);
        using var fixture = new DatePickerFixture(selected);
        fixture.Open();
        LogicalBounds popup = fixture.Session.Bounds;
        double outsideX = fixture.Context.ContentBounds.Right - 10;
        double outsideY = fixture.Context.ContentBounds.Bottom - 10;
        Assert.That(popup.Contains(outsideX, outsideY), Is.False);
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        var right = new MenuPointerButton(MenuPointerButtonKind.Right);

        PopupRouteResult press = fixture.Session.RoutePointer(fixture.Context, PopupPointerEvent.Press,
            left, outsideX, outsideY);
        Assert.That(press.Route, Is.EqualTo(PopupRoute.Cancel));
        fixture.Session.Dismiss(fixture.Context, restoreFocus: true);
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.Session.HasConsumedReleases, Is.True);
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(selected));
        Assert.That(fixture.MainKeyboardFocused, Is.True);

        PopupRouteResult unrelatedRelease = fixture.Session.RoutePointer(fixture.Context,
            PopupPointerEvent.Release, right, outsideX, outsideY);
        Assert.That(unrelatedRelease.Route, Is.EqualTo(PopupRoute.ContinueContent));
        Assert.That(fixture.Session.HasConsumedReleases, Is.True);

        PopupRouteResult matchingRelease = fixture.Session.RoutePointer(fixture.Context,
            PopupPointerEvent.Release, left, outsideX, outsideY);
        Assert.That(matchingRelease.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.HasConsumedReleases, Is.False);

        PopupRouteResult secondRelease = fixture.Session.RoutePointer(fixture.Context,
            PopupPointerEvent.Release, left, outsideX, outsideY);
        Assert.That(secondRelease.Route, Is.EqualTo(PopupRoute.ContinueContent));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(selected));
        Assert.That(fixture.MainKeyboardFocused, Is.True);
    }

    [Test]
    public void DatePickerDateLocatorExpiresOnMonthChangeDisableAndPopupRetirement()
    {
        using var fixture = new DatePickerFixture(new DateOnly(2026, 11, 3));
        fixture.Open();
        Assert.That(fixture.Session.TestingCalendar, Is.Not.Null);
        Calendar calendar = fixture.Session.TestingCalendar!;
        long ownerIdentity = fixture.Picker.TestingIdentity;
        long ownerAttachment = fixture.Picker.AttachmentVersion;
        long popupGeneration = fixture.Session.TestingPopupGeneration;
        DateOnly displayMonth = calendar.DisplayMonth;
        long mappingRevision = calendar.MappingRevision;
        DateOnly date = new(2026, 11, 3);

        Assert.That(fixture.Session.ValidateTestingDateLocator(ownerIdentity, ownerAttachment,
            popupGeneration, mappingRevision, displayMonth, date, null, null, out _, out _, out _), Is.True);

        calendar.Browse(1);
        fixture.ObserveOverlay();
        Assert.That(fixture.Session.ValidateTestingDateLocator(ownerIdentity, ownerAttachment,
            popupGeneration, mappingRevision, displayMonth, date, null, null, out _, out _, out _), Is.False);

        calendar.Browse(-1);
        fixture.ObserveOverlay();
        mappingRevision = calendar.MappingRevision;
        calendar.IsEnabled = false;
        fixture.ObserveOverlay();
        Assert.That(fixture.Session.ValidateTestingDateLocator(ownerIdentity, ownerAttachment,
            popupGeneration, mappingRevision, displayMonth, date, null, null, out _, out _, out _), Is.False);
        calendar.IsEnabled = true;

        fixture.Session.Dismiss(fixture.Context, restoreFocus: true);
        Assert.That(fixture.Session.ValidateTestingDateLocator(ownerIdentity, ownerAttachment,
            popupGeneration, mappingRevision, displayMonth, date, null, null, out _, out _, out _), Is.False);
    }

    [Test]
    public void DatePickerBrowseCancelReopenAndCommitKeepsSelectionUntilOneExactCommit()
    {
        DateOnly initial = new(2026, 11, 3);
        DateOnly target = new(2026, 12, 3);
        using var fixture = new DatePickerFixture(initial);
        var changes = new List<CalendarSelectionChangedEventArgs>();
        fixture.Picker.SelectionChanged += (_, args) => changes.Add(args);

        fixture.Open();
        long firstPopup = fixture.Session.TestingPopupGeneration;
        Assert.That(fixture.Session.TestingCalendar, Is.Not.Null);
        Calendar firstCalendar = fixture.Session.TestingCalendar!;
        long firstMapping = firstCalendar.MappingRevision;
        DateOnly firstMonth = firstCalendar.DisplayMonth;
        firstCalendar.Browse(1);
        fixture.ObserveOverlay();
        Assert.That(firstCalendar.DisplayMonth, Is.EqualTo(new DateOnly(2026, 12, 1)));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(initial));
        Assert.That(changes, Is.Empty);
        PopupRouteResult escape = fixture.Session.RouteKey(fixture.Context, PopupKey.Escape,
            false, false, false, false, false);
        Assert.That(escape.Route, Is.EqualTo(PopupRoute.Cancel));
        fixture.Session.Dismiss(fixture.Context, restoreFocus: true);
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(initial));
        Assert.That(fixture.MainKeyboardFocused, Is.True);
        Assert.That(changes, Is.Empty);

        fixture.Reopen();
        long secondPopup = fixture.Session.TestingPopupGeneration;
        Assert.That(secondPopup, Is.GreaterThan(firstPopup));
        Assert.That(fixture.Session.ValidateTestingDateLocator(fixture.Picker.TestingIdentity,
            fixture.Picker.AttachmentVersion, firstPopup, firstMapping, firstMonth, initial,
            null, null, out _, out _, out _), Is.False);
        Assert.That(fixture.Session.TestingCalendar, Is.Not.Null);
        Calendar secondCalendar = fixture.Session.TestingCalendar!;
        for (int day = 0; day < target.DayNumber - initial.DayNumber; day++)
            _ = fixture.Session.RouteKey(fixture.Context, PopupKey.Right, false, false, false, false, false);
        Assert.That(secondCalendar.CandidateDate, Is.EqualTo(target));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(initial));
        Assert.That(changes, Is.Empty);

        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context, PopupKey.Enter,
            false, false, false, false, false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
        fixture.Session.CommitPending(fixture.Context);

        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(target));
        Assert.That(changes.Select(change => (change.OldDate, change.NewDate)),
            Is.EqualTo(new[] { ((DateOnly?)initial, (DateOnly?)target) }));
        Assert.That(fixture.MainKeyboardFocused, Is.True);
    }

    private sealed class DatePickerFixture : IDisposable
    {
        private static readonly LogicalBounds Content = new(0, 0, 500, 400);
        private static readonly TextContentMeasurer MeasureText = (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        private readonly ControlCoordinator _coordinator;
        internal DatePicker Picker { get; }
        internal DatePickerSession Session { get; private set; }
        internal PopupOperationContext Context { get; }
        internal int BeforeCommitCalls { get; private set; }
        internal bool MainKeyboardFocused => _coordinator.CaptureMenuInputState().KeyboardFocused;

        internal DatePickerFixture(DateOnly initial)
        {
            Picker = new DatePicker(initial);
            Picker.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
            Picker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
            var root = new UiRoot();
            root.AddChild(Picker);
            _coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
            _coordinator.Update(Content);
            Assert.That(_coordinator.SetKeyboardTarget(Picker.Part), Is.True);
            _coordinator.SetKeyboardFocus(true);
            Assert.That(_coordinator.TryGetPopupOwnerPlacement(Picker, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
            var request = new PopupOpenRequest(Picker, Picker.Part, _coordinator, PopupInvocation.Keyboard,
                bounds, clip, _coordinator.KeyboardFocusRevision);
            Session = new DatePickerSession(request, null, MeasureText, static () => { });
            Context = new PopupOperationContext(_coordinator, Content, 1,
                static () => new(true, true, true, false, false, true, 1),
                () => _coordinator.Update(Content), static () => { }, static () => { }, () => BeforeCommitCalls++);
        }

        internal void Open()
        {
            Assert.That(Session.TryOpen(Context), Is.EqualTo(PopupOpenResult.Opened));
            ObserveOverlay();
        }

        internal void ObserveOverlay() => Assert.That(Session.Observe(Context), Is.True);

        internal void Reopen()
        {
            Assert.That(_coordinator.TryGetPopupOwnerPlacement(Picker, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
            var request = new PopupOpenRequest(Picker, Picker.Part, _coordinator, PopupInvocation.Keyboard,
                bounds, clip, _coordinator.KeyboardFocusRevision);
            Session.Dispose();
            Session = new DatePickerSession(request, null, MeasureText, static () => { });
            Open();
        }

        public void Dispose()
        {
            Session.Dispose();
            _coordinator.Dispose();
        }
    }

    private static StyleRule BackgroundRule(string selector, RgbaColor colour) =>
        new(selector, new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.From(colour)));

    private static void AssertBackground(Button day, RgbaColor expected, StyleOrigin origin)
    {
        Assert.That(day.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(new RgbaColor?(expected)));
        Assert.That(effective.Source.Origin, Is.EqualTo(origin));
    }
}
