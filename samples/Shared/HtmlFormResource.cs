using Gubb.Compilation;

namespace Gubb.Playground.Shared;

internal sealed record HtmlFormResourceResult(CompiledUiDescription Description, int AcceptedByteCount);

internal static class HtmlFormResource
{
    internal static HtmlFormResourceResult Read(CompiledUiRegistry registry)
    {
        using MemoryStream bytes = VerifiedSampleResource.ReadForm();
        try
        {
            return new HtmlFormResourceResult(CompiledUiCodec.Read(bytes, registry), checked((int)bytes.Length));
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        {
            throw new InvalidDataException("Resource 'html-form.gubb' matched its expectation but decode failed.", error);
        }
    }
}
