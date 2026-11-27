using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Displays a raster image within its explicitly assigned bounds.</summary>
public sealed class Image : Control
{
    private RasterImage? _source;

    public RasterImage? Source
    {
        get { VerifyOwnerThread(); return _source; }
        set
        {
            VerifyOwnerThread();
            if (ReferenceEquals(_source, value)) return;
            _source = value;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        return new ImageDrawing(_source);
    }
}
