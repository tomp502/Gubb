using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Gubb.FrameworkOperations;

internal static class MeasurementLoop
{
    internal static IReadOnlyList<BatchResult> Run(int count, int warmup, int repeats,
        Action<int> apply, Action<int> verify, Func<string> result, Action<int>? setup = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfNegative(warmup);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(repeats);
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(verify);
        ArgumentNullException.ThrowIfNull(result);

        for (int index = 0; index < warmup; index++)
        {
            setup?.Invoke(index);
            apply(index);
        }
        if (warmup > 0) verify(warmup - 1);

        var batches = new BatchResult[repeats];
        for (int repeat = 0; repeat < repeats; repeat++)
        {
            int firstIndex = checked(warmup + repeat * count);
            long elapsedTicks;
            long allocatedBytes;
            if (setup is null)
            {
                long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                long startedAt = Stopwatch.GetTimestamp();
                for (int index = 0; index < count; index++)
                    apply(firstIndex + index);
                elapsedTicks = Stopwatch.GetTimestamp() - startedAt;
                allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            }
            else
            {
                elapsedTicks = 0;
                allocatedBytes = 0;
                for (int index = 0; index < count; index++)
                {
                    int operationIndex = firstIndex + index;
                    setup(operationIndex);
                    long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                    long startedAt = Stopwatch.GetTimestamp();
                    apply(operationIndex);
                    elapsedTicks += Stopwatch.GetTimestamp() - startedAt;
                    allocatedBytes += GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                }
            }
            verify(firstIndex + count - 1);
            batches[repeat] = new BatchResult(repeat + 1, count, elapsedTicks,
                (double)elapsedTicks / Stopwatch.Frequency * 1_000, allocatedBytes,
                (double)allocatedBytes / count, result());
        }

        return batches;
    }
}

internal sealed record BatchResult(int Repeat, int AppliedWork, long ElapsedTicks, double ElapsedMilliseconds,
    long ThreadAllocatedBytes, double ThreadAllocatedBytesPerOperation, string Result);

internal sealed record BuildFacts(DateTimeOffset StartedUtc, string MachineName, string OperatingSystem,
    int ProcessorCount, string ProcessArchitecture, string RuntimeVersion, string Configuration,
    string HarnessAssemblyPath, string HarnessAssemblySha256, string GubbAssemblyPath, string GubbAssemblySha256)
{
    internal static BuildFacts Capture()
    {
        Assembly harness = typeof(MeasurementLoop).Assembly;
        Assembly gubb = typeof(Gubb.Ui.UiRoot).Assembly;
        return new BuildFacts(DateTimeOffset.UtcNow, Environment.MachineName, Environment.OSVersion.ToString(),
            Environment.ProcessorCount, RuntimeInformation.ProcessArchitecture.ToString(), Environment.Version.ToString(),
            harness.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "unknown",
            harness.Location, Hash(harness.Location), gubb.Location, Hash(gubb.Location));
    }

    private static string Hash(string path)
    {
        using FileStream assembly = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(assembly)).ToLowerInvariant();
    }
}
