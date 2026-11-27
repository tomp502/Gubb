using Gubb.Assets;
using Gubb.Controls;
using Gubb.Playground.Shared;
using Gubb.Styling;

namespace Gubb.Playground;

internal sealed class RasterImageSample
{
    private readonly RasterImage _first;
    private readonly RasterImage _second;
    private readonly Image _image;
    private int _sourceIndex;

    internal Button Button { get; }
    internal IReadOnlyList<ControlPlacement> Placements { get; }

    internal RasterImageSample()
    {
        _first = Load("Gubb.Playground.RasterA.png");
        _second = Load("Gubb.Playground.RasterB.png");
        _image = new Image { Source = _first };
        var label = new Label { Text = "Image A: 128 × 80; opaque, transparent and half-transparent markers", FontSize = 18 };
        Button = new Button("Cycle A → B → none → A");
        Button.Click += (_, _) =>
        {
            _sourceIndex = (_sourceIndex + 1) % 3;
            _image.Source = _sourceIndex switch { 1 => _second, 2 => null, _ => _first };
            label.Text = _sourceIndex switch
            {
                1 => "Image B: 80 × 128; tall asymmetric colour and alpha markers",
                2 => "No image source",
                _ => "Image A: 128 × 80; opaque, transparent and half-transparent markers"
            };
        };

        Placements = Array.AsReadOnly<ControlPlacement>(
        [
            new(new Rectangle { Colour = new RgbColor(35, 75, 125) }, new LogicalBounds(24, 24, 440, 240)),
            new(_image, new LogicalBounds(34, 34, 420, 220)),
            new(label, new LogicalBounds(24, 280, 760, 36)),
            new(Button, new LogicalBounds(24, 332, 280, 48))
        ]);
    }

    private static RasterImage Load(string name)
    {
        using MemoryStream stream = VerifiedSampleResource.ReadRaster(typeof(RasterImageSample).Assembly, name);
        try
        {
            return RasterImage.LoadPng(stream);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        {
            throw new InvalidDataException($"Resource '{name}' matched its expectation but PNG decode failed.", error);
        }
    }
}
