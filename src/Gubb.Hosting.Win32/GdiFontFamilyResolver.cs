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

    internal string? Resolve(nint deviceContext, string? requestedFamily, object? requestIdentity)
    {
        if (requestedFamily is null) return null;

        bool hasExplicitIdentity = requestIdentity is not null && requestIdentity is not string;
        object identity = requestIdentity ?? requestedFamily;
        if (_resolutions.TryGetValue(identity, out Resolution? cached)) return cached.Family;

        (string? resolvedFamily, bool success) = ResolveFamily(deviceContext, requestedFamily);
        _resolutions.Add(identity, new Resolution(resolvedFamily));
        bool allFamiliesFailed = !success;
        if (allFamiliesFailed)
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

        return resolvedFamily;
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
            if (family.Equals("monospace", StringComparison.OrdinalIgnoreCase))
            {
                if (IsAvailable(deviceContext, "Consolas")) return ("Consolas", true);
                if (IsAvailable(deviceContext, "Courier New")) return ("Courier New", true);
            }
            else if (IsAvailable(deviceContext, family)) return (family, true);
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

    private static bool IsAvailable(nint deviceContext, string family)
    {
        if (family.Length is 0 or > 31 || family.Contains('\0') || !IsValidUtf16(family)) return false;

        var query = new NativeMethods.LogFont
        {
            FaceName = family,
            CharacterSet = 1,
            PitchAndFamily = 0
        };
        bool found = false;
        Exception? callbackFailure = null;
        NativeMethods.EnumFontFamExProc callback = (ref NativeMethods.LogFont actual, nint textMetric, uint fontType, nint parameter) =>
        {
            try
            {
                if (string.Equals(actual.FaceName, family, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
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
        return found;
    }

    private sealed record Resolution(string? Family);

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
