using Gubb.Assets;

namespace Gubb.Rendering.Gpu;

internal sealed class FrameRasterImageResourceCache<TResource> : IDisposable where TResource : notnull
{
    internal const int MaximumImageCount = 64;
    internal const long MaximumPixelBytes = 4 * 1024 * 1024;

    private readonly FrameResourceCache<DecodedRasterImage, TResource> _resources;
    private long _pixelBytes;

    internal FrameRasterImageResourceCache(
        Func<DecodedRasterImage, TResource> create,
        Action<TResource>? release = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        _resources = new FrameResourceCache<DecodedRasterImage, TResource>(create, release);
    }

    internal TResource GetOrCreate(DecodedRasterImage image, out bool temporary)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_resources.TryGet(image, out TResource resource))
        {
            temporary = false;
            return resource;
        }

        long pixelBytes = image.RgbaPixels.Length;
        bool canCache = _resources.Count < MaximumImageCount &&
            pixelBytes <= MaximumPixelBytes - _pixelBytes;
        if (!canCache)
        {
            temporary = true;
            return _resources.CreateTemporary(image);
        }

        resource = _resources.CreateTemporary(image);
        _resources.Add(image, resource);
        _pixelBytes += pixelBytes;
        temporary = false;
        return resource;
    }

    internal void ReleaseTemporary(TResource resource) => _resources.ReleaseTemporary(resource);

    internal void Clear()
    {
        _resources.Clear();
        _pixelBytes = 0;
    }

    public void Dispose() => Clear();
}
