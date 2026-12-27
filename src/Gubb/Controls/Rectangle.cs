using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Draws a solid colour within the control's assigned bounds.</summary>
public class Rectangle : Control
{
    internal override string TestingControlKind => "Rectangle";
    private RgbColor _colour;

    /// <summary>Gets or sets the colour used to fill the rectangle.</summary>
    /// <remarks>Changing the colour requests a repaint; it does not change the control's layout bounds.</remarks>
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
        return new RectangleDrawing(new RgbaColor(_colour.R, _colour.G, _colour.B, byte.MaxValue));
    }
}
