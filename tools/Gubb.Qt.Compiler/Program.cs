using System.Xml;
using Gubb.Compilation;
using Gubb.Html;
using Gubb.Qt;

if (!TryReadArguments(args, out string? inputPath, out string? outputPath, out string? projectRoot,
        out string? resultPath, out string? componentDeclarationsPath, out bool includeSourceMap, out string? usageError))
{
    Console.Error.WriteLine(usageError);
    return 2;
}

string file = Path.GetFullPath(inputPath!);
try
{
    using var input = File.OpenRead(file);
    GubbComponentDeclarations? componentDeclarations = null;
    if (componentDeclarationsPath is not null)
    {
        using FileStream declarations = File.OpenRead(componentDeclarationsPath);
        componentDeclarations = GubbComponentDeclarations.Read(declarations);
    }
    var (form, buildResult) = QtUiCompiler.CompileForBuild(input, file, projectRoot, includeSourceMap, componentDeclarations);
    if (buildResult.Bindings is not null && resultPath is null)
        throw new InvalidOperationException("This form declares bindings. Pass --project-root <absolute-root> and --build-result <new.json> so the build can generate its C# binding helper.");

    using (var output = new FileStream(outputPath!, FileMode.CreateNew, FileAccess.Write))
        CompiledUiCodec.Write(output, form);
    if (resultPath is not null)
    {
        using var resultOutput = new FileStream(resultPath, FileMode.CreateNew, FileAccess.Write);
        if (componentDeclarations is null) buildResult.Write(resultOutput, form);
        else buildResult.Write(resultOutput, form, componentDeclarations);
    }
    return 0;
}
catch (HtmlCompilationException error)
{
    Console.Error.WriteLine($"error GUBBQT001: {error.Message}");
    return 1;
}
catch (XmlException error)
{
    Console.Error.WriteLine($"{file}({Math.Max(1, error.LineNumber)},{Math.Max(1, error.LinePosition)}): error GUBBQT001: {error.Message}");
    return 1;
}
catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
{
    Console.Error.WriteLine($"{file}: error GUBBQT002: {error.Message}");
    return 1;
}

static bool TryReadArguments(string[] args, out string? input, out string? output,
    out string? root, out string? result, out string? componentDeclarationsPath, out bool sourceMap, out string? error)
{
    input = output = root = result = componentDeclarationsPath = error = null;
    sourceMap = true;
    if (args.Length < 3 || args[1] != "--output")
    {
        error = "Usage: dotnet Gubb.Qt.Compiler.dll <input.ui> --output <new.gubb> [--no-source-map] [--project-root <absolute-root> --build-result <new.json>] [--component-declarations <file.json>]";
        return false;
    }
    input = args[0];
    output = args[2];
    for (int index = 3; index < args.Length; index++)
    {
        string option = args[index];
        if (option == "--no-source-map" && sourceMap)
        {
            sourceMap = false;
            continue;
        }
        if ((option is "--project-root" or "--build-result" or "--component-declarations") && index + 1 < args.Length)
        {
            string value = args[++index];
            if (string.IsNullOrWhiteSpace(value)) { error = $"{option} requires a value."; return false; }
            if (option == "--project-root")
            {
                if (root is not null || !Path.IsPathFullyQualified(value)) { error = "--project-root must appear once and name an absolute directory."; return false; }
                root = value;
            }
            else if (option == "--build-result")
            {
                if (result is not null) { error = "--build-result must appear once."; return false; }
                result = value;
            }
            else
            {
                if (componentDeclarationsPath is not null) { error = "--component-declarations must appear once."; return false; }
                componentDeclarationsPath = value;
            }
            continue;
        }
        error = $"Unknown or incomplete option '{option}'.";
        return false;
    }
    if ((root is null) != (result is null))
    {
        error = "--project-root and --build-result must be specified together.";
        return false;
    }
    return true;
}
