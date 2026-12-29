using Gubb.Assets;
using Gubb.Rendering.Text;
using System.Threading;
using System.Threading.Tasks;
using Gubb.UiPilot.Protocol;

namespace Gubb.Rendering.Gpu;

internal interface IGpuSurface : IDisposable
{
    bool RequiresWindowRetention => false;
    void Resize(int width, int height);
    void BeginDraw();
    void EndDrawAndPresent();
    // Abort releases replay-owned resources and leaves the failed drawing pass terminal.
    void AbortDraw(Exception replayFailure) { }
    void Draw(in GpuDrawParameters draw, GlyphBitmap? glyph, DecodedRasterImage? image);
    IGpuLayer CreateLayer(int width, int height);
    void SetTarget(IGpuLayer? target, bool clear);
    // Copies a destination-sized rectangle from the current target at source-local (x, y) to destination (0, 0).
    void CopyTarget(IGpuLayer destination, int x, int y);
    void DrawLayer(in GpuLayerPass pass, IGpuLayer source, IGpuLayer? original = null,
        IGpuLayer? backdrop = null, ReadOnlyMemory<byte>? coverageMask = null);
    Task<TestingSurfacePixels> CaptureSurfacePixelsAsync(CancellationToken token) =>
        throw new NotSupportedException("The current renderer does not expose native surface pixels.");
}

internal interface IGpuLayer
{
}
