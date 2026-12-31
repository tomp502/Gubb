using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Displays a raster image using its natural dimensions when layout does not assign other bounds.</summary>
public class Image : Control
{
    internal override UiElement? ResolvePressTarget() => IsClickable ? this : null;

    internal override bool IsPrimaryActionHitTarget
    {
        get
        {
            if (IsClickable) return true;
            for (UiNode? node = Parent; node is UiElement ancestor; node = ancestor.Parent)
            {
                UiElement? action = ancestor.ResolvePressTarget();
                if (action is not null) return !ReferenceEquals(action, ancestor);
                if (ancestor is Control) return true;
            }
            return true;
        }
    }

    internal override string TestingControlKind => "Image";
    private RasterImage? _source;

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Add(FrameworkStyleDefaults.ImageDefaultFit);
        return false;
    }

    /// <summary>Gets or sets the raster image drawn inside the control's assigned bounds.</summary>
    /// <remarks>Set this to <see langword="null"/> to clear the image. Changing the source updates intrinsic layout when its dimensions change and otherwise requests a repaint.</remarks>
    public RasterImage? Source
    {
        get { VerifyOwnerThread(); return _source; }
        set
        {
            VerifyOwnerThread();
            if (ReferenceEquals(_source, value)) return;
            bool dimensionsChanged = (_source?.Width ?? 0) != (value?.Width ?? 0) ||
                (_source?.Height ?? 0) != (value?.Height ?? 0);
            _source = value;
            NotifyChanged(dimensionsChanged ? UiChangeKind.Layout : UiChangeKind.Paint);
        }
    }

    /// <summary>Gets or sets how the source image is fitted inside the image content box.</summary>
    /// <remarks>The ordinary control default is <see cref="ImageFit.Contain"/>. CSS <c>object-fit: initial</c> uses <see cref="ImageFit.Fill"/>.</remarks>
    public ImageFit Fit
    {
        get
        {
            VerifyOwnerThread();
            if (LocalStyle.TryGet(StyleProperties.ObjectFit, out ImageFit localFit)) return localFit;
            return TryGetEffectiveStyle(StyleProperties.ObjectFit, out EffectiveStyle<ImageFit> effectiveFit)
                ? effectiveFit.Value
                : ImageFit.Contain;
        }
        set
        {
            VerifyOwnerThread();
            LocalStyle.Set(StyleProperties.ObjectFit, value);
        }
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        RasterImage? source = _source;
        if (source is null) return new ContentMeasurement(0, 0, 0);

        double width = source.Width;
        double height = source.Height;
        double measuredHeight = double.IsFinite(availableWidth) && availableWidth >= 0 && availableWidth < width
            ? height * (availableWidth / width)
            : height;
        return new ContentMeasurement(0, width, measuredHeight);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        return new ImageDrawing(_source?.Capture(default), Fit);
    }
}
