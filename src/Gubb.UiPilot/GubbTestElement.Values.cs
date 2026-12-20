namespace Gubb.UiPilot;

public sealed partial class GubbTestElement
{
    /// <summary>Reads the current range and value of an ordinary Slider with this runtime ID.</summary>
    public async Task<GubbTestSliderState> ReadSliderStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureValueRead();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, _anchoredPopupRootIdentity, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "Slider" || state.Value is not
            { Value: { } value, Minimum: { } minimum, Maximum: { } maximum })
            throw new InvalidOperationException($"Element '{_id}' is not a present Slider with typed value state.");
        return new GubbTestSliderState(minimum, maximum, value, state.Enabled!.Value, state.Focused!.Value,
            state.PointerCandidateEligible!.Value);
    }

    /// <summary>Reads the committed score and bounds of an ordinary Rating.</summary>
    public async Task<GubbTestRatingState> ReadRatingStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureValueRead();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, _anchoredPopupRootIdentity, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "Rating" || state.Value is not
            { Value: { } value, Minimum: 0, Maximum: { } maximum })
            throw new InvalidOperationException($"Element '{_id}' is not a present Rating with typed value state.");
        return new GubbTestRatingState(value, maximum, state.Enabled!.Value, state.Focused!.Value);
    }

    /// <summary>Reads both ends and the bounds of an ordinary RangeSlider.</summary>
    public async Task<GubbTestRangeSliderState> ReadRangeSliderStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureValueRead();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, _anchoredPopupRootIdentity, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "RangeSlider" || state.Value is not
            { Minimum: { } minimum, Maximum: { } maximum, LowerValue: { } lower, UpperValue: { } upper })
            throw new InvalidOperationException($"Element '{_id}' is not a present RangeSlider with typed range state.");
        return new GubbTestRangeSliderState(minimum, maximum, lower, upper, state.Enabled!.Value,
            state.Focused!.Value, state.PointerCandidateEligible!.Value);
    }

    /// <summary>Reads one supported toggle or selection state without returning text.</summary>
    public async Task<bool> ReadCheckedStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureValueRead();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, _anchoredPopupRootIdentity, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind is not
            ("ToggleButton" or "CheckBox" or "RadioButton") || state.Value?.IsChecked is not { } checkedValue)
            throw new InvalidOperationException($"Element '{_id}' is not a present ToggleButton, CheckBox or RadioButton with typed checked state.");
        return checkedValue;
    }

    /// <summary>Reads the current value and bounds of an ordinary NumericUpDown.</summary>
    public async Task<GubbTestNumericUpDownState> ReadNumericUpDownStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureValueRead();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, _anchoredPopupRootIdentity, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "NumericUpDown" || state.Value is not
            { DecimalValue: { } value, DecimalMinimum: { } minimum, DecimalMaximum: { } maximum, Increment: { } increment })
            throw new InvalidOperationException($"Element '{_id}' is not a present NumericUpDown with typed value state.");
        return new GubbTestNumericUpDownState(value, minimum, maximum, increment, state.Enabled!.Value, state.Focused!.Value)
        { EditorFocused = state.Value.EditorFocused!.Value };
    }

    /// <summary>Reads the selected item and bounded item-list facts of an ordinary DomainUpDown.</summary>
    public async Task<GubbTestDomainUpDownState> ReadDomainUpDownStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureValueRead();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, _anchoredPopupRootIdentity, cancellationToken).ConfigureAwait(false);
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
        EnsureValueRead();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, _anchoredPopupRootIdentity, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Drags one RangeSlider end after the host admits its exact thumb and track points.</summary>
    internal Task DragRangeSliderThumbToAsync(bool lowerThumb, int value, CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryValueControl();
        return _session.DragRangeSliderThumbToAsync(_id, lowerThumb, value, cancellationToken);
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
        if (_dialogToken is not null || _dialogPart is not null || _dialogLabel is not null || _anchoredPopupRootIdentity is not null)
            throw new NotSupportedException("Typed value observation and Slider input support ordinary runtime-ID controls only.");
    }

    private void EnsureValueRead()
    {
        if (_dialogToken is not null || _dialogPart is not null || _dialogLabel is not null)
            throw new NotSupportedException("Typed value observation does not support scoped dialog parts.");
    }
}

internal sealed record GubbTestListViewResizeResult(double FirstColumnWidth, double NeighbourColumnWidth, double Scale);

/// <summary>Current Slider range, value and input-target facts.</summary>
/// <param name="Minimum">Current minimum.</param>
/// <param name="Maximum">Current maximum.</param>
/// <param name="Value">Current value.</param>
/// <param name="Enabled">Whether the Slider is enabled.</param>
/// <param name="Focused">Whether the Slider owns keyboard focus.</param>
/// <param name="PointerCandidateEligible">Whether host hit testing and current input admission allow a pointer action.</param>
public sealed record GubbTestSliderState(int Minimum, int Maximum, int Value, bool Enabled, bool Focused,
    bool PointerCandidateEligible);

/// <summary>Current Rating score and input state.</summary>
/// <param name="Value">The committed score.</param>
/// <param name="Maximum">The highest selectable score.</param>
/// <param name="Enabled">Whether the Rating accepts input.</param>
/// <param name="Focused">Whether the Rating owns keyboard focus.</param>
public sealed record GubbTestRatingState(int Value, int Maximum, bool Enabled, bool Focused);

/// <summary>Current RangeSlider bounds and selected ends.</summary>
public sealed record GubbTestRangeSliderState(int Minimum, int Maximum, int LowerValue, int UpperValue,
    bool Enabled, bool Focused, bool PointerCandidateEligible);

/// <summary>Current NumericUpDown value, bounds and input facts.</summary>
/// <param name="Value">Current decimal value.</param>
/// <param name="Minimum">Lower bound.</param>
/// <param name="Maximum">Upper bound.</param>
/// <param name="Increment">Step size.</param>
/// <param name="Enabled">Whether the control is enabled.</param>
/// <param name="Focused">Whether the control owns keyboard focus.</param>
public sealed record GubbTestNumericUpDownState(decimal Value, decimal Minimum, decimal Maximum,
    decimal Increment, bool Enabled, bool Focused)
{
    /// <summary>Whether the generated NumericUpDown editor currently owns keyboard focus.</summary>
    public bool EditorFocused { get; init; }
}

/// <summary>Direction of one NumericUpDown arrow-key step.</summary>
public enum GubbTestNumericDirection
{
    /// <summary>Increase the value using Up.</summary>
    Increase,
    /// <summary>Decrease the value using Down.</summary>
    Decrease
}

/// <summary>Current DomainUpDown selection and bounded item-list facts.</summary>
/// <param name="SelectedIndex">Zero-based selected item index.</param>
/// <param name="ItemCount">Current item count.</param>
/// <param name="SelectedItem">Selected item text, when included in the response.</param>
/// <param name="SelectedItemLength">Selected text length in UTF-16 code units when known.</param>
/// <param name="SelectedItemOmitted">Whether selected text was omitted from the bounded response.</param>
/// <param name="ContentRevision">Content revision used by the observation.</param>
/// <param name="EditorFocused">Whether the generated editor owns focus.</param>
/// <param name="Enabled">Whether the control is enabled.</param>
public sealed record GubbTestDomainUpDownState(int SelectedIndex, int ItemCount, string? SelectedItem,
    int? SelectedItemLength, bool SelectedItemOmitted, long ContentRevision, bool EditorFocused, bool Enabled);

/// <summary>Direction of one DomainUpDown arrow-key step.</summary>
public enum GubbTestDomainDirection
{
    /// <summary>Select the preceding item with Up.</summary>
    Previous,
    /// <summary>Select the following item with Down.</summary>
    Next
}
