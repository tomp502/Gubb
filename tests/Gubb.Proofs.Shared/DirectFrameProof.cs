using Gubb.Hosting;
using System.Runtime.ExceptionServices;
using Gubb.Proofs.Shared;

namespace Gubb.Proofs.Shared;

internal static class DirectFrameProof
{
    private static readonly List<object> Retained = [];
    internal static int Run(IUiNativeContext context, UiRendering rendering, UiNativeTargetKind kind, UiFrameMode frame)
    {
        var client = new DirectFrameProofClient(rendering.Factory, frame, kind, () => context.RetainUntilProcessExit());
        Exception? primary = null;
        try
        {
            client.ValidateNativeTarget(kind);
            context.Open(client);
            context.Run(client);
        }
        catch (Exception error) { primary = error; }
        try { client.Close(); client.ThrowIfCallbackFailed(); }
        catch (Exception cleanup) { primary = primary is null ? cleanup : new AggregateException("Direct frame proof and client cleanup both failed.", primary, cleanup); }
        if (client.IsRetained)
        {
            lock (Retained) { Retained.Add(context); Retained.Add(client); Retained.Add(rendering); }
        }
        else try { context.Dispose(); }
        catch (Exception cleanup) { primary = primary is null ? cleanup : new AggregateException("Direct frame proof and native-context cleanup both failed.", primary, cleanup); }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        return 0;
    }
}
