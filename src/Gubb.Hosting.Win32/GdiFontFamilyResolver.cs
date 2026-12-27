using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using Gubb.Platform.Win32;
using Gubb.Styling;

namespace Gubb.Hosting.Win32;

internal sealed class GdiFontFamilyResolver
{
    private const int MaximumReportedFallbacks = 32;
    private readonly ConditionalWeakTable<object, Resolution> _resolutions = new();
    private readonly HashSet<string> _reportedFallbacks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AvailableFontFaces> _availableFaces = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<string> EnumerateRepresentableFamilies(nint deviceContext)
    {
        var families = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var query = new NativeMethods.LogFont { FaceName = string.Empty, CharacterSet = 1 };
        Exception? callbackFailure = null;
        NativeMethods.EnumFontFamExProc callback = (ref NativeMethods.LogFont actual, nint textMetric, uint fontType, nint parameter) =>
        {
            try
            {
                string name = actual.FaceName.Trim();
                if (IsRepresentableSingleFamily(name)) families.Add(name);
                return 1;
            }
            catch (Exception error)
            {
                callbackFailure = error;
                return 0;
            }
        };
        NativeMethods.EnumFontFamiliesExW(deviceContext, ref query, callback, 0, 0);
        GC.KeepAlive(callback);
        if (callbackFailure is not null)
            throw new InvalidOperationException("Font-family enumeration failed inside its callback.", callbackFailure);
        return Array.AsReadOnly(families.ToArray());
    }

    internal bool IsFamilyAvailable(nint deviceContext, string family) => IsAvailable(deviceContext, family);

    internal string? ResolveRepresentableFamily(nint deviceContext, string requestedFamily)
    {
        string? actualFamily = FindAvailableFamily(deviceContext, requestedFamily);
        return actualFamily is not null && IsRepresentableSingleFamily(actualFamily) ? actualFamily : null;
    }

    internal static bool IsRepresentableSingleFamily(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or '-' or '_')))
            return false;
        string quoted = $"\"{name}\"";
        try
        {
            string[] parsed = FontFamilyList.Parse(quoted);
            if (parsed.Length != 1 || !string.Equals(parsed[0], name, StringComparison.Ordinal)) return false;
        }
        catch (FormatException) { return false; }
        return !IsGenericFamily(name);
    }

    private static bool IsGenericFamily(string name) => name.Equals("serif", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("sans-serif", StringComparison.OrdinalIgnoreCase) || name.Equals("monospace", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("cursive", StringComparison.OrdinalIgnoreCase) || name.Equals("fantasy", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("system-ui", StringComparison.OrdinalIgnoreCase) || name.Equals("ui-serif", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ui-sans-serif", StringComparison.OrdinalIgnoreCase) || name.Equals("ui-monospace", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ui-rounded", StringComparison.OrdinalIgnoreCase) || name.Equals("math", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("emoji", StringComparison.OrdinalIgnoreCase) || name.Equals("fangsong", StringComparison.OrdinalIgnoreCase);

    internal string? Resolve(nint deviceContext, string? requestedFamily, object? requestIdentity)
    {
        if (requestedFamily is null) return null;

        bool hasExplicitIdentity = requestIdentity is not null && requestIdentity is not string;
        object identity = requestIdentity ?? requestedFamily;
        if (_resolutions.TryGetValue(identity, out Resolution? cached)) return cached.Family;

        (string? resolvedFamily, bool success) = ResolveFamily(deviceContext, requestedFamily);
        _resolutions.Add(identity, new Resolution(resolvedFamily));
        if (!success) ReportFallback(requestedFamily, hasExplicitIdentity);
        return resolvedFamily;
    }

    private void ReportFallback(string requestedFamily, bool hasExplicitIdentity)
    {
        if (hasExplicitIdentity)
            Console.Error.WriteLine($"Gubb could not use requested font family '{Describe(requestedFamily)}'; drawing with the system UI font.");
        else if (_reportedFallbacks.Count < MaximumReportedFallbacks)
        {
            string description = Describe(requestedFamily);
            if (RememberFallback(description))
                Console.Error.WriteLine($"Gubb could not use requested font family '{description}'; drawing with the system UI font.");
        }
    }

    internal ResolvedFontFace ResolveFace(nint deviceContext, string? requestedFamily, FontWeight requestedWeight,
        object? requestIdentity, string defaultFamily)
    {
        string? resolvedFamily = Resolve(deviceContext, requestedFamily, requestIdentity);
        resolvedFamily ??= defaultFamily;
        return ResolveWeight(deviceContext, resolvedFamily, requestedWeight);
    }

    internal ResolvedFontFace ResolveWeight(nint deviceContext, string family, FontWeight requestedWeight)
    {
        AvailableFontFaces available = GetAvailableFaces(deviceContext, family);
        FontWeight selectedWeight = requestedWeight.Match(available.Weights);
        return available.Faces[Array.IndexOf(available.Weights, selectedWeight)];
    }

    private AvailableFontFaces GetAvailableFaces(nint deviceContext, string family)
    {
        if (_availableFaces.TryGetValue(family, out AvailableFontFaces? cached)) return cached;

        var faces = new Dictionary<double, ResolvedFontFace>();
        var query = new NativeMethods.LogFont { FaceName = family, CharacterSet = 1 };
        Exception? callbackFailure = null;
        NativeMethods.EnumFontFamExProc callback = (ref NativeMethods.LogFont actual, nint textMetric, uint fontType, nint parameter) =>
        {
            try
            {
                if (string.Equals(actual.FaceName.Trim(), family, StringComparison.OrdinalIgnoreCase) &&
                    actual.Weight is >= 1 and <= 1000)
                    faces.TryAdd(actual.Weight, new ResolvedFontFace(family, new FontWeight(actual.Weight)));
                return 1;
            }
            catch (Exception error)
            {
                callbackFailure = error;
                return 0;
            }
        };
        NativeMethods.EnumFontFamiliesExW(deviceContext, ref query, callback, 0, 0);
        GC.KeepAlive(callback);
        if (callbackFailure is not null)
            throw new InvalidOperationException("Font-weight enumeration failed inside its callback.", callbackFailure);

        if (family.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase))
        {
            AddNamedFace(deviceContext, faces, "Segoe UI Light", 300);
            AddNamedFace(deviceContext, faces, "Segoe UI Semilight", 350);
            AddNamedFace(deviceContext, faces, "Segoe UI Semibold", 600);
            AddNamedFace(deviceContext, faces, "Segoe UI Black", 900);
        }

        ResolvedFontFace[] resultFaces = faces.Values.OrderBy(face => face.Weight.Value).ToArray();
        if (resultFaces.Length == 0)
            throw new NotSupportedException($"GDI did not report a static weight for the available font family '{family}'.");
        var result = new AvailableFontFaces(resultFaces, resultFaces.Select(face => face.Weight).ToArray());
        _availableFaces.Add(family, result);
        return result;
    }

    private static void AddNamedFace(nint deviceContext, Dictionary<double, ResolvedFontFace> faces, string family, double weight)
    {
        string? actualFamily = FindAvailableFamily(deviceContext, family);
        if (actualFamily is not null)
            faces[weight] = new ResolvedFontFace(actualFamily, new FontWeight(weight));
    }

    private static (string? Family, bool Success) ResolveFamily(nint deviceContext, string requestedFamily)
    {
        string[] families;
        try { families = FontFamilyList.Parse(requestedFamily); }
        catch (FormatException)
        {
            // GDI accepts literal face names outside the CSS list grammar.
            bool available = IsAvailable(deviceContext, requestedFamily);
            return (available ? requestedFamily : null, available);
        }

        foreach (string family in families)
        {
            if (family.Equals("sans-serif", StringComparison.OrdinalIgnoreCase)) return (null, true);
            bool monospaceFallback = family.Equals("monospace", StringComparison.OrdinalIgnoreCase) ||
                (families.Length == 1 && family.Equals("JetBrains Mono", StringComparison.OrdinalIgnoreCase));
            if (!family.Equals("monospace", StringComparison.OrdinalIgnoreCase) && IsAvailable(deviceContext, family))
                return (family, true);
            if (monospaceFallback)
            {
                if (IsAvailable(deviceContext, "Consolas")) return ("Consolas", true);
                if (IsAvailable(deviceContext, "Courier New")) return ("Courier New", true);
            }
        }
        return (null, false);
    }

    private bool RememberFallback(string description)
    {
        if (_reportedFallbacks.Contains(description)) return false;
        if (_reportedFallbacks.Count >= MaximumReportedFallbacks) return false;
        _reportedFallbacks.Add(description);
        return true;
    }

    private static bool IsAvailable(nint deviceContext, string family) => FindAvailableFamily(deviceContext, family) is not null;

    private static string? FindAvailableFamily(nint deviceContext, string family)
    {
        if (family.Length is 0 or > 31 || family.Contains('\0') || !IsValidUtf16(family)) return null;

        var query = new NativeMethods.LogFont
        {
            FaceName = family,
            CharacterSet = 1,
            PitchAndFamily = 0
        };
        string? actualFamily = null;
        Exception? callbackFailure = null;
        NativeMethods.EnumFontFamExProc callback = (ref NativeMethods.LogFont actual, nint textMetric, uint fontType, nint parameter) =>
        {
            try
            {
                if (string.Equals(actual.FaceName, family, StringComparison.OrdinalIgnoreCase))
                {
                    actualFamily = actual.FaceName.Trim();
                    return 0;
                }
                return 1;
            }
            catch (Exception error)
            {
                callbackFailure = error;
                return 0;
            }
        };
        NativeMethods.EnumFontFamiliesExW(deviceContext, ref query, callback, 0, 0);
        GC.KeepAlive(callback);
        if (callbackFailure is not null)
            throw new InvalidOperationException("Font-family enumeration failed inside its callback.", callbackFailure);
        return actualFamily;
    }

    private sealed record Resolution(string? Family);
    private sealed record AvailableFontFaces(ResolvedFontFace[] Faces, FontWeight[] Weights);

    private static bool IsValidUtf16(string value)
    {
        ReadOnlySpan<char> remaining = value.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out int consumed) != OperationStatus.Done) return false;
            remaining = remaining[consumed..];
        }
        return true;
    }

    private static string Describe(string family)
    {
        if (family.Length == 0) return "<empty>";
        var result = new StringBuilder(Math.Min(family.Length, 80));
        foreach (char character in family)
        {
            if (result.Length >= 80) break;
            if (char.IsControl(character) || char.IsSurrogate(character))
                result.Append("\\u").Append(((int)character).ToString("X4"));
            else
                result.Append(character);
        }
        if (family.Length > 80) result.Append("…");
        return result.ToString();
    }
}

internal readonly record struct ResolvedFontFace(string Family, FontWeight Weight);
