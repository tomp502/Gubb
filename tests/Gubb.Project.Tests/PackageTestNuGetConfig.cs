using System.Xml.Linq;

namespace Gubb.Project.Tests;

internal static class PackageTestNuGetConfig
{
    internal static string Write(string directory, string matchedSdkFeed, string? sampleFeed = null,
        string samplePackage = "Gubb.CustomControls")
    {
        matchedSdkFeed = Path.GetFullPath(matchedSdkFeed);
        if (sampleFeed is not null)
            sampleFeed = Path.GetFullPath(sampleFeed);

        var sources = new XElement("packageSources",
            new XElement("clear"),
            new XElement("add", new XAttribute("key", "matched-sdk"), new XAttribute("value", matchedSdkFeed)));
        var mappings = new XElement("packageSourceMapping",
            new XElement("packageSource", new XAttribute("key", "matched-sdk"),
                new XElement("package", new XAttribute("pattern", "Gubb.*"))));

        if (sampleFeed is not null)
        {
            sources.Add(new XElement("add", new XAttribute("key", "sample-library"),
                new XAttribute("value", sampleFeed)));
            mappings.Add(new XElement("packageSource", new XAttribute("key", "sample-library"),
                new XElement("package", new XAttribute("pattern", samplePackage))));
        }

        sources.Add(new XElement("add", new XAttribute("key", "nuget.org"),
            new XAttribute("value", "https://api.nuget.org/v3/index.json")));
        mappings.Add(new XElement("packageSource", new XAttribute("key", "nuget.org"),
            new XElement("package", new XAttribute("pattern", "*"))));

        var config = new XDocument(new XElement("configuration", sources, mappings));
        string path = Path.Combine(directory, "NuGet.Config");
        config.Save(path);
        return path;
    }
}
