using System.Reflection;
using System.Security.Cryptography;
using Gubb.Assets;

namespace Gubb.Playground.Shared;

internal static class VerifiedSampleResource
{
    private const long FormLimit = 16 * 1024 * 1024;
    private const long PngLimit = 1024 * 1024;

    internal static SvgImage LoadSvg(string name)
    {
        using Stream stream = typeof(VerifiedSampleResource).Assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"SVG resource '{name}' is missing.");
        return SvgImage.LoadSvg(stream);
    }

    internal static MemoryStream ReadForm()
    {
        ValidateMetadata("html-form.gubb", HtmlFormExpectation.FileName, HtmlFormExpectation.Length, HtmlFormExpectation.Sha256, FormLimit);
        string path = Path.Combine(AppContext.BaseDirectory, HtmlFormExpectation.FileName);
        return Read("html-form.gubb", HtmlFormExpectation.Length, HtmlFormExpectation.Sha256, FormLimit,
            () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
    }

    internal static MemoryStream ReadRaster(Assembly assembly, string name)
    {
        (string identity, long length, string digest) = name switch
        {
            "Gubb.Playground.RasterA.png" => (RasterExpectation.RasterAName, RasterExpectation.RasterALength, RasterExpectation.RasterASha256),
            "Gubb.Playground.RasterB.png" => (RasterExpectation.RasterBName, RasterExpectation.RasterBLength, RasterExpectation.RasterBSha256),
            _ => throw new InvalidDataException($"Raster resource '{name}' has an undeclared identity.")
        };
        ValidateMetadata(name, identity, length, digest, PngLimit);
        return Read(name, length, digest, PngLimit,
            () => assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException($"Raster resource '{name}' is missing."));
    }

    internal static void Preflight()
    {
        using (ReadForm()) { }
        Assembly assembly = typeof(VerifiedSampleResource).Assembly;
        using (ReadRaster(assembly, RasterExpectation.RasterAName)) { }
        using (ReadRaster(assembly, RasterExpectation.RasterBName)) { }
    }

    private static void ValidateMetadata(string identity, string declared, long length, string digest, long limit)
    {
        try
        {
            if (identity != declared || length < 0 || length > limit || digest.Length != 64 || Convert.FromHexString(digest).Length != 32)
                throw new InvalidDataException($"Resource '{identity}' metadata is invalid.");
        }
        catch (FormatException error) { throw new InvalidDataException($"Resource '{identity}' metadata is invalid.", error); }
    }

    private static MemoryStream Read(string identity, long length, string digest, long limit, Func<Stream> open)
    {
        if (length > limit) throw new InvalidDataException($"Resource '{identity}' metadata length exceeds its {limit}-byte limit.");
        Stream input;
        try { input = open(); }
        catch (FileNotFoundException error) { throw new FileNotFoundException($"Resource '{identity}' is missing.", error.FileName, error); }
        catch (DirectoryNotFoundException error) { throw new FileNotFoundException($"Resource '{identity}' is missing.", error); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new IOException($"Resource '{identity}' open failed.", error); }
        byte[] bytes = new byte[(int)length];
        using (input)
        {
            int offset = 0;
            try
            {
                while (offset < bytes.Length)
                {
                    int count = input.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new InvalidDataException($"Resource '{identity}' read was short: expected {length} bytes.");
                    offset += count;
                }
                if (input.ReadByte() != -1) throw new InvalidDataException($"Resource '{identity}' read was long: expected {length} bytes.");
            }
            catch (InvalidDataException) { throw; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { throw new IOException($"Resource '{identity}' read failed.", error); }
        }
        byte[] expected = Convert.FromHexString(digest);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), expected))
            throw new InvalidDataException($"Resource '{identity}' SHA-256 does not match its compiled expectation.");
        return new MemoryStream(bytes, writable: false);
    }
}
