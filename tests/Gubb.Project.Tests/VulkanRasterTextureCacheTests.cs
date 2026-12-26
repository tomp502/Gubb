using Gubb.Rendering.Vulkan;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class VulkanRasterTextureCacheTests
{
    [Test]
    public void RepeatedReferencesShareOneCandidateAndTotalsPartitionLiveAndSpareEntries()
    {
        Assert.That(VulkanRasterTextureCache<object, object>.DefaultSpareByteLimit, Is.EqualTo(16L * 1024 * 1024));
        Assert.That(VulkanRasterTextureCache<object, object>.DefaultSpareEntryLimit, Is.EqualTo(32));
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 64, spareEntryLimit: 2);
        object source = new();

        cache.BeginCandidate();
        var texture = new object();
        cache.Add(source, texture, decodedPixelBytes: 24, nativeImageAllocationBytes: 8, stagingAllocationBytes: 8);
        cache.TouchCandidate(source);
        cache.TouchCandidate(source);
        Assert.That(cache.FinishCandidate(), Is.Empty);
        Assert.That(cache.PendingUploads, Is.EqualTo(new[] { texture }));
        Submit(cache);
        cache.RetireStaging(texture, 8);
        Handoff(cache, cache.TrimSpares());

        var totals = cache.GetTotals();
        Assert.That((totals.LiveEntries, totals.LiveBytes, totals.SpareEntries, totals.SpareBytes),
            Is.EqualTo((1, 32L, 0, 0L)));

        Prepare(cache);
        totals = cache.GetTotals();
        Assert.That((totals.LiveEntries, totals.PendingRetirementEntries, totals.SpareEntries),
            Is.EqualTo((1, 0, 0)), "The last submitted set stays live until a proven replacement submit.");
        Submit(cache);
        totals = cache.GetTotals();
        Assert.That((totals.LiveEntries, totals.PendingRetirementEntries, totals.SpareEntries, totals.SpareBytes),
            Is.EqualTo((0, 0, 1, 32L)));
    }

    [Test]
    public void DiscardedPendingIdentityRemainsBoundedAndObsoletePendingIdentityCanBeTrimmed()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 25, spareEntryLimit: 4);
        object first = new();
        Prepare(cache, 20, first);
        object firstTexture = GetTexture(cache, first);
        Assert.That(Handoff(cache, cache.DiscardRecording()), Is.Empty);
        var totals = cache.GetTotals();
        Assert.That((totals.LiveEntries, totals.SpareEntries, totals.SpareBytes,
            totals.UnsubmittedStagingEntries), Is.EqualTo((0, 1, 20L, 0)));

        object second = new();
        Prepare(cache, 20, second);
        object secondTexture = GetTexture(cache, second);
        Assert.That(cache.PendingUploads, Is.EqualTo(new[] { secondTexture }));
        Assert.That(cache.TryGet(first, out object cachedFirst), Is.True);
        Assert.That(cachedFirst, Is.SameAs(firstTexture));

        object third = new();
        List<object> evicted = Prepare(cache, 20, third);
        object thirdTexture = GetTexture(cache, third);
        Assert.That(evicted, Is.EqualTo(new[] { firstTexture }));
        Assert.That(cache.PendingUploads, Is.EqualTo(new[] { thirdTexture }));
        Assert.That(cache.TryGet(first, out _), Is.False);
        Assert.That(cache.TryGet(second, out object cachedSecond), Is.True);
        Assert.That(cachedSecond, Is.SameAs(secondTexture));
    }

    [Test]
    public void OverBudgetLiveCandidateSurvivesAndIsEvictedAfterDefiniteDiscard()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 10, spareEntryLimit: 1);
        object live = new();
        Prepare(cache, 40, live);
        object texture = GetTexture(cache, live);
        Assert.That(cache.Count, Is.EqualTo(1));
        Assert.That(cache.GetTotals().LiveBytes, Is.EqualTo(40));

        Assert.That(Handoff(cache, cache.DiscardRecording()), Is.EqualTo(new[] { texture }));
        Assert.That(cache.Count, Is.Zero);
    }

    [Test]
    public void StagingTotalsIncludePendingSparesAndRetireExactlyOnce()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 64, spareEntryLimit: 2);
        object source = new();
        var texture = new object();
        cache.BeginCandidate();
        cache.Add(source, texture, decodedPixelBytes: 24, nativeImageAllocationBytes: 8, stagingAllocationBytes: 8);
        cache.TouchCandidate(source);
        cache.FinishCandidate();
        cache.MarkRecorded(texture);
        List<object> currentOnlyUploads = [];
        cache.CopyPendingUploadsTo(currentOnlyUploads);
        Assert.That(currentOnlyUploads, Is.EqualTo(new[] { texture }));

        Assert.That(cache.DiscardRecording(), Is.Empty);
        cache.CopyPendingUploadsTo(currentOnlyUploads);
        Assert.That(currentOnlyUploads, Is.Empty);
        cache.BeginCandidate();
        cache.FinishCandidate();
        cache.CopyPendingUploadsTo(currentOnlyUploads);
        Assert.That(currentOnlyUploads, Is.Empty, "An empty prepare after discard cannot replay a stale candidate upload.");
        var totals = cache.GetTotals();
        Assert.That((totals.SpareEntries, totals.SpareBytes, totals.UnsubmittedStagingEntries,
            totals.UnsubmittedStagingBytes), Is.EqualTo((1, 40L, 1, 8L)));

        cache.BeginCandidate();
        cache.TouchCandidate(source);
        cache.FinishCandidate();
        cache.MarkRecorded(texture);
        Assert.That(cache.GetTotals().UnsubmittedStagingBytes, Is.EqualTo(8));
        cache.SubmitRecorded();
        totals = cache.GetTotals();
        Assert.That((totals.LiveEntries, totals.LiveBytes, totals.UnsubmittedStagingEntries), Is.EqualTo((1, 40L, 0)));

        Prepare(cache);
        Submit(cache);
        totals = cache.GetTotals();
        Assert.That((totals.LiveEntries, totals.PendingRetirementEntries, totals.PendingRetirementBytes,
            totals.SpareEntries), Is.EqualTo((0, 1, 40L, 0)));
        Assert.That(Handoff(cache, cache.TrimSpares()), Is.Empty, "Staging-owning non-live textures are not eligible spares.");

        cache.RetireStaging(texture, 8);
        cache.RetireStaging(texture, 8);
        Handoff(cache, cache.TrimSpares());
        totals = cache.GetTotals();
        Assert.That((totals.LiveEntries, totals.PendingRetirementEntries, totals.SpareEntries, totals.SpareBytes),
            Is.EqualTo((0, 0, 1, 32L)));
    }

    [Test]
    public void ProductionTouchOrderMakesExistingYNewerThanNewX()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 100, spareEntryLimit: 1);
        object y = new();
        Prepare(cache, y);
        Submit(cache);
        object x = new();
        Prepare(cache, x, y);
        Submit(cache);
        object xTexture = GetTexture(cache, x);
        object z = new();
        Prepare(cache, z);
        List<object> evicted = Submit(cache);

        Assert.That(evicted, Is.EqualTo(new[] { xTexture }));
        Assert.That(cache.TryGet(x, out _), Is.False);
        Assert.That(cache.TryGet(y, out object retainedY), Is.True);
        Assert.That(retainedY, Is.SameAs(GetTexture(cache, y)));
    }

    [Test]
    public void ProductionTouchOrderMakesAThenBALeaveANewest()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 100, spareEntryLimit: 1);
        object a = new(), b = new(), c = new();
        Prepare(cache, a, b, c);
        Submit(cache);
        Prepare(cache, a, b);
        Submit(cache);
        Prepare(cache, a, b, a);
        Prepare(cache, c);
        List<object> evicted = Submit(cache);

        Assert.That(cache.TryGet(a, out _), Is.True);
        Assert.That(cache.TryGet(b, out _), Is.False);
        Assert.That(evicted, Has.Count.EqualTo(1));
    }

    [Test]
    public void EmptyAndUnchangedCandidatesDoNotBuildTrimLists()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 100, spareEntryLimit: 2);
        Assert.That(Prepare(cache), Is.SameAs(Prepare(cache)));
        object source = new();
        Prepare(cache, source);
        Submit(cache);
        List<object> firstEmpty = Prepare(cache);
        Assert.That(firstEmpty, Is.Empty);
        List<object> stableEmpty = Prepare(cache);
        Assert.That(stableEmpty, Is.SameAs(firstEmpty));
    }

    [Test]
    public void FortyTinySparesTrimToTheThirtyTwoEntryLimit()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 1_000, spareEntryLimit: 32);
        var textures = new List<object>();
        for (int index = 0; index < 40; index++)
        {
            object texture = new();
            textures.Add(texture);
            cache.Add(new object(), texture, decodedPixelBytes: 1, nativeImageAllocationBytes: 0, stagingAllocationBytes: 0);
        }

        List<object> evicted = Handoff(cache, cache.TrimSpares());
        Assert.That(evicted, Is.EqualTo(textures.Take(8)));
        Assert.That(cache.Count, Is.EqualTo(32));
        Assert.That(cache.GetTotals().SpareEntries, Is.EqualTo(32));
    }

    [Test]
    public void SelectedEvictionsRemainOwnedUntilOneBatchHandoff()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 0, spareEntryLimit: 0);
        var sources = new List<object>();
        var textures = new List<object>();
        for (int index = 0; index < 3; index++)
        {
            object source = new();
            object texture = new();
            sources.Add(source);
            textures.Add(texture);
            cache.Add(source, texture, decodedPixelBytes: 1, nativeImageAllocationBytes: 0, stagingAllocationBytes: 0);
        }

        List<object> batch = cache.TrimSpares();
        Assert.That(batch, Is.EqualTo(textures));
        Assert.That(cache.Count, Is.EqualTo(3));
        for (int index = 0; index < sources.Count; index++)
        {
            Assert.That(cache.TryGet(sources[index], out object retained), Is.True);
            Assert.That(retained, Is.SameAs(textures[index]));
        }

        Assert.That(Handoff(cache, batch), Is.SameAs(batch));
        Assert.That(cache.Count, Is.Zero);
        Assert.That(cache.TrimSpares(), Is.Empty);
    }

    [Test]
    public void FailedTrimPreparationRetriesForUnchangedEmptyCandidateAndIncludesNewSpares()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 0, spareEntryLimit: 0);
        object source = new();
        object firstTexture = new();
        cache.Add(source, firstTexture, decodedPixelBytes: 1, nativeImageAllocationBytes: 0, stagingAllocationBytes: 0);
        cache.BeginCandidate();
        cache.TouchCandidate(source);
        Assert.That(cache.FinishCandidate(), Is.Empty);

        bool failOnce = true;
        cache.BeforeEvictionHandoffForTesting = () =>
        {
            if (!failOnce) return;
            failOnce = false;
            throw new InvalidOperationException("Injected pre-handoff failure.");
        };
        List<object> pending = cache.DiscardRecording();
        Assert.That(pending, Is.EqualTo(new[] { firstTexture }));
        Assert.That(cache.TryGet(source, out object retainedFirst), Is.True);
        Assert.That(retainedFirst, Is.SameAs(firstTexture));
        Assert.Throws<InvalidOperationException>(() => Handoff(cache, pending));
        Assert.That(cache.TryGet(source, out retainedFirst), Is.True);
        cache.BeforeEvictionHandoffForTesting = null;

        object laterTexture = new();
        cache.Add(new object(), laterTexture, decodedPixelBytes: 1, nativeImageAllocationBytes: 0, stagingAllocationBytes: 0);
        cache.BeginCandidate();
        List<object> retry = cache.FinishCandidate();
        Assert.That(retry, Is.EqualTo(new[] { firstTexture, laterTexture }),
            "The same empty candidate must retry the failed trim and include entries added while retry was pending.");
        Handoff(cache, retry);
        Assert.That(cache.Count, Is.Zero);
        Assert.That(cache.TrimSpares(), Is.Empty);
    }

    [Test]
    public void DirectTrimFailureRetriesOnUnchangedFinishAfterStagingRetirement()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 0, spareEntryLimit: 0);
        object source = new();
        object texture = new();
        cache.Add(source, texture, decodedPixelBytes: 1, nativeImageAllocationBytes: 0, stagingAllocationBytes: 8);
        cache.BeginCandidate();
        cache.TouchCandidate(source);
        Assert.That(cache.FinishCandidate(), Is.Empty);
        cache.MarkRecorded(texture);
        Assert.That(cache.SubmitRecorded(), Is.Empty);

        cache.BeginCandidate();
        Assert.That(cache.FinishCandidate(), Is.Empty);
        Assert.That(cache.SubmitRecorded(), Is.Empty);
        cache.RetireStaging(texture, stagingAllocationBytes: 8);
        Assert.That(cache.GetTotals().SpareEntries, Is.EqualTo(1));

        bool failOnce = true;
        cache.BeforeEvictionHandoffForTesting = () =>
        {
            if (!failOnce) return;
            failOnce = false;
            throw new InvalidOperationException("Injected direct-trim pre-handoff failure.");
        };
        List<object> pending = cache.TrimSpares();
        Assert.That(pending, Is.EqualTo(new[] { texture }));
        Assert.That(cache.TryGet(source, out object retained), Is.True);
        Assert.That(retained, Is.SameAs(texture));
        Assert.Throws<InvalidOperationException>(() => Handoff(cache, pending));
        Assert.That(cache.TryGet(source, out retained), Is.True);
        cache.BeforeEvictionHandoffForTesting = null;

        cache.BeginCandidate();
        List<object> retry = cache.FinishCandidate();
        Assert.That(retry, Is.EqualTo(new[] { texture }),
            "An unchanged candidate retries a failed direct trim after staging made the spare eligible.");
        Handoff(cache, retry);
        Assert.That(cache.Count, Is.Zero);
    }

    [Test]
    public void DiscardBeforeFirstCandidateTouchClearsPreviousCandidateAndUploadQueue()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 0, spareEntryLimit: 0);
        object source = new();
        Prepare(cache, 10, source);
        object texture = GetTexture(cache, source);
        List<object> currentOnlyUploads = [];
        cache.CopyPendingUploadsTo(currentOnlyUploads);
        Assert.That(currentOnlyUploads, Is.EqualTo(new[] { texture }));

        cache.BeginCandidate();
        List<object> evicted = Handoff(cache, cache.DiscardRecording());
        cache.CopyPendingUploadsTo(currentOnlyUploads);
        Assert.That(evicted, Is.EqualTo(new[] { texture }));
        Assert.That(currentOnlyUploads, Is.Empty);
        Assert.That(cache.Count, Is.Zero);

        cache.BeginCandidate();
        cache.FinishCandidate();
        cache.CopyPendingUploadsTo(currentOnlyUploads);
        Assert.That(currentOnlyUploads, Is.Empty);
    }

    [Test]
    public void DiscardedUploadIsRetainedUntilTheNextSubmittedCandidateUsesIt()
    {
        var cache = new VulkanRasterTextureCache<object, object>(spareByteLimit: 100, spareEntryLimit: 1);
        object sourceA = new();
        object sourceB = new();

        Prepare(cache, 10L, sourceA);
        object textureA = GetTexture(cache, sourceA);
        Assert.That(cache.PendingUploads, Is.EqualTo(new[] { textureA }));
        Submit(cache);

        Prepare(cache, 10L, sourceB);
        object textureB = GetTexture(cache, sourceB);
        Assert.That(cache.PendingUploads, Is.EqualTo(new[] { textureB }));
        cache.MarkRecorded(textureB);
        Assert.That(Handoff(cache, cache.DiscardRecording()), Is.Empty);
        Assert.That(cache.TryGet(sourceA, out object retainedA), Is.True);
        Assert.That(retainedA, Is.SameAs(textureA), "discarding B does not retire A from the submitted frame");

        Prepare(cache, 10L, sourceA, sourceB, sourceB);
        Assert.That(cache.PendingUploads, Is.EqualTo(new[] { textureB }),
            "the discarded B identity is uploaded once even when the next candidate touches it twice");
        Submit(cache);
        Assert.That(cache.GetTotals().LiveEntries, Is.EqualTo(2));

        Prepare(cache, 10L, sourceA, sourceB);
        Assert.That(cache.PendingUploads, Is.Empty, "a submitted A+B candidate leaves neither texture pending");
        Submit(cache);
        Assert.That(cache.TryGet(sourceA, out retainedA), Is.True);
        Assert.That(retainedA, Is.SameAs(textureA));
        Assert.That(cache.GetTotals().LiveEntries, Is.EqualTo(2));
    }

    private static List<object> Prepare(VulkanRasterTextureCache<object, object> cache,
        params object[] operationSources) => Prepare(cache, 10, operationSources);

    private static List<object> Prepare(VulkanRasterTextureCache<object, object> cache, long byteCost,
        params object[] operationSources)
    {
        cache.EnsureCapacity(cache.Count + operationSources.Length);
        cache.BeginCandidate();
        foreach (object source in operationSources)
        {
            if (!cache.TryGet(source, out _))
                cache.Add(source, new object(), byteCost, 0, 0);
            cache.TouchCandidate(source);
        }
        return Handoff(cache, cache.FinishCandidate());
    }

    private static List<object> Submit(VulkanRasterTextureCache<object, object> cache)
    {
        foreach (object texture in cache.PendingUploads)
            cache.MarkRecorded(texture);
        return Handoff(cache, cache.SubmitRecorded());
    }

    private static List<object> Handoff(VulkanRasterTextureCache<object, object> cache, List<object> evicted)
    {
        cache.RemoveEvictions(evicted);
        return evicted;
    }

    private static object GetTexture(VulkanRasterTextureCache<object, object> cache, object source)
    {
        if (cache.TryGet(source, out object texture)) return texture;
        Assert.Fail("Expected source texture to remain in the cache.");
        return null!;
    }
}
