using Gubb.Assets;
using Gubb.Controls;
using Gubb.Playground.Shared;

namespace Gubb.Playground;

internal sealed class OwnedToolWindowSample
{
    private readonly Button open = new("Open palette");
    private readonly Label status = new() { Text = "Open the owned palette. The owner stays usable." };
    private readonly RasterImage icon;

    internal OwnedToolWindowSample()
    {
        icon = LoadIcon();
        open.Click += (_, _) => OpenRequested?.Invoke();
    }

    internal RasterImage Icon => icon;
    internal event Action? OpenRequested;
    internal IReadOnlyList<ControlPlacement> Placements =>
    [
        new(open, new(24, 24, 180, 44)),
        new(status, new(24, 88, 600, 36))
    ];
    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport) =>
    [
        new(open, new(24, 24, 180, 44)),
        new(status, new(24, 88, Math.Max(0, viewport.Width - 48), 36))
    ];
    internal IReadOnlyList<ControlPlacement> CreatePalette() =>
    [
        new(new Button("Focus palette"), new(16, 16, 160, 40)),
        new(new Label { Text = "A small, modeless owned tool window." }, new(16, 72, 240, 36))
    ];

    private static RasterImage LoadIcon()
    {
        using MemoryStream stream = VerifiedSampleResource.ReadRaster(typeof(OwnedToolWindowSample).Assembly, "Gubb.Playground.RasterA.png");
        try
        {
            return RasterImage.LoadPng(stream);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        {
            throw new InvalidDataException("Resource 'Gubb.Playground.RasterA.png' matched its expectation but PNG decode failed.", error);
        }
    }
}
