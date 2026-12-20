using Gubb.Compilation;
using Gubb.Html;

namespace Gubb.Compilation;

/// <summary>Reads validated PNG inputs for a form compiler under its project root.</summary>
public sealed class FormImageReader
{
    private readonly string _projectRoot;
    private readonly RelativeCssSource _inputs;

    /// <summary>Creates a reader for a primary form file inside the project root.</summary>
    public FormImageReader(string projectRoot, string primaryFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryFile);

        _projectRoot = Path.GetFullPath(projectRoot);
        string primaryReference = primaryFile.Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        string primaryPath = Path.IsPathRooted(primaryFile)
            ? primaryFile
            : Path.Combine(_projectRoot, primaryReference);
        string validatedPrimaryPath = RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, primaryPath);
        RejectUnreportablePath(validatedPrimaryPath, primaryFile);
        _inputs = new RelativeCssSource(validatedPrimaryPath, string.Empty, null, false, _projectRoot,
            new CssCatalogueFileReader(totalLimitMessage: RelativeCssSource.InputByteLimitMessage),
            captureProvenance: false);
    }

    /// <summary>Reads a referenced PNG and returns its project-relative input path and compiled property.</summary>
    public (string Input, CompiledPropertyValue Property) ReadPng(string containingFile, string relativeReference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containingFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeReference);

        RejectUnreportableContainingPath(containingFile);
        string normalizedReference = relativeReference.Replace('\\', '/');
        if (!Path.GetExtension(normalizedReference).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Image input '{relativeReference}' is not a PNG.");
        (string validatedContainingPath, string validatedPath) =
            FormCompilerInputs.ResolveInputPaths(_projectRoot, containingFile, normalizedReference);
        RejectUnreportablePath(validatedPath, relativeReference);
        if (!Path.GetExtension(validatedPath).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Image input '{relativeReference}' is not a PNG.");

        RelativeImageInput image = _inputs.ReadImageReference(validatedContainingPath, normalizedReference);
        StringComparison pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (image.Format != RelativeImageFormat.Png || !string.Equals(image.Path, validatedPath, pathComparison))
            throw new InvalidDataException($"Image input '{relativeReference}' did not resolve to its validated PNG path.");

        string input = Path.GetRelativePath(_projectRoot, validatedPath).Replace('\\', '/');
        return (input, new CompiledPropertyValue("png-base64", CompiledValue.From(image.Payload)));
    }

    private void RejectUnreportablePath(string path, string requested)
    {
        if (!OperatingSystem.IsWindows() && Path.GetRelativePath(_projectRoot, path).Contains('\\'))
            throw new InvalidDataException($"Image input '{requested}' contains a backslash path component that cannot be reported as a project-relative input.");
    }

    private void RejectUnreportableContainingPath(string containingFile)
    {
        if (OperatingSystem.IsWindows() || !Path.IsPathRooted(containingFile)) return;

        string relative = Path.GetRelativePath(_projectRoot, Path.GetFullPath(containingFile));
        if (relative.Contains('\\'))
            throw new InvalidDataException($"Containing file '{containingFile}' contains a backslash path component that cannot be represented as a project-relative input.");
    }
}
