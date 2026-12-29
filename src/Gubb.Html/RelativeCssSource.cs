using System.Collections.ObjectModel;
using System.Text;
using Gubb.Compilation;

namespace Gubb.Html;

internal sealed record RelativeCssDraft(string Text, bool HasUtf8Bom);

internal sealed record RelativeCssInput(string Identity, string Path, string Text, byte[]? BaselineSha256,
    bool IsValidUtf8, bool HasUtf8Bom, bool IsSuppliedDraft);
internal sealed record RelativeFragmentInput(string Identity, string Path, string Text, string Role);
internal sealed record RelativeHtmlPartialInput(string Identity, string Path, string Text);
internal enum RelativeImageFormat { Png, Svg }
internal sealed record RelativeImageInput(string Identity, string Path, string Payload, int SourceByteCount, RelativeImageFormat Format);

internal sealed class RelativeCssSource
{
    internal const string InputByteLimitMessage = "HTML and relative CSS inputs exceed the 4 MiB total input limit.";
    private const int MaximumCssInputs = 32;
    private const int MaximumFragments = 32;
    private const int MaximumSourceCharacters = HtmlUiCompiler.MaximumSourceCharacters;
    private const int MaximumTotalCharacters = 1_024_000;

    private readonly string _rootPath;
    private readonly string? _projectRoot;
    private readonly Dictionary<string, RelativeCssInput> _byIdentity;
    private readonly IReadOnlyDictionary<string, RelativeCssDraft> _drafts;
    private readonly bool _requireDrafts;
    private readonly List<RelativeCssInput> _inputs = [];
    private readonly ReadOnlyCollection<RelativeCssInput> _inputView;
    private readonly Dictionary<string, RelativeFragmentInput> _fragmentsByIdentity;
    private List<RelativeFragmentInput>? _fragments;
    private readonly Dictionary<string, RelativeImageInput> _imageByIdentity;
    private readonly List<RelativeImageInput> _images = [];
    private readonly ReadOnlyCollection<RelativeImageInput> _imageView;
    private readonly CssCatalogueFileReader _reader;
    private readonly bool _captureProvenance;
    private long _totalCharacters;

    internal RelativeCssSource(string htmlPath, string source, IReadOnlyDictionary<string, RelativeCssDraft>? resolvedCssDrafts,
        bool requireResolvedCssDrafts, string? projectRoot = null, CssCatalogueFileReader? reader = null, bool captureProvenance = true)
    {
        ArgumentNullException.ThrowIfNull(htmlPath);
        ArgumentNullException.ThrowIfNull(source);
        HtmlPath = CssCatalogueFileReader.ResolveCssPath(htmlPath);
        if (source.Length > MaximumSourceCharacters)
            throw new HtmlCompilationException(HtmlPath, 1, 1, "Source exceeds 256,000 characters.");
        _rootPath = Path.GetDirectoryName(HtmlPath) ?? throw new ArgumentException("HTML path must have a parent directory.", nameof(htmlPath));
        if (projectRoot is not null)
        {
            _projectRoot = Path.TrimEndingDirectorySeparator(CssCatalogueFileReader.ResolveCssPath(projectRoot));
            ValidateProjectRootAndHtml(_projectRoot, HtmlPath);
        }
        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var drafts = new Dictionary<string, RelativeCssDraft>(pathComparer);
        if (resolvedCssDrafts is not null)
        {
            foreach (var pair in resolvedCssDrafts.ToArray())
            {
                if (pair.Key is null || pair.Value is null) throw new ArgumentException("Resolved CSS drafts cannot contain null paths or drafts.", nameof(resolvedCssDrafts));
                string path = CssCatalogueFileReader.ResolveCssPath(pair.Key);
                if (!drafts.TryAdd(path, pair.Value)) throw new ArgumentException($"Duplicate resolved CSS draft path '{path}'.", nameof(resolvedCssDrafts));
            }
        }
        _drafts = drafts;
        _requireDrafts = requireResolvedCssDrafts;
        _totalCharacters = source.Length;
        _reader = reader ?? new CssCatalogueFileReader(Encoding.UTF8.GetByteCount(source), InputByteLimitMessage);
        _captureProvenance = captureProvenance;
        _byIdentity = new Dictionary<string, RelativeCssInput>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _fragmentsByIdentity = new Dictionary<string, RelativeFragmentInput>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _imageByIdentity = new Dictionary<string, RelativeImageInput>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _inputView = _inputs.AsReadOnly();
        _imageView = _images.AsReadOnly();
    }

    internal string HtmlPath { get; }
    internal bool ProjectRootMode => _projectRoot is not null;

    internal IReadOnlyList<RelativeCssInput> Inputs => _inputView;
    internal IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials => Array.AsReadOnly((_fragments ?? [])
        .Where(fragment => fragment.Role == "HTML partial")
        .Select(fragment => new RelativeHtmlPartialInput(fragment.Identity, fragment.Path, fragment.Text)).ToArray());
    internal IReadOnlyList<RelativeFragmentInput> XamlFragments => Array.AsReadOnly((_fragments ?? [])
        .Where(fragment => fragment.Role == "XAML fragment").ToArray());
    internal IReadOnlyList<RelativeImageInput> Images => _imageView;

    internal bool WrapperDefinition { get; init; }

    internal RelativeImageInput ReadImageReference(string containingFile, string requested)
    {
        if (WrapperDefinition)
            throw new InvalidDataException("A wrapper cannot load an external image. Use a self-contained style.");

        if (_projectRoot is null) throw new InvalidDataException("Relative image sources require an explicit project root.");
        string path = ResolveProjectReference(containingFile, requested, "image input");
        if (!IsContained(_projectRoot, path)) throw new InvalidDataException($"Image input '{requested}' escapes the project root.");
        if (_imageByIdentity.TryGetValue(path, out RelativeImageInput? cached)) return cached;
        RejectProjectDependency(path, requested, allowMissingFinalSegment: false, role: "image input");
        if (string.Equals(path, HtmlPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException($"Image input '{requested}' resolves to the HTML file.");

        RelativeImageFormat format = Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase)
            ? RelativeImageFormat.Svg : RelativeImageFormat.Png;
        ArraySegment<byte> bytes = _reader.ReadBinary(path, $"Image input '{requested}'",
            format == RelativeImageFormat.Png ? CanonicalPngPayload.MaximumDecodedBytes : CanonicalSvgPayload.MaximumDecodedBytes);
        string payload = Convert.ToBase64String(bytes.Array!, bytes.Offset, bytes.Count);
        try
        {
            if (format == RelativeImageFormat.Png)
            {
                if (!CanonicalPngPayload.IsValid(payload))
                    throw new InvalidDataException("The image is not a canonical PNG within the supported size.");
                _ = CanonicalPngPayload.DecodeImage(payload);
            }
            else
            {
                _ = Gubb.Assets.SvgImage.LoadSvg(bytes.AsSpan());
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { throw new InvalidDataException($"Image input '{requested}' is not supported: {error.Message}", error); }

        var input = new RelativeImageInput(path, path, payload, bytes.Count, format);
        _imageByIdentity.Add(path, input);
        _images.Add(input);
        return input;
    }

    internal static string ValidateProjectRootAndHtml(string projectRoot, string htmlPath)
        => ValidateProjectRootPath(projectRoot, htmlPath, allowMissingFinalFile: false);

    internal static string ValidateProjectRootDestination(string projectRoot, string destinationPath)
        => ValidateProjectRootPath(projectRoot, destinationPath, allowMissingFinalFile: true);

    private static string ValidateProjectRootPath(string projectRoot, string path, bool allowMissingFinalFile)
    {
        string root = Path.TrimEndingDirectorySeparator(CssCatalogueFileReader.ResolveCssPath(projectRoot));
        FileAttributes rootAttributes = File.GetAttributes(root);
        if ((rootAttributes & FileAttributes.Directory) == 0) throw new InvalidDataException($"Project root '{root}' is not a directory.");
        if ((rootAttributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException($"Project root '{root}' is a symbolic link or reparse point.");
        string role = allowMissingFinalFile ? "Save destination" : "HTML input";
        string spelling = Path.IsPathRooted(path) ? path : Path.Combine(Environment.CurrentDirectory, path);
        string volume = Path.GetPathRoot(spelling) ?? throw new IOException(allowMissingFinalFile ? "Save destination path has no root." : "HTML path has no root.");
        string current = volume;
        string[] segments = spelling[volume.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i] == ".") continue;
            if (segments[i] == "..")
            {
                if (IsWithinOrEqual(root, current))
                {
                    RejectProjectPathReparse(current, path, role);
                    if (string.Equals(current, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                        throw new InvalidDataException($"{role} escapes the project root.");
                }
                current = Path.GetDirectoryName(current) ?? throw new IOException("HTML path has no parent directory.");
            }
            else current = Path.Combine(current, segments[i]);
            if (IsWithinOrEqual(root, current))
            {
                RejectProjectPathComponent(current, path, role, requireDirectory: i < segments.Length - 1,
                    allowMissingFinalFile: true);
            }
        }
        string fullPath = CssCatalogueFileReader.ResolveCssPath(current);
        if (!IsContained(root, fullPath)) throw new InvalidDataException($"{role} escapes the project root.");
        RejectProjectPathComponents(root, fullPath, path, allowMissingFinalFile, role);
        return fullPath;
    }

    private static bool IsWithinOrEqual(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return relative == "." || relative != ".." && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, comparison) && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, comparison);
    }

    private static bool IsContained(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative != "." && relative != ".." && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static void RejectProjectPathComponents(string root, string path, string requestedPath,
        bool allowMissingFinalFile, string role)
    {
        string current = root;
        string[] segments = Path.GetRelativePath(root, path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            RejectProjectPathComponent(current, requestedPath, role,
                requireDirectory: i < segments.Length - 1, allowMissingFinalFile);
        }
    }

    private static void RejectProjectPathReparse(string path, string requestedPath, string role)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"{role} '{requestedPath}' traverses a symbolic link or reparse point at '{path}'.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static void RejectProjectPathComponent(string path, string requestedPath, string role,
        bool requireDirectory, bool allowMissingFinalFile)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) when (allowMissingFinalFile && !requireDirectory) { return; }
        catch (FileNotFoundException) when (role == "HTML input") { throw; }
        catch (DirectoryNotFoundException) when (role == "HTML input") { throw; }
        catch (FileNotFoundException) { throw MissingProjectPathComponent(requestedPath, path, role); }
        catch (DirectoryNotFoundException) { throw MissingProjectPathComponent(requestedPath, path, role); }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"{role} '{requestedPath}' traverses a symbolic link or reparse point at '{path}'.");
        if (requireDirectory && (attributes & FileAttributes.Directory) == 0)
            throw new InvalidDataException($"{role} '{requestedPath}' has a non-directory path component '{path}'.");
        if (!requireDirectory && (attributes & FileAttributes.Directory) != 0)
            throw new InvalidDataException($"{role} '{requestedPath}' is a directory.");
    }

    private static InvalidDataException MissingProjectPathComponent(string requestedPath, string componentPath, string role) =>
        new($"{role} '{requestedPath}' has a missing non-directory path component '{componentPath}'.");

    internal RelativeCssInput Read(string identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (_byIdentity.TryGetValue(identity, out RelativeCssInput? cached)) return cached;
        if (_inputs.Count >= MaximumCssInputs) throw new InvalidDataException("CSS catalogue exceeds 32 entries.");

        string path = ResolveIdentity(identity);
        bool supplied = _drafts.TryGetValue(path, out RelativeCssDraft? draft);
        RejectPathComponents(path, identity, allowMissingFinalSegment: _requireDrafts && supplied);
        if (_requireDrafts && !supplied)
            throw new InvalidDataException($"CSS input '{identity}' is not present in the frozen draft snapshot.");
        return ReadResolved(identity, path, identity, supplied, draft);
    }

    internal RelativeCssInput ReadReference(string containingFile, string requested)
    {
        if (_projectRoot is null) return Read(requested);
        string path = ResolveProjectReference(containingFile, requested, "CSS input");
        if (!IsContained(_projectRoot, path)) throw new InvalidDataException($"CSS input '{requested}' escapes the project root.");
        string identity = path;
        if (_byIdentity.TryGetValue(identity, out RelativeCssInput? cached)) return cached;
        if (_inputs.Count >= MaximumCssInputs) throw new InvalidDataException("CSS catalogue exceeds 32 entries.");
        bool supplied = _drafts.TryGetValue(path, out RelativeCssDraft? draft);
        RejectProjectDependency(path, requested, allowMissingFinalSegment: _requireDrafts && supplied, role: "CSS input");
        if (string.Equals(path, HtmlPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException($"CSS input '{requested}' resolves to the HTML file.");
        if (_requireDrafts && !supplied)
            throw new InvalidDataException($"CSS input '{requested}' is not present in the frozen draft snapshot.");
        return ReadResolved(identity, path, requested, supplied, draft);
    }

    internal RelativeHtmlPartialInput ReadHtmlPartialReference(string containingFile, string requested)
    {
        RelativeFragmentInput input = ReadFragmentReference(containingFile, requested, "HTML partial");
        return new(input.Identity, input.Path, input.Text);
    }

    internal RelativeFragmentInput ReadXamlFragmentReference(string containingFile, string requested)
        => ReadFragmentReference(containingFile, requested, "XAML fragment");

    private RelativeFragmentInput ReadFragmentReference(string containingFile, string requested, string role)
    {
        if (_projectRoot is null) throw new InvalidDataException($"{role}s require an explicit project root.");
        string path = ResolveProjectReference(containingFile, requested, role);
        if (_fragmentsByIdentity.TryGetValue(path, out RelativeFragmentInput? cached)) return cached;
        if ((_fragments?.Count ?? 0) >= MaximumFragments)
            throw new InvalidDataException(role == "HTML partial" ? "HTML partials exceed 32 distinct files." : "XAML fragments exceed 32 distinct files.");
        RejectProjectDependency(path, requested, allowMissingFinalSegment: false, role);
        StringComparison pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(path, HtmlPath, pathComparison))
            throw new InvalidDataException(role == "HTML partial"
                ? $"HTML partial '{requested}' resolves to the calling HTML file."
                : $"XAML fragment '{requested}' resolves to the calling XAML file.");
        if (string.Equals(path, containingFile, pathComparison))
            throw new InvalidDataException($"{role} '{requested}' resolves to its calling file.");
        string text = _reader.ReadStrictUtf8(path, $"{role} '{requested}'");
        if (text.Length > MaximumSourceCharacters) throw new InvalidDataException($"{role} '{requested}' exceeds 256,000 characters.");
        long totalCharacters = checked(_totalCharacters + text.Length);
        if (totalCharacters > MaximumTotalCharacters)
            throw new InvalidDataException(role == "HTML partial"
                ? $"HTML, CSS and HTML partial inputs exceed 1,024,000 characters at '{requested}'."
                : $"XAML, CSS and XAML fragment inputs exceed 1,024,000 characters at '{requested}'.");
        var input = new RelativeFragmentInput(path, path, text, role);
        _totalCharacters = totalCharacters;
        _fragmentsByIdentity.TryAdd(path, input);
        (_fragments ??= []).Add(input);
        return input;
    }

    private RelativeCssInput ReadResolved(string identity, string path, string requested, bool supplied, RelativeCssDraft? draft)
    {
        string label = $"CSS input '{requested}'";
        CssCatalogueFileReadResult? read = supplied ? _reader.ReadDraft(draft!, label)
            : _captureProvenance ? _reader.ReadWithProvenance(path, label) : null;
        string text = read?.Text ?? _reader.Read(path, label);
        if (text.Length > MaximumSourceCharacters) throw new InvalidDataException($"{label} exceeds 256,000 characters.");
        long totalCharacters = checked(_totalCharacters + text.Length);
        if (totalCharacters > MaximumTotalCharacters)
            throw new InvalidDataException($"HTML and CSS inputs exceed 1,024,000 characters at '{requested}'.");
        var input = new RelativeCssInput(identity, path, text, read?.Sha256, read?.IsValidUtf8 ?? false, read?.HasUtf8Bom ?? false, supplied);
        _totalCharacters = totalCharacters;
        _byIdentity.Add(identity, input);
        _inputs.Add(input);
        return input;
    }

    private string ResolveProjectReference(string containingFile, string requested, string role)
    {
        string current = Path.GetDirectoryName(containingFile) ?? throw new InvalidDataException($"{role} path has no parent directory.");
        string[] segments = requested.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i] == ".") continue;
            if (segments[i] == "..")
            {
                RejectExistingReparse(current, requested, role);
                current = Path.GetDirectoryName(current) ?? throw new InvalidDataException($"{role} '{requested}' escapes the project root.");
            }
            else
            {
                current = Path.Combine(current, segments[i]);
                RejectExistingComponent(current, requested, role, requireDirectory: i < segments.Length - 1);
            }
            if (!IsWithinOrEqual(_projectRoot!, current)) throw new InvalidDataException($"{role} '{requested}' escapes the project root.");
            if (i < segments.Length - 1) RejectExistingComponent(current, requested, role, requireDirectory: true);
        }
        string resolved = CssCatalogueFileReader.ResolveCssPath(current);
        if (!IsContained(_projectRoot!, resolved)) throw new InvalidDataException($"{role} '{requested}' escapes the project root.");
        return resolved;
    }

    private static void RejectExistingReparse(string path, string requested, string role)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"{role} '{requested}' traverses a symbolic link or reparse point.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static void RejectExistingComponent(string path, string requested, string role, bool requireDirectory)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) when (!requireDirectory) { return; }
        catch (DirectoryNotFoundException) when (!requireDirectory) { return; }
        catch (FileNotFoundException) { throw new InvalidDataException($"{role} '{requested}' has a missing non-directory path component."); }
        catch (DirectoryNotFoundException) { throw new InvalidDataException($"{role} '{requested}' has a missing non-directory path component."); }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"{role} '{requested}' traverses a symbolic link or reparse point.");
        if (requireDirectory && (attributes & FileAttributes.Directory) == 0)
            throw new InvalidDataException($"{role} '{requested}' has a non-directory path component.");
    }

    private void RejectProjectDependency(string path, string requested, bool allowMissingFinalSegment, string role)
    {
        string relative = Path.GetRelativePath(_projectRoot!, path);
        if (relative == "." || relative == ".." || Path.IsPathRooted(relative)) throw new InvalidDataException($"{role} '{requested}' escapes the project root.");
        string current = _projectRoot!;
        string[] segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) when (allowMissingFinalSegment && i == segments.Length - 1) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException($"{role} '{requested}' traverses a symbolic link or reparse point.");
            if (i < segments.Length - 1 && (attributes & FileAttributes.Directory) == 0) throw new InvalidDataException($"{role} '{requested}' has a non-directory path component.");
            if (i == segments.Length - 1 && (attributes & FileAttributes.Directory) != 0) throw new InvalidDataException($"{role} '{requested}' resolves to a directory.");
        }
    }

    private string ResolveIdentity(string identity)
    {
        if (OperatingSystem.IsWindows() && identity.Split('/').Any(segment => segment.EndsWith(".", StringComparison.Ordinal)))
            throw new InvalidDataException($"CSS identity '{identity}' contains a path segment ending in a dot, which Windows does not preserve.");

        string path = CssCatalogueFileReader.ResolveCssPath(Path.Combine(_rootPath, Path.Combine(identity.Split('/'))));
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string rootPrefix = _rootPath.EndsWith(Path.DirectorySeparatorChar) ? _rootPath : _rootPath + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootPrefix, comparison)) throw new InvalidDataException($"CSS input '{identity}' escapes the HTML directory.");
        if (string.Equals(path, HtmlPath, comparison)) throw new InvalidDataException($"CSS input '{identity}' resolves to the HTML file.");
        return path;
    }

    private void RejectPathComponents(string path, string identity, bool allowMissingFinalSegment)
    {
        FileAttributes rootAttributes = File.GetAttributes(_rootPath);
        if ((rootAttributes & FileAttributes.Directory) == 0)
            throw new InvalidDataException($"HTML directory for CSS input '{identity}' is not a directory.");
        if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"HTML directory for CSS input '{identity}' is a symbolic link or reparse point.");

        string relative = Path.GetRelativePath(_rootPath, path);
        string current = _rootPath;
        string[] segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) when (allowMissingFinalSegment && i == segments.Length - 1) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"CSS input '{identity}' traverses a symbolic link or reparse point.");
            if (i < segments.Length - 1 && (attributes & FileAttributes.Directory) == 0)
                throw new InvalidDataException($"CSS input '{identity}' has a non-directory path component.");
            if (i == segments.Length - 1 && (attributes & FileAttributes.Directory) != 0)
                throw new InvalidDataException($"CSS input '{identity}' resolves to a directory.");
        }
    }
}
