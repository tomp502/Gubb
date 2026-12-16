using System.Drawing;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Gubb.Styling;
using SkiaSharp;
using Svg.Model;
using Svg.Skia;

namespace Gubb.Assets;

/// <summary>A bounded, self-contained static SVG used for control artwork.</summary>
/// <remarks>Only SVG paths and solid, <c>currentColor</c> or <c>none</c> paint are supported. The source is retained; resolved RGBA images are rasterised on demand, up to 512 pixels per side.</remarks>
public sealed class SvgImage : IconImage
{
    internal const int MaximumSourceBytes = 786_432;
    private const int MaximumDimension = 512;
    private static readonly XNamespace SvgNamespace = "http://www.w3.org/2000/svg";
    private static readonly HashSet<string> RootAttributes = new(StringComparer.Ordinal)
    {
        "width", "height", "viewBox", "version", "fill", "stroke", "stroke-width",
        "stroke-linecap", "stroke-linejoin"
    };
    private static readonly HashSet<string> PathAttributes = new(StringComparer.Ordinal)
    {
        "d", "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "opacity"
    };

    private readonly byte[] _source;
    private readonly double _viewBoxWidth, _viewBoxHeight;
    private readonly object _cacheLock = new();
    private ResolvedImage? _lastResolved;

    private readonly record struct ResolvedKey(int Width, int Height, RgbColor Foreground, bool Tint);
    private sealed record ResolvedImage(ResolvedKey Key, DecodedRasterImage Image);

    private SvgImage(byte[] source, double viewBoxWidth, double viewBoxHeight)
    {
        _source = source;
        _viewBoxWidth = viewBoxWidth;
        _viewBoxHeight = viewBoxHeight;
    }

    internal override double AspectRatio => _viewBoxWidth / _viewBoxHeight;

    /// <summary>Loads one bounded, self-contained static SVG from the stream's current position without taking ownership of it.</summary>
    /// <param name="source">A readable stream positioned at the SVG document.</param>
    /// <returns>The validated SVG image, rasterised when requested by a renderer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The stream cannot be read.</exception>
    /// <exception cref="InvalidDataException">The source is too large, malformed or outside the supported static path subset.</exception>
    public static SvgImage LoadSvg(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("The SVG source must be readable.", nameof(source));
        using var copy = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (true)
        {
            int remaining = MaximumSourceBytes - (int)copy.Length;
            int count = source.Read(buffer, 0, Math.Min(buffer.Length, remaining));
            if (count == 0) break;
            copy.Write(buffer, 0, count);
            if (copy.Length == MaximumSourceBytes && source.ReadByte() != -1)
                throw new InvalidDataException("The SVG source exceeds the supported 786432-byte limit.");
        }
        return LoadSvg(copy.ToArray());
    }

    /// <summary>Loads one bounded, self-contained static SVG from bytes.</summary>
    /// <param name="source">The SVG document bytes.</param>
    /// <returns>The validated SVG image, rasterised when requested by a renderer.</returns>
    /// <exception cref="InvalidDataException">The input is empty, exceeds 786432 bytes, is malformed or uses unsupported SVG content.</exception>
    public static SvgImage LoadSvg(ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty || source.Length > MaximumSourceBytes)
            throw new InvalidDataException("The SVG source must contain between 1 and 786432 bytes.");
        byte[] ownedSource = source.ToArray();
        (double width, double height) = ValidateSource(ownedSource);
        using var stream = new MemoryStream(ownedSource, writable: false);
        using var svg = CreateRenderer(width, height);
        try
        {
            if (svg.Load(stream) is null || svg.Picture is null)
                throw new InvalidDataException("The SVG could not be compiled as a static icon.");
        }
        catch (InvalidDataException) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new InvalidDataException("The SVG could not be compiled as a static icon.", exception);
        }
        return new SvgImage(ownedSource, width, height);
    }

    internal override DecodedRasterImage Resolve(int pixelWidth, int pixelHeight,
        RgbColor foreground, bool tintWithCurrentColor)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(pixelWidth), "SVG output dimensions must be positive.");
        (int width, int height) = BoundOutputSize(pixelWidth, pixelHeight);
        var key = new ResolvedKey(width, height, foreground, tintWithCurrentColor);
        lock (_cacheLock)
            if (_lastResolved is { } cached && cached.Key == key) return cached.Image;

        DecodedRasterImage resolved = Render(width, height, foreground, tintWithCurrentColor);
        lock (_cacheLock)
        {
            if (_lastResolved is { } cached && cached.Key == key) return cached.Image;
            _lastResolved = new ResolvedImage(key, resolved);
            return resolved;
        }
    }

    private DecodedRasterImage Render(int width, int height, RgbColor foreground, bool tintWithCurrentColor)
    {
        using var stream = new MemoryStream(_source, writable: false);
        using var svg = CreateRenderer(_viewBoxWidth, _viewBoxHeight);
        var parameters = new SvgParameters(null, null, Color.FromArgb(foreground.R, foreground.G, foreground.B));
        SKPicture picture;
        try
        {
            picture = svg.Load(stream, parameters) ??
                throw new InvalidDataException("The SVG could not be rendered at the requested size.");
        }
        catch (InvalidDataException) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new InvalidDataException("The SVG could not be rendered at the requested size.", exception);
        }
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            SKRect viewport = picture.CullRect;
            if (!float.IsFinite(viewport.Left) || !float.IsFinite(viewport.Top) ||
                !float.IsFinite(viewport.Width) || !float.IsFinite(viewport.Height) ||
                viewport.Width <= 0 || viewport.Height <= 0)
                throw new InvalidDataException("The SVG has no finite positive viewport.");
            float scale = Math.Min(width / viewport.Width, height / viewport.Height);
            canvas.Translate((width - viewport.Width * scale) / 2 - viewport.Left * scale,
                (height - viewport.Height * scale) / 2 - viewport.Top * scale);
            canvas.Scale(scale);
            canvas.DrawPicture(picture);
            canvas.Flush();
        }

        byte[] pixels = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            SKColor pixel = bitmap.GetPixel(x, y); // GetPixel returns straight, unpremultiplied channels.
            int offset = (y * width + x) * 4;
            pixels[offset] = tintWithCurrentColor ? foreground.R : pixel.Red;
            pixels[offset + 1] = tintWithCurrentColor ? foreground.G : pixel.Green;
            pixels[offset + 2] = tintWithCurrentColor ? foreground.B : pixel.Blue;
            pixels[offset + 3] = pixel.Alpha;
        }
        return new DecodedRasterImage(width, height, pixels);
    }

    private static SKSvg CreateRenderer(double width, double height)
    {
        var svg = new SKSvg();
        svg.Settings.EnableJavaScript = false;
        svg.Settings.EnableSvgFonts = false;
        svg.Settings.EnableTextReferences = false;
        svg.Settings.EnableFilterBackgroundInputs = false;
        svg.Settings.EnableBrokenImagePlaceholders = false;
        svg.Settings.StandaloneViewport = new SKRect(0, 0, (float)width, (float)height);
        return svg;
    }

    private static (double Width, double Height) ValidateSource(byte[] source)
    {
        try
        {
            using var stream = new MemoryStream(source, writable: false);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumSourceBytes
            };
            using XmlReader reader = XmlReader.Create(stream, settings);
            XDocument document = XDocument.Load(reader);
            XElement root = document.Root ?? throw new InvalidDataException("The SVG has no root element.");
            if (root.Name != SvgNamespace + "svg")
                throw new InvalidDataException("The SVG root must use the SVG namespace.");

            ValidateAttributes(root, RootAttributes);
            ValidatePathNumbers(root);
            foreach (XNode node in document.Nodes())
                if (node is XProcessingInstruction or XDocumentType)
                    throw new InvalidDataException("SVG processing instructions and document types are not supported.");

            string viewBox = (string?)root.Attribute("viewBox") ??
                throw new InvalidDataException("The SVG requires a viewBox.");
            string[] values = viewBox.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
            if (values.Length != 4 || !TryFinite(values[0], out double x) || !TryFinite(values[1], out double y) ||
                !TryFinite(values[2], out double width) || !TryFinite(values[3], out double height) ||
                !float.IsFinite((float)x) || !float.IsFinite((float)y) || !float.IsFinite((float)width) ||
                !float.IsFinite((float)height) || width <= 0 || height <= 0 || !double.IsFinite(width / height) || width / height <= 0)
                throw new InvalidDataException("The SVG viewBox must contain four finite values and positive dimensions.");

            ValidateRootDimensions(root);

            int pathCount = 0;
            foreach (XNode node in root.Nodes())
            {
                if (node is XComment) continue;
                if (node is XText text && string.IsNullOrWhiteSpace(text.Value)) continue;
                if (node is not XElement path || path.Name != SvgNamespace + "path")
                    throw new InvalidDataException("Only SVG path elements are supported in icon files.");
                ValidateAttributes(path, PathAttributes);
                if (path.Nodes().Any())
                    throw new InvalidDataException("SVG path elements cannot contain child content.");
                string data = (string?)path.Attribute("d") ?? "";
                if (string.IsNullOrWhiteSpace(data))
                    throw new InvalidDataException("Every SVG path requires path data.");
                using SKPath? parsed = SKPath.ParseSvgPathData(data);
                if (parsed is null)
                    throw new InvalidDataException("An SVG path contains invalid path data.");
                ValidatePathNumbers(path);
                pathCount++;
            }
            if (pathCount == 0) throw new InvalidDataException("The SVG must contain at least one path.");
            return (width, height);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception exception) when (exception is XmlException or ArgumentException or InvalidOperationException or OverflowException)
        {
            throw new InvalidDataException("The SVG document is malformed or unsupported.", exception);
        }
    }

    private static void ValidateAttributes(XElement element, HashSet<string> allowed)
    {
        foreach (XAttribute attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration) continue;
            if (attribute.Name.NamespaceName.Length != 0 || !allowed.Contains(attribute.Name.LocalName))
                throw new InvalidDataException($"SVG attribute '{attribute.Name}' is not supported for icons.");
            string name = attribute.Name.LocalName;
            if (name is "fill" or "stroke") ValidateInk(attribute.Value);
        }
    }

    private static void ValidatePathNumbers(XElement path)
    {
        foreach (string name in new[] { "stroke-width", "opacity" })
        {
            string? value = (string?)path.Attribute(name);
            if (value is not null && (!TryFinite(value, out double number) || number < 0 || name == "opacity" && number > 1))
                throw new InvalidDataException(name == "opacity"
                    ? "SVG opacity must be a finite number between zero and one."
                    : "SVG stroke-width must be a finite non-negative number.");
        }
        ValidateLineValue(path, "stroke-linecap", "butt", "round", "square");
        ValidateLineValue(path, "stroke-linejoin", "miter", "round", "bevel");
    }

    private static void ValidateRootDimensions(XElement root)
    {
        foreach (string name in new[] { "width", "height" })
        {
            string? value = (string?)root.Attribute(name);
            if (value is null) continue;
            if (value.EndsWith("px", StringComparison.Ordinal)) value = value[..^2];
            if (!TryFinite(value, out double number) || number <= 0 || !float.IsFinite((float)number))
                throw new InvalidDataException($"SVG {name} must be a finite positive pixel value.");
        }
    }

    private static void ValidateInk(string value)
    {
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase) || value.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) return;
        bool valid = value.StartsWith('#') && value.Length is 4 or 5 or 7 or 9 &&
            value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
        if (!valid) valid = Color.FromName(value).IsKnownColor;
        if (!valid) throw new InvalidDataException("SVG fill and stroke must be a solid colour, currentColor or none.");
    }

    private static void ValidateLineValue(XElement element, string name, params string[] allowed)
    {
        string? value = (string?)element.Attribute(name);
        if (value is not null && !allowed.Contains(value, StringComparer.Ordinal))
            throw new InvalidDataException($"SVG {name} has an unsupported value.");
    }

    private static bool TryFinite(string value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);

    private static (int Width, int Height) BoundOutputSize(int width, int height)
    {
        double scale = Math.Min(1, MaximumDimension / (double)Math.Max(width, height));
        return (Math.Clamp((int)Math.Floor(width * scale), 1, MaximumDimension),
            Math.Clamp((int)Math.Floor(height * scale), 1, MaximumDimension));
    }
}
