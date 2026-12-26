namespace Gubb.Rendering.Gpu;

internal sealed class FrameResourceCache<TSource, TResource> : IDisposable
    where TSource : class
    where TResource : notnull
{
    private readonly Func<TSource, TResource> _create;
    private readonly Action<TResource>? _release;
    private readonly Dictionary<TSource, TResource> _resources = new(ReferenceEqualityComparer.Instance);

    internal FrameResourceCache(Func<TSource, TResource> create, Action<TResource>? release = null)
    {
        _create = create ?? throw new ArgumentNullException(nameof(create));
        _release = release;
    }

    internal int Count => _resources.Count;

    internal TResource GetOrCreate(TSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_resources.TryGetValue(source, out TResource? resource))
            return resource;

        resource = _create(source);
        Add(source, resource);
        return resource;
    }

    internal bool TryGet(TSource source, out TResource resource)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _resources.TryGetValue(source, out resource!);
    }

    internal void Add(TSource source, TResource resource)
    {
        try
        {
            _resources.Add(source, resource);
        }
        catch
        {
            _release?.Invoke(resource);
            throw;
        }
    }

    internal TResource CreateTemporary(TSource source) => _create(source);

    internal void ReleaseTemporary(TResource resource) => _release?.Invoke(resource);

    internal void Clear()
    {
        if (_release is not null)
        {
            foreach (TResource resource in _resources.Values)
                _release(resource);
        }

        _resources.Clear();
    }

    public void Dispose() => Clear();
}
