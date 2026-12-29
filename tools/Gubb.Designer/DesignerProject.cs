using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

namespace Gubb.Designer.CanvasProtocol;

// Both hosts use the evaluated items. Opening a loose HTML file never starts MSBuild.
[DataContract]
internal sealed class DesignerProject
{
    [DataMember] public string IntermediateDirectory { get; set; } = string.Empty;
    [DataMember] public string TargetDirectory { get; set; } = string.Empty;
    [DataMember] public string ProjectPath { get; set; } = string.Empty;
    [DataMember] public bool PackagedSdk { get; set; }
    [DataMember] public string HtmlCustomData { get; set; } = string.Empty;
    [DataMember] public string RootNamespace { get; set; } = string.Empty;
    [DataMember] public List<Item> Forms { get; set; } = new();
    [DataMember] public List<string> Wrappers { get; set; } = new();
    [DataMember] public List<Item> Resources { get; set; } = new();

    internal string ComponentCatalogue
    {
        get
        {
            string path = Path.Combine(IntermediateDirectory, "gubb-component-declarations.json");
            return File.Exists(ProjectPath) && File.GetLastWriteTimeUtc(ProjectPath) > File.GetLastWriteTimeUtc(path) ? string.Empty : path;
        }
    }

    [DataContract]
    internal sealed class Item
    {
        [DataMember] public string FullPath { get; set; } = string.Empty;
        [DataMember] public string ResourceName { get; set; } = string.Empty;
        [DataMember] public string OutputFile { get; set; } = string.Empty;
        [DataMember] public string? BindingClass { get; set; }
        [DataMember] public string? LogicalName { get; set; }
    }

    [DataContract]
    private sealed class Evaluation
    {
        [DataMember] public Dictionary<string, string> Properties { get; set; } = new();
        [DataMember] public Dictionary<string, List<Item>> Items { get; set; } = new();
    }

    internal static async Task<DesignerProject> ReadAsync(string projectPath, string? configuration = null, string? platform = null)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        string arguments = "msbuild " + QuoteArgument(Path.GetFullPath(projectPath)) +
            " -getProperty:TargetFramework,TargetFrameworks,IntermediateOutputPath,TargetDir,RootNamespace,GubbHtmlCustomData,GubbFormsPackageIntegration" +
            " -getItem:GubbForm,GubbStarterForm,GubbWrapper,EmbeddedResource -nologo";
        if (configuration is not null)
            arguments += " -property:Configuration=" + QuoteArgument(configuration);
        if (platform is not null)
        {
            string msbuildPlatform = string.Equals(platform, "Any CPU", StringComparison.Ordinal)
                ? "AnyCPU"
                : platform;
            arguments += " -property:Platform=" + QuoteArgument(msbuildPlatform);
        }

        var start = new ProcessStartInfo("dotnet", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = root
        };
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("MSBuild did not start.");
        Task<string> outputRead = process.StandardOutput.ReadToEndAsync();
        Task<string> errorRead = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(outputRead, errorRead, Task.Run(() => process.WaitForExit())).ConfigureAwait(false);
        string output = await outputRead.ConfigureAwait(false);
        string error = await errorRead.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException("MSBuild could not evaluate the selected project's Gubb form items: " + error.Trim());

        Evaluation? result;
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(output)))
            result = (Evaluation?)new DataContractJsonSerializer(typeof(Evaluation),
                new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).ReadObject(stream);
        if (result?.Items is null || result.Properties is null)
            throw new InvalidOperationException("MSBuild returned no evaluated Gubb form items.");
        var properties = result.Properties;
        if (string.IsNullOrWhiteSpace(properties["TargetFramework"]) && !string.IsNullOrWhiteSpace(properties["TargetFrameworks"]))
            throw new InvalidOperationException("MSBuild did not resolve one target framework for the active project configuration.");
        string targetDirectory = properties.TryGetValue("TargetDir", out string? evaluatedTargetDirectory)
            ? evaluatedTargetDirectory
            : string.Empty;

        var project = new DesignerProject
        {
            IntermediateDirectory = Path.GetFullPath(Path.Combine(root, properties["IntermediateOutputPath"])),
            TargetDirectory = string.IsNullOrWhiteSpace(targetDirectory)
                ? string.Empty
                : Path.GetFullPath(Path.Combine(root, targetDirectory)),
            ProjectPath = Path.GetFullPath(projectPath),
            HtmlCustomData = properties["GubbHtmlCustomData"],
            PackagedSdk = string.Equals(properties["GubbFormsPackageIntegration"], "true", StringComparison.OrdinalIgnoreCase),
            RootNamespace = properties["RootNamespace"]
        };
        var rootUri = new Uri(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
        foreach (Item item in result.Items["GubbForm"])
        {
            string relative = Uri.UnescapeDataString(rootUri.MakeRelativeUri(new Uri(item.FullPath)).ToString());
            string defaultOutput = Path.ChangeExtension(relative, ".gubb").Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(item.OutputFile)) item.OutputFile = defaultOutput;
            if (string.IsNullOrWhiteSpace(item.ResourceName)) item.ResourceName = defaultOutput;
            project.Forms.Add(item);
        }
        project.Forms.AddRange(result.Items["GubbStarterForm"]);
        project.Wrappers.AddRange(result.Items["GubbWrapper"].Select(item => item.FullPath));
        project.Resources.AddRange(result.Items["EmbeddedResource"]);
        return project;
    }

    internal Item RequireForm(string path)
    {
        StringComparison comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        Item[] matches = Forms.Where(form => string.Equals(form.FullPath, Path.GetFullPath(path), comparison)).ToArray();
        if (matches.Length != 1 || string.IsNullOrWhiteSpace(matches[0].ResourceName))
            throw new InvalidOperationException(matches.Length > 1
                ? "The selected HTML file has more than one evaluated Gubb resource identity in the active project configuration."
                : "The selected HTML file is not an evaluated GubbForm or GubbStarterForm with a resource name in the active project configuration.");
        return matches[0];
    }

    private static string QuoteArgument(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
}
