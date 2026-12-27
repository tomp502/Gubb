using System.Numerics;
using System.Runtime.InteropServices;

namespace Gubb.Rendering.Gpu;

[StructLayout(LayoutKind.Sequential)]
internal readonly struct GpuLayerPass
{
    internal readonly Vector4 Bounds;
    internal readonly Vector4 Clip;
    internal readonly Vector4 RoundedClip;
    internal readonly Vector4 ClipTop;
    internal readonly Vector4 ClipBottom;
    internal readonly Vector4 Viewport;
    internal readonly Vector4 Effect;
    internal readonly Vector4 MirrorBounds;

    internal GpuLayerPass(Vector4 bounds, Vector4 clip, Vector4 roundedClip, Vector4 clipTop,
        Vector4 clipBottom, Vector4 viewport, Vector4 effect, Vector4 mirrorBounds)
    {
        Bounds = bounds;
        Clip = clip;
        RoundedClip = roundedClip;
        ClipTop = clipTop;
        ClipBottom = clipBottom;
        Viewport = viewport;
        Effect = effect;
        MirrorBounds = mirrorBounds;
    }
}
