using System.Drawing;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Gubb.Styling;

namespace Gubb.Assets;

/// <summary>A bounded, self-contained static SVG used for control artwork.</summary>
/// <remarks>
/// Only SVG paths and solid, <c>currentColor</c> or <c>none</c> paint are supported.
/// Loading validates the paths. Drawing rasterises them at the requested physical size,
/// scaled down proportionally to at most 512 pixels per side. Complex paths or overlapping
/// fills can exceed the raster work limits at a larger size and cause an
/// <see cref="InvalidDataException"/> during painting.
/// The image caches the last successful raster for its size, foreground colour and tint setting.
/// </remarks>
public sealed class SvgImage : IconImage
{
    internal const int MaximumSourceBytes = 786_432;
    internal const int MaximumDimension = 512;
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

    private readonly SvgViewport _viewport;
    private readonly SvgPath[] _paths;
    private readonly object _cacheLock = new();
    private ResolvedImage? _lastResolved;

    private readonly record struct ResolvedKey(int Width, int Height, RgbaColor Foreground, bool Tint);
    private sealed record ResolvedImage(ResolvedKey Key, DecodedRasterImage Image);

    private SvgImage(SvgViewport viewport, SvgPath[] paths)
    {
        _viewport = viewport;
        _paths = paths;
    }

    internal override double AspectRatio => _viewport.Width / _viewport.Height;

    /// <summary>Loads one bounded, self-contained static SVG from the stream's current position without taking ownership of it.</summary>
    /// <param name="source">A readable stream positioned at the SVG document.</param>
    /// <returns>The validated SVG image, rasterised when requested by a renderer.</returns>
    /// <remarks>Raster work limits apply when the image is drawn. See <see cref="SvgImage"/>.</remarks>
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
    /// <remarks>Raster work limits apply when the image is drawn. See <see cref="SvgImage"/>.</remarks>
    /// <exception cref="InvalidDataException">The input is empty, exceeds 786432 bytes, is malformed or uses unsupported SVG content.</exception>
    public static SvgImage LoadSvg(ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty || source.Length > MaximumSourceBytes)
            throw new InvalidDataException("The SVG source must contain between 1 and 786432 bytes.");
        (SvgViewport viewport, SvgPath[] paths) = ParseSource(source.ToArray());
        return new SvgImage(viewport, paths);
    }

    internal override DecodedRasterImage Resolve(int pixelWidth, int pixelHeight,
        RgbaColor foreground, bool tintWithCurrentColor)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(pixelWidth), "SVG output dimensions must be positive.");
        (int width, int height) = BoundOutputSize(pixelWidth, pixelHeight);
        var key = new ResolvedKey(width, height, foreground, tintWithCurrentColor);
        lock (_cacheLock)
            if (_lastResolved is { } cached && cached.Key == key) return cached.Image;

        DecodedRasterImage resolved = SvgRasterizer.Render(
            _viewport, _paths, width, height, foreground, tintWithCurrentColor);
        lock (_cacheLock)
        {
            if (_lastResolved is { } cached && cached.Key == key) return cached.Image;
            _lastResolved = new ResolvedImage(key, resolved);
            return resolved;
        }
    }

    private static (SvgViewport Viewport, SvgPath[] Paths) ParseSource(byte[] source)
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
            foreach (XNode node in document.Nodes())
                if (node is XProcessingInstruction or XDocumentType)
                    throw new InvalidDataException("SVG processing instructions and document types are not supported.");

            string viewBox = (string?)root.Attribute("viewBox") ??
                throw new InvalidDataException("The SVG requires a viewBox.");
            string[] values = viewBox.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
            if (values.Length != 4 || !TryFinite(values[0], out double x) || !TryFinite(values[1], out double y) ||
                !TryFinite(values[2], out double width) || !TryFinite(values[3], out double height) ||
                width <= 0 || height <= 0 || !double.IsFinite(width / height) || width / height <= 0)
                throw new InvalidDataException("The SVG viewBox must contain four finite values and positive dimensions.");

            (double? viewportWidth, double? viewportHeight) = ReadRootDimensions(root);
            var rootFill = root.Attribute("fill") is { } rootFillAttribute
                ? ParsePaint(rootFillAttribute.Value)
                : new SvgPaint(false, 0, 0, 0, 255);
            SvgPaint? rootStroke = root.Attribute("stroke") is { } rootStrokeAttribute
                ? ParsePaint(rootStrokeAttribute.Value)
                : null;
            double rootStrokeWidth = ReadOptionalNumber(root, "stroke-width") ?? 1;
            SvgLineCap rootCap = ReadLineCap(root, SvgLineCap.Butt);
            SvgLineJoin rootJoin = ReadLineJoin(root, SvgLineJoin.Miter);

            var paths = new List<SvgPath>();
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
                SvgPathCommand[] commands = SvgPathParser.Parse(data);
                SvgPaint? fill = path.Attribute("fill") is { } fillAttribute
                    ? ParsePaint(fillAttribute.Value)
                    : rootFill;
                SvgPaint? stroke = path.Attribute("stroke") is { } strokeAttribute
                    ? ParsePaint(strokeAttribute.Value)
                    : rootStroke;
                double strokeWidth = ReadOptionalNumber(path, "stroke-width") ?? rootStrokeWidth;
                SvgLineCap cap = ReadLineCap(path, rootCap);
                SvgLineJoin join = ReadLineJoin(path, rootJoin);
                double opacity = ReadOptionalNumber(path, "opacity") ?? 1;
                paths.Add(new SvgPath(commands, fill, stroke, strokeWidth, cap, join, opacity));
            }
            if (paths.Count == 0) throw new InvalidDataException("The SVG must contain at least one path.");
            return (new SvgViewport(x, y, width, height, viewportWidth, viewportHeight), paths.ToArray());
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
        }
    }

    private static (double? Width, double? Height) ReadRootDimensions(XElement root)
    {
        return (ReadRootDimension(root, "width"), ReadRootDimension(root, "height"));
    }

    private static double? ReadRootDimension(XElement root, string name)
    {
        string? value = (string?)root.Attribute(name);
        if (value is null)
            return null;

        if (value.EndsWith("px", StringComparison.Ordinal))
            value = value[..^2];

        if (!TryFinite(value, out double number) || number <= 0)
            throw new InvalidDataException($"SVG {name} must be a finite positive pixel value.");

        return number;
    }

    private static double? ReadOptionalNumber(XElement element, string name)
    {
        string? value = (string?)element.Attribute(name);
        if (value is null)
            return null;

        if (!TryFinite(value, out double number) || number < 0 || name == "opacity" && number > 1)
            throw new InvalidDataException(name == "opacity"
                ? "SVG opacity must be a finite number between zero and one."
                : "SVG stroke-width must be a finite non-negative number.");

        return number;
    }

    private static SvgLineCap ReadLineCap(XElement element, SvgLineCap fallback) =>
        ((string?)element.Attribute("stroke-linecap")) switch
        {
            null => fallback,
            "butt" => SvgLineCap.Butt,
            "round" => SvgLineCap.Round,
            "square" => SvgLineCap.Square,
            _ => throw new InvalidDataException("SVG stroke-linecap has an unsupported value.")
        };

    private static SvgLineJoin ReadLineJoin(XElement element, SvgLineJoin fallback) =>
        ((string?)element.Attribute("stroke-linejoin")) switch
        {
            null => fallback,
            "miter" => SvgLineJoin.Miter,
            "round" => SvgLineJoin.Round,
            "bevel" => SvgLineJoin.Bevel,
            _ => throw new InvalidDataException("SVG stroke-linejoin has an unsupported value.")
        };

    private static SvgPaint? ParsePaint(string value)
    {
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;

        if (value.Equals("currentColor", StringComparison.OrdinalIgnoreCase))
            return new SvgPaint(true, 0, 0, 0, 255);

        if (value.StartsWith('#'))
        {
            string hex = value[1..];
            if (hex.Length is not (3 or 4 or 6 or 8) ||
                hex.AsSpan().IndexOfAnyExcept("0123456789abcdefABCDEF") >= 0)
                throw new InvalidDataException("SVG fill and stroke must be a solid colour, currentColor or none.");

            if (hex.Length is 3 or 4)
            {
                byte red = ExpandNibble(hex[0]);
                byte green = ExpandNibble(hex[1]);
                byte blue = ExpandNibble(hex[2]);
                byte alpha = hex.Length == 4 ? ExpandNibble(hex[3]) : byte.MaxValue;
                return new SvgPaint(false, red, green, blue, alpha);
            }

            byte longRed = ParseByte(hex.AsSpan(0, 2));
            byte longGreen = ParseByte(hex.AsSpan(2, 2));
            byte longBlue = ParseByte(hex.AsSpan(4, 2));
            byte longAlpha = hex.Length == 8 ? ParseByte(hex.AsSpan(6, 2)) : byte.MaxValue;
            return new SvgPaint(false, longRed, longGreen, longBlue, longAlpha);
        }

        Color named = Color.FromName(value);
        if (!named.IsKnownColor)
            throw new InvalidDataException("SVG fill and stroke must be a solid colour, currentColor or none.");

        return new SvgPaint(false, named.R, named.G, named.B, named.A);
    }

    private static byte ExpandNibble(char character)
    {
        int value = character <= '9' ? character - '0' : char.ToUpperInvariant(character) - 'A' + 10;
        return (byte)(value * 17);
    }

    private static byte ParseByte(ReadOnlySpan<char> value)
    {
        if (!byte.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte result))
            throw new InvalidDataException("SVG fill and stroke must be a solid colour, currentColor or none.");

        return result;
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
