using Gubb.Html;

namespace Gubb.Compilation;

/// <summary>Resolves compiler-reported source references under a form project root.</summary>
public static class FormCompilerInputs
{
    /// <summary>Returns an existing input path after checking project-root containment and reparse points.</summary>
    public static string ResolveInputPath(string projectRoot, string containingFile, string relativeReference)
        => ResolveInputPaths(projectRoot, containingFile, relativeReference).TargetPath;

    internal static (string ContainingPath, string TargetPath) ResolveInputPaths(
        string projectRoot, string containingFile, string relativeReference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(containingFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeReference);

        string root = Path.GetFullPath(projectRoot);
        string containingReference = containingFile.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        string containingPath = Path.IsPathRooted(containingFile)
            ? containingFile
            : Path.Combine(root, containingReference);
        string validatedContainingFile = RelativeCssSource.ValidateProjectRootAndHtml(root, containingPath);
        string parent = Path.GetDirectoryName(validatedContainingFile)!;
        string reference = relativeReference.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        bool hasWindowsDrivePrefix = reference.Length >= 2 && char.IsAsciiLetter(reference[0]) && reference[1] == ':';
        if (Path.IsPathRooted(reference) || Path.GetPathRoot(reference) is { Length: > 0 } || hasWindowsDrivePrefix)
            throw new InvalidDataException($"Form compiler input '{relativeReference}' must be relative to its containing file.");
        string candidate = Path.Combine(parent, reference);
        string targetPath = RelativeCssSource.ValidateProjectRootAndHtml(root, candidate);
        return (validatedContainingFile, targetPath);
    }
}
