using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public abstract class Control : UiElement
{
    private bool _forceDrawWhenOffscreen;
    private bool _isTabStop = true;

    internal Control() { }

    /// <summary>Controls inclusion in sequential Tab navigation; it does not make a control focusable.</summary>
    public bool IsTabStop
    {
        get
        {
            VerifyOwnerThread();
            return _isTabStop;
        }
        set
        {
            VerifyOwnerThread();
            if (_isTabStop == value) return;
            _isTabStop = value;
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Attempts drawing during a scheduled paint even when offscreen. Clipping and drawable availability still apply.</summary>
    public bool ForceDrawWhenOffscreen
    {
        get
        {
            VerifyOwnerThread();
            return _forceDrawWhenOffscreen;
        }
        set
        {
            VerifyOwnerThread();
            if (_forceDrawWhenOffscreen == value) return;
            _forceDrawWhenOffscreen = value;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    internal void Attach(Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        AttachTree(Environment.CurrentManagedThreadId, changed);
    }

    internal void Detach()
    {
        VerifyOwnerThread();
        DetachTree();
    }

    internal bool IsAttached => OwnerThreadId.HasValue;

    internal bool CaptureForceDrawWhenOffscreen
    {
        get { VerifyOwnerThread(); return _forceDrawWhenOffscreen; }
    }

    internal abstract ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default);

    internal virtual ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        throw new NotSupportedException($"Control '{GetType().Name}' does not provide intrinsic content measurements.");
    }

    internal virtual PreparedTextLayout? PrepareLayoutContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        return null;
    }

    internal virtual bool HasCollapsibleEmptyContent
    {
        get { VerifyOwnerThread(); return false; }
    }

    internal virtual void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Count != 0)
            throw new NotSupportedException($"Control '{GetType().Name}' cannot contain child content.");
    }

    internal void EnsureSupportedWhiteSpace()
    {
        VerifyOwnerThread();
        if (TryGetEffective(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> value) && value.Value != WhiteSpaceMode.Normal)
            throw new FlexRowLayoutException($"Control '{GetType().Name}' does not support white-space: {value.Value switch
            {
                WhiteSpaceMode.NoWrap => "nowrap",
                WhiteSpaceMode.Pre => "pre",
                WhiteSpaceMode.PreWrap => "pre-wrap",
                _ => throw new ArgumentOutOfRangeException(nameof(value))
            }}.", this, "white-space");
    }
}
