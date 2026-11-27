using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public sealed class Rectangle : Control
{
    private RgbColor _colour;

    public RgbColor Colour
    {
        get { VerifyOwnerThread(); return _colour; }
        set
        {
            VerifyOwnerThread();
            if (_colour == value) return;
            _colour = value;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        return new RectangleDrawing(_colour);
    }
}
