// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using nanoFramework.Tools.NanoMigrate.IO;

namespace nanoFramework.Tools.NanoMigrate.Projects;

/// <summary>A property of an old project, in document order.</summary>
public sealed record LegacyProperty(
    string Name,
    string Value,
    string? Condition,
    string? GroupCondition,
    int Group,
    XElement Element);

/// <summary>An item of an old project.</summary>
public sealed record LegacyItem(
    string Type,
    string Include,
    IReadOnlyList<KeyValuePair<string, string>> Metadata,
    string? Condition,
    XElement Element)
{
    public string? Get(string name) => Metadata.FirstOrDefault(m => string.Equals(m.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
}

/// <summary>An entry of packages.config.</summary>
public sealed record PackageEntry(
    string Id,
    string Version,
    bool DevelopmentDependency);

/// <summary>
/// An .nfproj file, read as XML. It isn't evaluated with MSBuild, because it imports files that only exist with the Visual Studio extension.
/// </summary>
public sealed partial class LegacyProject
{
    private const string _testProjectGuidProperty = "TestProjectType";

    private LegacyProject(
        string path,
        TextFile file)
    {
        FilePath = path;
        File = file;
    }

    public string FilePath { get; }

    public string Folder => Path.GetDirectoryName(FilePath)!;

    public string Name => Path.GetFileNameWithoutExtension(FilePath);

    public string NewPath => Path.ChangeExtension(FilePath, ".csproj");

    public TextFile File { get; }

    public List<LegacyProperty> Properties { get; } = [];

    public List<LegacyItem> Items { get; } = [];

    /// <summary>Import elements, with the condition of their group.</summary>
    public List<XElement> Imports { get; } = [];

    /// <summary>Targets, Choose, UsingTask and any other element of the root.</summary>
    public List<XElement> Others { get; } = [];

    public List<PackageEntry> Packages { get; } = [];

    public string? PackagesConfigPath { get; private set; }

    public string AssemblyName => Property("AssemblyName") ?? Name;

    public string RootNamespace => Property("RootNamespace") ?? Name;

    public bool IsTestProject =>
        Property(_testProjectGuidProperty) is not null || Packages.Any(p => Paths.Comparer.Equals(p.Id, "nanoFramework.TestFramework"));

    public bool IsCoreLibrary =>
        Property("IsCoreAssembly") is not null
        || Property("IsMscorlib") is not null
        || Paths.Comparer.Equals(Property("AssemblyName"), "mscorlib");

    /// <summary>Last value of a property, as MSBuild would see it without conditions.</summary>
    public string? Property(string name) =>
        Properties.LastOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>Full paths of the files that are compiled.</summary>
    public IEnumerable<(LegacyItem Item, string Path)> CompiledFiles()
    {
        foreach (LegacyItem item in Items.Where(i => i.Type == "Compile"))
        {
            foreach (string file in Paths.Expand(Folder, Expand(item.Include)))
            {
                yield return (item, file);
            }
        }
    }

    /// <summary>Replaces the MSBuild properties that don't depend on the build.</summary>
    public string Expand(string value) =>
        ThisDirectory().Replace(value, "." + Path.DirectorySeparatorChar);

    [GeneratedRegex(@"\$\((MSBuildProjectDirectory|MSBuildThisFileDirectory|ProjectDir)\)[\\/]?", RegexOptions.IgnoreCase)]
    private static partial Regex ThisDirectory();

    /// <summary>Reads a project and its packages.config.</summary>
    /// <exception cref="InvalidDataException">A file isn't valid.</exception>
    public static LegacyProject Load(string path)
    {
        path = Path.GetFullPath(path);
        TextFile file = TextFile.Read(path);
        var project = new LegacyProject(path, file);

        XElement root = ParseXml(file.Text, path);
        int group = 0;

        foreach (XElement element in root.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "PropertyGroup":
                    group++;

                    foreach (XElement property in element.Elements())
                    {
                        project.Properties.Add(new LegacyProperty(
                            property.Name.LocalName,
                            property.Value.Trim(),
                            (string?)property.Attribute("Condition"),
                            (string?)element.Attribute("Condition"),
                            group,
                            property));
                    }

                    break;

                case "ItemGroup":
                    foreach (XElement item in element.Elements())
                    {
                        project.AddItem(item, (string?)element.Attribute("Condition"));
                    }

                    break;

                case "Import":
                    project.Imports.Add(element);
                    break;

                case "ImportGroup":
                    project.Imports.AddRange(element.Elements().Where(e => e.Name.LocalName == "Import"));
                    break;

                default:
                    project.Others.Add(element);
                    break;
            }
        }

        project.ReadPackagesConfig();

        return project;
    }

    private void AddItem(
        XElement item,
        string? groupCondition)
    {
        var metadata = item.Attributes()
            .Where(a => a.Name.LocalName is not ("Include" or "Condition" or "Remove" or "Update" or "Exclude"))
            .Select(a => KeyValuePair.Create(a.Name.LocalName, a.Value))
            .Concat(item.Elements().Select(e => KeyValuePair.Create(e.Name.LocalName, e.Value.Trim())))
            .ToList();

        string include = (string?)item.Attribute("Include") ?? "";
        string? condition = (string?)item.Attribute("Condition") ?? groupCondition;

        // Include can be a list, except for references, whose name has commas and no semicolon
        // Remove and Update items change other items. They're copied as they are.
        if (item.Attribute("Include") is null)
        {
            Others.Add(new XElement(item.Name.Namespace + "ItemGroup", item));
            return;
        }

        foreach (string part in include.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            Items.Add(new LegacyItem(item.Name.LocalName, part, metadata, condition, item));
        }
    }

    private void ReadPackagesConfig()
    {
        // a second project in the same folder uses packages.<project>.config
        string[] candidates = [$"packages.{Name}.config", "packages.config"];
        string? path = candidates.Select(c => Paths.Resolve(Folder, c)).FirstOrDefault(System.IO.File.Exists);

        if (path is null)
        {
            return;
        }

        PackagesConfigPath = path;

        foreach (XElement package in ParseXml(TextFile.Read(path).Text, path).Elements().Where(e => e.Name.LocalName == "package"))
        {
            string id = (string?)package.Attribute("id") ?? throw new InvalidDataException($"{path}: a package has no id");
            string version = (string?)package.Attribute("version") ?? throw new InvalidDataException($"{path}: {id} has no version");
            bool development = string.Equals((string?)package.Attribute("developmentDependency"), "true", StringComparison.OrdinalIgnoreCase);

            Packages.Add(new PackageEntry(id, version, development));
        }
    }

    internal static XElement ParseXml(
        string text,
        string path)
    {
        try
        {
            return XDocument.Parse(text).Root ?? throw new InvalidDataException($"{path}: empty file");
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }
    }
}
