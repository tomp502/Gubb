using Gubb.Assets;

namespace Gubb.Drawing;

internal sealed class DecodedRasterImageCache<TKey> where TKey : notnull
{
    private const int Capacity = 16;
    private readonly (TKey Key, DecodedRasterImage Image)[] _entries = new (TKey, DecodedRasterImage)[Capacity];
    private int _nextEntry;

    internal bool TryGet(TKey key, out DecodedRasterImage image)
    {
        foreach ((TKey entryKey, DecodedRasterImage entryImage) in _entries)
        {
            if (entryImage is not null && EqualityComparer<TKey>.Default.Equals(entryKey, key))
            {
                image = entryImage;
                return true;
            }
        }

        image = null!;
        return false;
    }

    internal void Add(TKey key, DecodedRasterImage image)
    {
        _entries[_nextEntry] = (key, image);
        _nextEntry = (_nextEntry + 1) % Capacity;
    }
}
