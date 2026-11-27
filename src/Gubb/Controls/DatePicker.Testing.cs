namespace Gubb.Controls;

public sealed partial class DatePicker
{
    private static long _nextTestingIdentity;
    private long _testingIdentity;

    internal long TestingIdentity
    {
        get
        {
            VerifyOwnerThread();
            if (_testingIdentity != 0) return _testingIdentity;
            long identity = Interlocked.Increment(ref _nextTestingIdentity);
            if (identity <= 0) throw new InvalidOperationException("DatePicker testing identity space is exhausted.");
            return _testingIdentity = identity;
        }
    }
}
