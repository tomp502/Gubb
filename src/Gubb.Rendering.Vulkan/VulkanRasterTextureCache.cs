namespace Gubb.Rendering.Vulkan;

/// <summary>Tracks renderer-owned raster textures and keeps only bounded, unused entries as spares.</summary>
internal sealed class VulkanRasterTextureCache<TSource, TTexture>
    where TSource : class
    where TTexture : class
{
    private static readonly List<TTexture> NoEvictions = [];
    internal const long DefaultSpareByteLimit = 16L * 1024 * 1024;
    internal const int DefaultSpareEntryLimit = 32;

    private sealed class Entry(TSource source, TTexture texture, long bytes, long stagingBytes, long order)
    {
        internal TSource Source { get; } = source;
        internal TTexture Texture { get; } = texture;
        internal long Bytes { get; set; } = bytes;
        internal long StagingBytes { get; set; } = stagingBytes;
        internal long Order { get; set; } = order;
        internal bool NeedsUpload { get; set; } = true;
    }

    private readonly Dictionary<TSource, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<TTexture, Entry> _byTexture = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TSource> _candidate = new(ReferenceEqualityComparer.Instance);
    private readonly List<TSource> _candidateOrder = [];
    private readonly HashSet<TSource> _previousCandidate = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TSource> _lastSubmitted = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TTexture> _recorded = new(ReferenceEqualityComparer.Instance);
    private readonly List<TTexture> _pendingEvictions = [];
    private int _pendingEvictionIndex;
    private bool _trimPending;
    private readonly long _spareByteLimit;
    private readonly int _spareEntryLimit;
    private long _nextOrder;

    internal Action? BeforeEvictionHandoffForTesting { get; set; }

    internal VulkanRasterTextureCache(long spareByteLimit = DefaultSpareByteLimit,
        int spareEntryLimit = DefaultSpareEntryLimit)
    {
        if (spareByteLimit < 0) throw new ArgumentOutOfRangeException(nameof(spareByteLimit));
        if (spareEntryLimit < 0) throw new ArgumentOutOfRangeException(nameof(spareEntryLimit));
        _spareByteLimit = spareByteLimit;
        _spareEntryLimit = spareEntryLimit;
    }

    internal int Count => _entries.Count;
    internal CacheTotals GetTotals()
    {
        int liveEntries = 0, spareEntries = 0, pendingRetirementEntries = 0, unsubmittedStagingEntries = 0;
        long liveBytes = 0, spareBytes = 0, pendingRetirementBytes = 0, unsubmittedStagingBytes = 0;
        foreach (Entry entry in _entries.Values)
        {
            bool live = _candidate.Contains(entry.Source) || _lastSubmitted.Contains(entry.Source);
            if (live)
            {
                liveEntries++;
                liveBytes = checked(liveBytes + entry.Bytes);
            }
            else if (!entry.NeedsUpload && entry.StagingBytes > 0)
            {
                pendingRetirementEntries++;
                pendingRetirementBytes = checked(pendingRetirementBytes + entry.Bytes);
            }
            else
            {
                spareEntries++;
                spareBytes = checked(spareBytes + entry.Bytes);
            }

            if (entry.NeedsUpload && entry.StagingBytes > 0)
            {
                unsubmittedStagingEntries++;
                unsubmittedStagingBytes = checked(unsubmittedStagingBytes + entry.StagingBytes);
            }
        }
        return new(liveEntries, liveBytes, spareEntries, spareBytes, pendingRetirementEntries,
            pendingRetirementBytes, unsubmittedStagingEntries, unsubmittedStagingBytes);
    }

    internal readonly record struct CacheTotals(int LiveEntries, long LiveBytes, int SpareEntries, long SpareBytes,
        int PendingRetirementEntries, long PendingRetirementBytes, int UnsubmittedStagingEntries, long UnsubmittedStagingBytes);

    internal void EnsureCapacity(int capacity)
    {
        _entries.EnsureCapacity(capacity);
        _byTexture.EnsureCapacity(capacity);
    }

    internal bool TryGet(TSource source, out TTexture texture)
    {
        if (_entries.TryGetValue(source, out Entry? entry))
        {
            texture = entry.Texture;
            return true;
        }
        texture = null!;
        return false;
    }

    internal void Add(TSource source, TTexture texture, long decodedPixelBytes,
        long nativeImageAllocationBytes, long stagingAllocationBytes)
    {
        if (decodedPixelBytes < 0 || nativeImageAllocationBytes < 0 || stagingAllocationBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(decodedPixelBytes));
        long bytes = checked(decodedPixelBytes + nativeImageAllocationBytes + stagingAllocationBytes);
        var entry = new Entry(source, texture, bytes, stagingAllocationBytes, _nextOrder++);
        _entries.Add(source, entry);
        try { _byTexture.Add(texture, entry); _trimPending = true; }
        catch { _entries.Remove(source); throw; }
    }

    /// <summary>Begins collecting the upcoming frame's candidate in actual operation order.</summary>
    internal void BeginCandidate()
    {
        _previousCandidate.Clear();
        _previousCandidate.UnionWith(_candidate);
        _candidate.Clear();
        _candidateOrder.Clear();
    }

    /// <summary>Records each actual image use; repeated references refresh LRU without duplicating uploads.</summary>
    internal void TouchCandidate(TSource source)
    {
        if (_candidate.Add(source)) _candidateOrder.Add(source);
        if (_entries.TryGetValue(source, out Entry? entry)) entry.Order = _nextOrder++;
    }

    /// <summary>Trims only when the candidate membership changed.</summary>
    internal List<TTexture> FinishCandidate()
    {
        bool candidateChanged = !_candidate.SetEquals(_previousCandidate);
        _previousCandidate.Clear();
        if (candidateChanged) _trimPending = true;
        return _trimPending ? Trim() : PendingEvictionsOrNone();
    }

    internal IEnumerable<TTexture> PendingUploads => _candidateOrder
        .Where(_entries.ContainsKey)
        .Select(source => _entries[source])
        .Where(entry => entry.NeedsUpload)
        .Select(entry => entry.Texture);

    internal int PendingUploadCount
    {
        get
        {
            int count = 0;
            foreach (TSource source in _candidateOrder)
                if (_entries.TryGetValue(source, out Entry? entry) && entry.NeedsUpload) count++;
            return count;
        }
    }

    internal void CopyPendingUploadsTo(List<TTexture> destination)
    {
        destination.Clear();
        foreach (TSource source in _candidateOrder)
            if (_entries.TryGetValue(source, out Entry? entry) && entry.NeedsUpload)
                destination.Add(entry.Texture);
    }

    internal void MarkRecorded(TTexture texture) => _recorded.Add(texture);

    /// <summary>Only a confirmed queue submit changes the protected working set or upload state.</summary>
    internal List<TTexture> SubmitRecorded()
    {
        foreach (TTexture texture in _recorded)
            if (_byTexture.TryGetValue(texture, out Entry? entry)) entry.NeedsUpload = false;
        _recorded.Clear();
        bool unchanged = _lastSubmitted.SetEquals(_candidate);
        _lastSubmitted.Clear();
        _lastSubmitted.UnionWith(_candidate);
        if (!unchanged) _trimPending = true;
        return _trimPending ? Trim() : PendingEvictionsOrNone();
    }

    /// <summary>Clears a confirmed pre-submit candidate, leaving its uploads eligible for bounded retention.</summary>
    internal List<TTexture> DiscardRecording()
    {
        _recorded.Clear();
        bool alreadyEmpty = _candidate.Count == 0 && _previousCandidate.Count == 0;
        _candidate.Clear();
        _candidateOrder.Clear();
        _previousCandidate.Clear();
        if (!alreadyEmpty) _trimPending = true;
        return _trimPending ? Trim() : PendingEvictionsOrNone();
    }

    internal void RetireStaging(TTexture texture, long stagingAllocationBytes)
    {
        if (stagingAllocationBytes < 0) throw new ArgumentOutOfRangeException(nameof(stagingAllocationBytes));
        _byTexture.TryGetValue(texture, out Entry? entry);
        if (entry is not null)
        {
            long released = Math.Min(entry.StagingBytes, stagingAllocationBytes);
            entry.StagingBytes -= released;
            entry.Bytes -= released;
        }
    }

    internal List<TTexture> TrimSpares() => Trim();

    internal List<TTexture> Clear()
    {
        int pendingCount = _pendingEvictions.Count - _pendingEvictionIndex;
        var textures = new List<TTexture>(checked(pendingCount + _entries.Count));
        for (int index = _pendingEvictionIndex; index < _pendingEvictions.Count; index++)
            textures.Add(_pendingEvictions[index]);
        foreach (Entry entry in _entries.Values) textures.Add(entry.Texture);
        _pendingEvictions.EnsureCapacity(textures.Count);
        _pendingEvictions.Clear();
        _pendingEvictions.AddRange(textures);
        _pendingEvictionIndex = 0;
        _entries.Clear();
        _byTexture.Clear();
        _candidate.Clear();
        _candidateOrder.Clear();
        _previousCandidate.Clear();
        _lastSubmitted.Clear();
        _recorded.Clear();
        _trimPending = false;
        return textures;
    }

    private List<TTexture> Trim()
    {
        _trimPending = true;
        List<TTexture> pending = PendingEvictionsOrNone();
        if (pending.Count != 0) return pending;
        if (_entries.Count == 0) { _trimPending = false; return NoEvictions; }
        int count = 0;
        long bytes = 0;
        foreach (Entry entry in _entries.Values)
        {
            if (IsEligibleSpare(entry))
            {
                count++;
                bytes = checked(bytes + entry.Bytes);
            }
        }
        if (count <= _spareEntryLimit && bytes <= _spareByteLimit)
        {
            _trimPending = false;
            return NoEvictions;
        }

        var spares = new List<Entry>(count);
        foreach (Entry entry in _entries.Values)
            if (IsEligibleSpare(entry)) spares.Add(entry);
        spares.Sort(static (left, right) => left.Order.CompareTo(right.Order));
        int evictionCount = 0;
        while ((count > _spareEntryLimit || bytes > _spareByteLimit) && evictionCount < spares.Count)
        {
            Entry entry = spares[evictionCount++];
            count--;
            bytes -= entry.Bytes;
        }

        // Secure the complete ordered handoff before removing cache ownership. In particular,
        // List.Add must not be able to fail halfway through the ownership transfer.
        var evicted = new List<TTexture>(evictionCount);
        for (int index = 0; index < evictionCount; index++)
            evicted.Add(spares[index].Texture);

        BeforeEvictionHandoffForTesting?.Invoke();

        // Keep an authoritative retry suffix until the renderer confirms each destruction.
        _pendingEvictions.EnsureCapacity(evictionCount);
        _pendingEvictions.AddRange(evicted);
        _pendingEvictionIndex = 0;

        for (int index = 0; index < evictionCount; index++)
        {
            Entry entry = spares[index];
            _entries.Remove(entry.Source);
            _byTexture.Remove(entry.Texture);
            _recorded.Remove(entry.Texture);
        }
        _trimPending = false;
        return evicted;
    }

    private List<TTexture> PendingEvictionsOrNone() =>
        _pendingEvictionIndex < _pendingEvictions.Count
            ? _pendingEvictions.GetRange(_pendingEvictionIndex, _pendingEvictions.Count - _pendingEvictionIndex)
            : NoEvictions;

    internal void AcknowledgeEviction(TTexture texture)
    {
        if (_pendingEvictionIndex >= _pendingEvictions.Count ||
            !ReferenceEquals(_pendingEvictions[_pendingEvictionIndex], texture))
            throw new InvalidOperationException("Raster eviction acknowledgement is out of order.");
        _pendingEvictions[_pendingEvictionIndex++] = null!;
        if (_pendingEvictionIndex == _pendingEvictions.Count)
        {
            _pendingEvictions.Clear();
            _pendingEvictionIndex = 0;
        }
    }

    private bool IsEligibleSpare(Entry entry) =>
        !_candidate.Contains(entry.Source) && !_lastSubmitted.Contains(entry.Source) &&
        (entry.NeedsUpload || entry.StagingBytes == 0);
}
