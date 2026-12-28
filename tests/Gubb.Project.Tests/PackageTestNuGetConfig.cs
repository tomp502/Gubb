using System.Xml.Linq;

namespace Gubb.Project.Tests;

internal static class PackageTestNuGetConfig
{
    internal static string Write(string directory, string matchedSdkFeed, string? customControlsFeed = null)
    {
        matchedSdkFeed = Path.GetFullPath(matchedSdkFeed);
        if (customControlsFeed is not null)
            customControlsFeed = Path.GetFullPath(customControlsFeed);

        var sources = new XElement("packageSources",
            new XElement("clear"),
            new XElement("add", new XAttribute("key", "matched-sdk"), new XAttribute("value", matchedSdkFeed)));
        var mappings = new XElement("packageSourceMapping",
            new XElement("packageSource", new XAttribute("key", "matched-sdk"),
                new XElement("package", new XAttribute("pattern", "Gubb.*"))));

        if (customControlsFeed is not null)
        {
            sources.Add(new XElement("add", new XAttribute("key", "sample-library"),
                new XAttribute("value", customControlsFeed)));
            mappings.Add(new XElement("packageSource", new XAttribute("key", "sample-library"),
                new XElement("package", new XAttribute("pattern", "Gubb.CustomControls"))));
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
