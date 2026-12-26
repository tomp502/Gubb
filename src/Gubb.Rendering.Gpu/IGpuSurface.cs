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
    Task<TestingSurfacePixels> CaptureSurfacePixelsAsync(CancellationToken token) =>
        throw new NotSupportedException("The current renderer does not expose native surface pixels.");
}
