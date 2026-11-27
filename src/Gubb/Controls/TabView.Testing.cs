using System.Runtime.CompilerServices;
using Gubb.Ui;

namespace Gubb.Controls;

public sealed partial class TabView
{
    private sealed class TestingIdentityValue(long value)
    {
        internal long Value { get; } = value;
    }

    private static readonly ConditionalWeakTable<UiNode, TestingIdentityValue> TestingIdentities = new();
    private static long _nextTestingIdentity;

    internal long TestingIdentity => GetTestingIdentity(this);
    internal Button TestingHeader(int index) { EnsureReady(); return _headersByPage![index]; }
    internal Button TestingCloseButton(int index) { EnsureReady(); return _closeButtonsByPage![index]; }
    internal Button? TestingNewTabButton { get { EnsureReady(); return _newTabButton; } }
    internal static long GetTestingIdentity(UiNode node) => TestingIdentities.GetValue(node,
        static _ => new TestingIdentityValue(Interlocked.Increment(ref _nextTestingIdentity))).Value;
}
