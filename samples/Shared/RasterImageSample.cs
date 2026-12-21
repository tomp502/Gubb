using Gubb.Assets;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Playground.Shared;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class RasterImageSample
{
    private readonly RasterImage _first;
    private readonly RasterImage _second;
    private readonly Image _image;
    private readonly Rectangle _background = new() { Colour = new RgbColor(35, 75, 125) };
    private readonly Label _imageState = new()
    {
        Id = "raster-source-state",
        Text = "Image A: 128 × 80; opaque, transparent and half-transparent markers",
        FontSize = 18
    };
    private readonly Label _fitState = new() { Id = "raster-fit-state", Text = "Fit: contain" };
    private readonly Button _fitButton = new("Fit: contain → cover → fill") { Id = "raster-fit-cycle" };
    private int _sourceIndex;
    private int _fitIndex;

    internal Button Button { get; }
    internal UiRoot Root { get; } = new();
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal RasterImageSample()
    {
        _first = Load("Gubb.Playground.RasterA.png");
        _second = Load("Gubb.Playground.RasterB.png");
        _image = new Image { Id = "raster-image", Source = _first };
        Button = new Button("Cycle A → B → none → A") { Id = "raster-source-cycle" };
        Button.Click += (_, _) =>
        {
            _sourceIndex = (_sourceIndex + 1) % 3;
            _image.Source = _sourceIndex switch { 1 => _second, 2 => null, _ => _first };
            _imageState.Text = _sourceIndex switch
            {
                1 => "Image B: 80 × 128; tall asymmetric colour and alpha markers",
                2 => "No image source",
                _ => "Image A: 128 × 80; opaque, transparent and half-transparent markers"
            };
        };
        _fitButton.Click += (_, _) =>
        {
            _fitIndex = (_fitIndex + 1) % 3;
            _image.Fit = _fitIndex switch
            {
                1 => ImageFit.Cover,
                2 => ImageFit.Fill,
                _ => ImageFit.Contain
            };
            _fitState.Text = $"Fit: {_image.Fit.ToString().ToLowerInvariant()}";
        };

        Layout = viewport => Array.AsReadOnly<ControlPlacement>(
        [
            new(_background, new LogicalBounds(24, 24, Math.Max(0, Math.Min(440, viewport.Width - 48)), 240)),
            new(_image, new LogicalBounds(34, 34, Math.Max(0, Math.Min(420, viewport.Width - 68)), 220)),
            new(_imageState, new LogicalBounds(24, 280, Math.Max(0, Math.Min(760, viewport.Width - 24)), 36)),
            new(Button, new LogicalBounds(24, 332, 280, 48)),
            new(_fitState, new LogicalBounds(24, 394, 180, 36)),
            new(_fitButton, new LogicalBounds(220, 388, Math.Max(0, Math.Min(280, viewport.Width - 220)), 48))
        ]);

        InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 500));
        foreach (ControlPlacement placement in InitialPlacements)
            Root.AddChild(placement.Control);
    }

    internal Func<LogicalBounds, IReadOnlyList<ControlPlacement>> Layout { get; }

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
