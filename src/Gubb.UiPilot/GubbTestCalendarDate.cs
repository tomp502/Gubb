using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

/// <summary>Typed read access to one exact-ID Calendar or DatePicker in an ordinary window.</summary>
public sealed class GubbTestCalendarDate
{
    private readonly GubbTestSession _session;
    private readonly string _id;
    private readonly object _scopeToken = new();

    internal GubbTestCalendarDate(GubbTestSession session, string id) => (_session, _id) = (session, id);

    /// <summary>Reads the current selection, range, month mapping and optional live DatePicker popup.</summary>
    public Task<GubbTestCalendarDateState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        _session.ReadCalendarDateStateAsync(_id, cancellationToken);

    /// <summary>Captures a date in the currently displayed month for later read-only freshness checks.</summary>
    public GubbTestCalendarDateLocator Day(GubbTestCalendarDateState state, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Kind is not ("Calendar" or "DatePicker") || !state.Enabled || !state.Visible ||
            state.DisplayMonth is not { } month || state.MappingRevision is not { } mapping ||
            state.Kind == "DatePicker" && state.PopupGeneration is not > 0 ||
            date.Year != month.Year || date.Month != month.Month || date < state.MinimumDate || date > state.MaximumDate)
            throw new InvalidOperationException("The date is not currently available in this enabled, visible Calendar or live DatePicker popup.");
        return new GubbTestCalendarDateLocator(_scopeToken, _id, state.WindowId, state.OwnerIdentity,
            state.OwnerAttachment, state.PopupGeneration, mapping, month, date);
    }

    /// <summary>Rechecks that this exact owner, popup, month mapping and date are still current.</summary>
    public async Task<bool> IsCurrentAsync(GubbTestCalendarDateLocator locator,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(locator);
        if (!locator.BelongsTo(_scopeToken, _id)) return false;
        return await _session.IsCalendarDateLocatorCurrentAsync(_id, locator.Target, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Clicks the exact day while its owner, popup, month mapping and committed hit remain current.</summary>
    public Task ClickAsync(GubbTestCalendarDateLocator locator, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(locator);
        if (!locator.BelongsTo(_scopeToken, _id))
            return _session.RefuseCalendarDateScopeAsync(_id, cancellationToken);
        return _session.ClickCalendarDateAsync(locator, cancellationToken);
    }

    /// <summary>Sends Down or Escape to the exact current DatePicker popup.</summary>
    public Task PressPopupKeyAsync(GubbTestCalendarDateLocator locator, GubbTestKey key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(locator);
        if (!locator.BelongsTo(_scopeToken, _id)) return _session.RefuseCalendarDateScopeAsync(_id, cancellationToken);
        return _session.PressCalendarDatePopupKeyAsync(locator, key, cancellationToken);
    }
}

/// <summary>Bounded, typed DateOnly facts from one exact-ID Calendar or DatePicker.</summary>
public sealed record GubbTestCalendarDateState(string Kind, long OwnerIdentity, long OwnerAttachment,
    long WindowRevision, string WindowId, long ValueRevision, DateOnly? SelectedDate,
    DateOnly MinimumDate, DateOnly MaximumDate, bool Enabled, bool Visible, long? PopupGeneration,
    long? MappingRevision, DateOnly? DisplayMonth, DateOnly? CalendarSelectedDate, DateOnly? CandidateDate);

/// <summary>Exact owner and month revision for one Calendar date read-only locator.</summary>
public sealed class GubbTestCalendarDateLocator
{
    private readonly object _scopeToken;
    internal TestingCalendarDateTarget Target { get; }
    /// <summary>The window identity in which the Calendar or DatePicker was observed.</summary>
    public string WindowId { get; }
    /// <summary>The identity of the owner control when the locator was captured.</summary>
    public long OwnerIdentity => Target.OwnerIdentity;
    /// <summary>The attachment revision of the owner when the locator was captured.</summary>
    public long OwnerAttachment => Target.OwnerAttachment;
    /// <summary>The DatePicker popup generation, or <see langword="null"/> for a Calendar.</summary>
    public long? PopupGeneration => Target.PopupGeneration;
    /// <summary>The owner's month-to-date mapping revision when the locator was captured.</summary>
    public long MappingRevision => Target.MappingRevision;
    /// <summary>The month displayed when this date locator was created.</summary>
    public DateOnly DisplayMonth { get; }
    /// <summary>The selected calendar date represented by this locator.</summary>
    public DateOnly Date { get; }

    internal GubbTestCalendarDateLocator(object scopeToken, string id, string windowId, long ownerIdentity,
        long ownerAttachment, long? popupGeneration, long mappingRevision, DateOnly displayMonth, DateOnly date)
    {
        _scopeToken = scopeToken;
        CalendarId = id;
        WindowId = windowId;
        Target = new TestingCalendarDateTarget(ownerIdentity, ownerAttachment, popupGeneration,
            mappingRevision, windowId, displayMonth.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        DisplayMonth = displayMonth;
        Date = date;
    }

    internal string CalendarId { get; }
    internal bool BelongsTo(object scopeToken, string id) => ReferenceEquals(_scopeToken, scopeToken) &&
        string.Equals(CalendarId, id, StringComparison.Ordinal);
}
