namespace Gubb.Testing;

public sealed partial class GubbTestElement
{
    /// <summary>Reads the current range and value of an ordinary Slider with this runtime ID.</summary>
    public async Task<GubbTestSliderState> ReadSliderStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "Slider" || state.Value is not
            { Value: { } value, Minimum: { } minimum, Maximum: { } maximum })
            throw new InvalidOperationException($"Element '{_id}' is not a present Slider with typed value state.");
        return new GubbTestSliderState(minimum, maximum, value, state.Enabled!.Value, state.Focused!.Value,
            state.PointerCandidateEligible!.Value);
    }

    /// <summary>Reads one supported toggle or selection state without returning text.</summary>
    public async Task<bool> ReadCheckedStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind is not
            ("ToggleButton" or "CheckBox" or "RadioButton") || state.Value?.IsChecked is not { } checkedValue)
            throw new InvalidOperationException($"Element '{_id}' is not a present ToggleButton, CheckBox or RadioButton with typed checked state.");
        return checkedValue;
    }

    /// <summary>Reads the current value and bounds of an ordinary NumericUpDown.</summary>
    public async Task<GubbTestNumericUpDownState> ReadNumericUpDownStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "NumericUpDown" || state.Value is not
            { DecimalValue: { } value, DecimalMinimum: { } minimum, DecimalMaximum: { } maximum, Increment: { } increment })
            throw new InvalidOperationException($"Element '{_id}' is not a present NumericUpDown with typed value state.");
        return new GubbTestNumericUpDownState(value, minimum, maximum, increment, state.Enabled!.Value, state.Focused!.Value)
        { EditorFocused = state.Value.EditorFocused!.Value };
    }

    /// <summary>Reads the selected item and bounded item-list facts of an ordinary DomainUpDown.</summary>
    public async Task<GubbTestDomainUpDownState> ReadDomainUpDownStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "DomainUpDown" || state.Value is not
            { SelectedIndex: { } selectedIndex, ItemCount: { } itemCount, SelectedItemLength: var selectedItemLength,
              SelectedItemOmitted: { } selectedItemOmitted, EditorFocused: { } editorFocused, ContentRevision: { } revision })
            throw new InvalidOperationException($"Element '{_id}' is not a present DomainUpDown with typed value state.");
        return new GubbTestDomainUpDownState(selectedIndex, itemCount, state.Value.SelectedItem,
            selectedItemLength, selectedItemOmitted, revision, editorFocused, state.Enabled!.Value);
    }

    /// <summary>Reads the current determinate value of an ordinary ProgressBar.</summary>
    public async Task<int> ReadProgressBarValueAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "ProgressBar" || state.Value?.Value is not { } value)
            throw new InvalidOperationException($"Element '{_id}' is not a present ProgressBar with typed value state.");
        return value;
    }

    /// <summary>Sends a left or right arrow only while this exact Slider remains the focused, enabled target.</summary>
    public Task PressSliderArrowAsync(GubbTestKey key, CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        if (key is not (GubbTestKey.Left or GubbTestKey.Right))
            throw new ArgumentOutOfRangeException(nameof(key), "Slider arrow input accepts Left or Right only.");
        return _session.PressSliderArrowAsync(_id, key, cancellationToken);
    }

    /// <summary>Drags the current thumb to an in-range value after the host admits both exact track points.</summary>
    public Task DragSliderToAsync(int value, CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        return _session.DragSliderToAsync(_id, value, cancellationToken);
    }

    internal Task<GubbTestListViewResizeResult> ResizeListViewFirstColumnToAsync(double width, CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        return _session.ResizeListViewFirstColumnToAsync(_id, width, cancellationToken);
    }

    /// <summary>Sends Up or Down only while this exact NumericUpDown's editor remains the focused, enabled target.</summary>
    public Task StepNumericUpDownAsync(GubbTestNumericDirection direction, CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        GubbTestKey key = direction switch
        {
            GubbTestNumericDirection.Increase => GubbTestKey.Up,
            GubbTestNumericDirection.Decrease => GubbTestKey.Down,
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        return _session.PressNumericUpDownStepAsync(_id, key, cancellationToken);
    }

    /// <summary>Sends Up or Down only while this exact DomainUpDown editor remains focused and enabled.</summary>
    public Task StepDomainUpDownAsync(GubbTestDomainDirection direction, CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        GubbTestKey key = direction switch
        {
            GubbTestDomainDirection.Previous => GubbTestKey.Up,
            GubbTestDomainDirection.Next => GubbTestKey.Down,
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        return _session.PressDomainUpDownStepAsync(_id, key, cancellationToken);
    }

    private void EnsureOrdinaryValueControl()
    {
        if (_dialogToken is not null || _dialogPart is not null || _dialogLabel is not null)
            throw new NotSupportedException("Typed value observation and Slider input support ordinary runtime-ID controls only.");
    }
}

internal sealed record GubbTestListViewResizeResult(double FirstColumnWidth, double NeighbourColumnWidth, double Scale);

/// <summary>Exact Slider value and the input facts useful to a bounded tester.</summary>
public sealed record GubbTestSliderState(int Minimum, int Maximum, int Value, bool Enabled, bool Focused,
    bool PointerCandidateEligible);

/// <summary>Exact NumericUpDown value, bounds and increment.</summary>
public sealed record GubbTestNumericUpDownState(decimal Value, decimal Minimum, decimal Maximum,
    decimal Increment, bool Enabled, bool Focused)
{
    /// <summary>Whether the generated NumericUpDown editor currently owns keyboard focus.</summary>
    public bool EditorFocused { get; init; }
}

/// <summary>Direction for one bounded NumericUpDown step.</summary>
public enum GubbTestNumericDirection { Increase, Decrease }

/// <summary>Exact DomainUpDown selection and bounded item-list facts.</summary>
public sealed record GubbTestDomainUpDownState(int SelectedIndex, int ItemCount, string? SelectedItem,
    int? SelectedItemLength, bool SelectedItemOmitted, long ContentRevision, bool EditorFocused, bool Enabled);

/// <summary>Direction for one bounded DomainUpDown step.</summary>
public enum GubbTestDomainDirection { Previous, Next }
