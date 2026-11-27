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
        root.Add(calendar);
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
            SuppliedThemes.Gubb, SuppliedThemes.GubbLight, SuppliedThemes.GubbDark,
            SuppliedThemes.WinFormsLight, SuppliedThemes.WinFormsDark,
            SuppliedThemes.WindowsXpBlue, SuppliedThemes.Windows7
        ];
        foreach (StyleSheet suppliedTheme in suppliedThemes)
        {
            root.SetThemeStyleSheets([suppliedTheme]);
            resolver.Update(root);
            AssertBackground(selectedDay, new RgbaColor(51, 102, 204, 255), StyleOrigin.Theme);

            selectedDay.SetState(focused: true);
            resolver.Update(root);
            AssertBackground(selectedDay, new RgbaColor(51, 102, 204, 255), StyleOrigin.Theme);
            selectedDay.SetState(focused: false);
            resolver.Update(root);

            calendar.IsEnabled = false;
            resolver.Update(root);
            AssertBackground(selectedDay, new RgbaColor(51, 102, 204, 255), StyleOrigin.Theme);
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
    public void DatePickerSessionCommitsNavigatedCalendarDayThroughInMemoryContext()
    {
        using var fixture = new DatePickerFixture(new DateOnly(2024, 2, 28));
        var changes = new List<CalendarSelectionChangedEventArgs>();
        fixture.Picker.SelectionChanged += (_, args) => changes.Add(args);
        fixture.Open();
        fixture.Picker.DisplayFormat = "dd MMM yyyy";
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("28 Feb 2024"));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 28)));

        DatePickerRouteResult moved = fixture.Session.RouteKey(fixture.Context, DropDownKey.Right, false, false, false, false, false);
        Assert.That(moved.Route, Is.EqualTo(DatePickerRoute.Consumed));
        DatePickerRouteResult commit = fixture.Session.RouteKey(fixture.Context, DropDownKey.Enter, false, false, false, false, false);
        Assert.That(commit.Route, Is.EqualTo(DatePickerRoute.Commit));
        Assert.That(commit.Date, Is.EqualTo(new DateOnly(2024, 2, 29)));

        fixture.Session.Commit(fixture.Context, commit.Date, commit.SessionVersion);

        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 29)));
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("29 Feb 2024"));
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.BeforeCommitCalls, Is.EqualTo(1));
        Assert.That(changes.Select(change => (change.OldDate, change.NewDate)),
            Is.EqualTo([(new DateOnly(2024, 2, 28), (DateOnly?)new DateOnly(2024, 2, 29))]));
    }

    [Test]
    public void DatePickerFormatChangeDuringOpenDraftDoesNotSelectUntilCommitAndInvalidFormatIsAtomic()
    {
        using var fixture = new DatePickerFixture(new DateOnly(2024, 2, 28));
        var changes = new List<CalendarSelectionChangedEventArgs>();
        fixture.Picker.SelectionChanged += (_, args) => changes.Add(args);
        fixture.Open();

        fixture.Session.RouteKey(fixture.Context, DropDownKey.Right, false, false, false, false, false);
        fixture.Picker.DisplayFormat = "dd/MM/yyyy";
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("28/02/2024"));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 28)));
        Assert.That(changes, Is.Empty);
        Assert.That(() => fixture.Picker.DisplayFormat = "not-a-format-zzz", Throws.TypeOf<FormatException>());
        Assert.That(fixture.Picker.DisplayFormat, Is.EqualTo("dd/MM/yyyy"));
        Assert.That(fixture.Picker.Part.Caption, Is.EqualTo("28/02/2024"));

        DatePickerRouteResult commit = fixture.Session.RouteKey(fixture.Context, DropDownKey.Enter, false, false, false, false, false);
        fixture.Session.Commit(fixture.Context, commit.Date, commit.SessionVersion);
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
        fixture.Session.RouteKey(fixture.Context, DropDownKey.Right, false, false, false, false, false);

        DatePickerRouteResult escape = fixture.Session.RouteKey(fixture.Context, DropDownKey.Escape, false, false, false, false, false);
        Assert.That(escape.Route, Is.EqualTo(DatePickerRoute.Cancel));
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

        DatePickerRouteResult press = fixture.Session.RoutePointer(fixture.Context, DropDownPointerEvent.Press,
            left, outsideX, outsideY);
        Assert.That(press.Route, Is.EqualTo(DatePickerRoute.Cancel));
        fixture.Session.Dismiss(fixture.Context, restoreFocus: true);
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.Session.HasConsumedReleases, Is.True);
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(selected));
        Assert.That(fixture.MainKeyboardFocused, Is.True);

        DatePickerRouteResult unrelatedRelease = fixture.Session.RoutePointer(fixture.Context,
            DropDownPointerEvent.Release, right, outsideX, outsideY);
        Assert.That(unrelatedRelease.Route, Is.EqualTo(DatePickerRoute.ContinueContent));
        Assert.That(fixture.Session.HasConsumedReleases, Is.True);

        DatePickerRouteResult matchingRelease = fixture.Session.RoutePointer(fixture.Context,
            DropDownPointerEvent.Release, left, outsideX, outsideY);
        Assert.That(matchingRelease.Route, Is.EqualTo(DatePickerRoute.Consumed));
        Assert.That(fixture.Session.HasConsumedReleases, Is.False);

        DatePickerRouteResult secondRelease = fixture.Session.RoutePointer(fixture.Context,
            DropDownPointerEvent.Release, left, outsideX, outsideY);
        Assert.That(secondRelease.Route, Is.EqualTo(DatePickerRoute.ContinueContent));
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
        DatePickerRouteResult escape = fixture.Session.RouteKey(fixture.Context, DropDownKey.Escape,
            false, false, false, false, false);
        Assert.That(escape.Route, Is.EqualTo(DatePickerRoute.Cancel));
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
            _ = fixture.Session.RouteKey(fixture.Context, DropDownKey.Right, false, false, false, false, false);
        Assert.That(secondCalendar.CandidateDate, Is.EqualTo(target));
        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(initial));
        Assert.That(changes, Is.Empty);

        DatePickerRouteResult commit = fixture.Session.RouteKey(fixture.Context, DropDownKey.Enter,
            false, false, false, false, false);
        Assert.That(commit.Route, Is.EqualTo(DatePickerRoute.Commit));
        Assert.That(commit.Date, Is.EqualTo(target));
        fixture.Session.Commit(fixture.Context, commit.Date, commit.SessionVersion);

        Assert.That(fixture.Picker.SelectedDate, Is.EqualTo(target));
        Assert.That(changes.Select(change => (change.OldDate, change.NewDate)),
            Is.EqualTo(new[] { ((DateOnly?)initial, (DateOnly?)target) }));
        Assert.That(fixture.MainKeyboardFocused, Is.True);
    }

    private sealed class DatePickerFixture : IDisposable
    {
        private static readonly LogicalBounds Content = new(0, 0, 500, 400);
        private static readonly TextContentMeasurer MeasureText = (text, _, size, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        private readonly ControlCoordinator _coordinator;
        internal DatePicker Picker { get; }
        internal DatePickerSession Session { get; private set; }
        internal DropDownOperationContext Context { get; }
        internal int BeforeCommitCalls { get; private set; }
        internal bool MainKeyboardFocused => _coordinator.CaptureMenuInputState().KeyboardFocused;

        internal DatePickerFixture(DateOnly initial)
        {
            Picker = new DatePicker(initial);
            Picker.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
            Picker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
            var root = new UiRoot();
            root.Add(Picker);
            _coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
            _coordinator.Update(Content);
            Assert.That(_coordinator.SetKeyboardTarget(Picker.Part), Is.True);
            _coordinator.SetKeyboardFocus(true);
            Assert.That(_coordinator.TryGetDropDownOwnerPlacement(Picker, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
            var request = new DropDownOpenRequest(Picker, _coordinator, DropDownInvocation.Keyboard,
                bounds, clip, _coordinator.KeyboardFocusRevision);
            Session = new DatePickerSession(request, null, MeasureText, static () => { });
            Context = new DropDownOperationContext(_coordinator, Content, true, 1,
                static () => new(true, true, true, false, false, true, 1),
                () => _coordinator.Update(Content), static () => { }, static () => { }, () => BeforeCommitCalls++);
        }

        internal void Open()
        {
            Assert.That(Session.TryOpen(Context), Is.EqualTo(DropDownOpenResult.Opened));
            ObserveOverlay();
        }

        internal void ObserveOverlay() => Assert.That(Session.Observe(Context), Is.True);

        internal void Reopen()
        {
            Assert.That(_coordinator.TryGetDropDownOwnerPlacement(Picker, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
            var request = new DropDownOpenRequest(Picker, _coordinator, DropDownInvocation.Keyboard,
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
        Assert.That(day.TryGetEffective(StyleProperties.BackgroundColor, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(new RgbaColor?(expected)));
        Assert.That(effective.Source.Origin, Is.EqualTo(origin));
    }
}
