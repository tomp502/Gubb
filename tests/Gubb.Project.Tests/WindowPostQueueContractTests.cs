using Gubb.Hosting;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class WindowPostQueueContractTests
{
    [Test]
    public void PostsDrainFifoInSixteenCallbackBatchesAndRewakeForRemainder()
    {
        int wakeCount = 0;
        var queue = new WindowPostQueue(() => { wakeCount++; return true; });
        var executed = new List<int>();
        for (int value = 0; value < 20; value++)
        {
            int captured = value;
            Assert.That(queue.TryPost(() => executed.Add(captured)), Is.True);
        }
        Assert.That(wakeCount, Is.EqualTo(1));

        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(executed, Is.EqualTo(Enumerable.Range(0, 16)));
        Assert.That(queue.HasPending, Is.True);
        Assert.That(wakeCount, Is.EqualTo(2));

        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(executed, Is.EqualTo(Enumerable.Range(0, 20)));
        Assert.That(queue.HasPending, Is.False);
        Assert.That(wakeCount, Is.EqualTo(2));
    }

    [Test]
    public void ReentrantPostWaitsForNextBatchAndUsesItsOwnWake()
    {
        int wakeCount = 0;
        var queue = new WindowPostQueue(() => { wakeCount++; return true; });
        var executed = new List<int>();
        queue.TryPost(() =>
        {
            executed.Add(1);
            Assert.That(queue.TryPost(() => executed.Add(2)), Is.True);
        });

        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(executed, Is.EqualTo(new[] { 1 }));
        Assert.That(wakeCount, Is.EqualTo(2));
        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(executed, Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void WakeFailureRejectsInitialPostWithoutRetainingCallback()
    {
        var queue = new WindowPostQueue(() => false);
        Assert.That(queue.TryPost(() => Assert.Fail("Rejected post must not run.")), Is.False);
        Assert.That(queue.HasPending, Is.False);
    }

    [Test]
    public void CallbackOrContinuationWakeFailureStopsAndClearsQueue()
    {
        int wakeCount = 0;
        var queue = new WindowPostQueue(() => ++wakeCount == 1);
        var executed = new List<int>();
        for (int value = 0; value < 17; value++)
        {
            int captured = value;
            Assert.That(queue.TryPost(() => executed.Add(captured)), Is.True);
        }

        Assert.Throws<InvalidOperationException>(() => queue.AcknowledgeWake(() => queue.RunBatch(callback => callback())));
        Assert.That(executed, Is.EqualTo(Enumerable.Range(0, 16)));
        Assert.That(queue.HasPending, Is.False);
        Assert.That(queue.TryPost(() => Assert.Fail("Stopped queue must reject posts.")), Is.False);

        var failing = new WindowPostQueue(() => true);
        failing.TryPost(() => throw new ApplicationException("callback"));
        failing.TryPost(() => Assert.Fail("Stop must drop queued work."));
        Assert.Throws<ApplicationException>(() => failing.AcknowledgeWake(() => failing.RunBatch(callback => callback())));
        Assert.That(failing.HasPending, Is.False);
        Assert.That(failing.TryPost(() => { }), Is.False);
    }
}
