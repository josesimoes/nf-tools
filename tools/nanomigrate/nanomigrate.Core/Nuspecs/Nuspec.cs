// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace nanoFramework.Tools.NanoMigrate.Nuspecs;

/// <summary>A file element of a nuspec.</summary>
/// <param name="Source">The src attribute, with backslashes.</param>
/// <param name="Target">The target attribute, with backslashes.</param>
internal sealed record NuspecFile(
    string Source,
    string Target)
{
    /// <summary>Folder of the build output, relative to the nuspec. Null when the file isn't build output.</summary>
    public string? OutputOwner { get; init; }

    /// <summary>File name of build output.</summary>
    public string OutputName { get; init; } = "";
}

/// <summary>
/// What a nuspec says.
/// </summary>
internal sealed partial class Nuspec
{
    public const string HashToken = "$nativeContractHash$";

    /// <summary>Metadata elements that have a property in the project.</summary>
    private static readonly string[] s_known =
    [
        "id", "title", "authors", "description", "copyright", "releaseNotes", "tags", "projectUrl",
        "requireLicenseAcceptance", "developmentDependency", "license", "readme", "icon", "repository", "version", "dependencies",
    ];

    /// <summary>Elements that NuGet replaced or dropped.</summary>
    private static readonly string[] s_dropped = ["iconUrl", "licenseUrl", "owners", "summary"];

    private Nuspec(string path) => Path = path;

    public string Path { get; }

    /// <summary>Text of the metadata elements that have some.</summary>
    public Dictionary<string, string> Metadata { get; } = new(StringComparer.Ordinal);

    public string? LicenseType { get; private set; }

    public string? RepositoryType { get; private set; }

    public string? RepositoryUrl { get; private set; }

    public string? RepositoryCommit { get; private set; }

    public List<string> Dependencies { get; } = [];

    public List<NuspecFile> Files { get; } = [];

    public List<string> NotMoved { get; } = [];

    /// <summary>Why the tool can't move this nuspec. Null when it can.</summary>
    public string? Problem { get; private set; }

    public bool UsesContractHash { get; private set; }

    public string? Id => Metadata.GetValueOrDefault("id");

    public static Nuspec Load(string path)
    {
        var nuspec = new Nuspec(path);

        try
        {
            nuspec.Read(XDocument.Load(path));
        }
        catch (XmlException ex)
        {
            nuspec.Problem = $"It can't be read: {ex.Message}";
        }

        return nuspec;
    }

    private void Read(XDocument document)
    {
        XElement? root = document.Root;
        XElement? metadata = root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");

        if (root is null || metadata is null)
        {
            Problem = "It has no metadata.";
            return;
        }

        UsesContractHash = document.ToString().Contains(HashToken, StringComparison.Ordinal);

        foreach (XElement element in root.Elements().Where(e => e.Name.LocalName is not ("metadata" or "files")))
        {
            Fail($"Unknown element `{element.Name.LocalName}`.");
        }

        foreach (XAttribute attribute in metadata.Attributes().Where(a => !a.IsNamespaceDeclaration))
        {
            Fail($"Unknown attribute `{attribute.Name.LocalName}`.");
        }

        foreach (XElement element in metadata.Elements())
        {
            ReadMetadata(element);
        }

        foreach (XElement files in root.Elements().Where(e => e.Name.LocalName == "files"))
        {
            foreach (XElement element in files.Elements())
            {
                ReadFile(element);
            }
        }
    }

    private void ReadMetadata(XElement element)
    {
        string name = element.Name.LocalName;
        string value = element.Value.Trim();

        if (s_dropped.Contains(name))
        {
            if (value.Length > 0)
            {
                NotMoved.Add(name);
            }

            return;
        }

        if (!s_known.Contains(name))
        {
            Fail($"Unknown element `{name}`.");
            return;
        }

        CheckTokens(name, name is "description" or "tags" ? value.Replace(HashToken, "") : value);

        switch (name)
        {
            case "dependencies":
                Dependencies.AddRange(element.Descendants()
                    .Where(e => e.Name.LocalName == "dependency")
                    .Select(e => (string?)e.Attribute("id") ?? "")
                    .Where(id => id.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
                return;

            case "repository":
                RepositoryType = (string?)element.Attribute("type");
                RepositoryUrl = (string?)element.Attribute("url");
                RepositoryCommit = (string?)element.Attribute("commit");
                CheckTokens(name, RepositoryUrl ?? "");
                return;

            case "license":
                LicenseType = (string?)element.Attribute("type");

                if (LicenseType is not ("file" or "expression"))
                {
                    Fail("Unknown license type.");
                }

                break;
        }

        if (value.Length > 0)
        {
            Metadata[name] = value;
        }
    }

    private void ReadFile(XElement element)
    {
        if (element.Name.LocalName != "file" || element.Attributes().Any(a => a.Name.LocalName is not ("src" or "target")))
        {
            Fail("It uses `exclude` or something else that items don't have.");
            return;
        }

        string source = ((string?)element.Attribute("src") ?? "").Replace('/', '\\');
        string target = ((string?)element.Attribute("target") ?? "").Replace('/', '\\');

        CheckTokens("files", source.Replace("$configuration$", "", StringComparison.OrdinalIgnoreCase) + target);

        var file = new NuspecFile(source, target);
        Match output = BuildOutput().Match(source);

        if (output.Success)
        {
            file = file with { OutputOwner = output.Groups["folder"].Value, OutputName = output.Groups["name"].Value };
        }

        Files.Add(file);
    }

    private void CheckTokens(
        string element,
        string value)
    {
        foreach (Match match in Token().Matches(value))
        {
            bool known = (element == "version" && match.Value == "$version$")
                || (element == "repository" && match.Value == "$commit$");

            if (!known)
            {
                Fail($"`{element}` uses `{match.Value}`.");
            }
        }
    }

    private void Fail(string reason) => Problem ??= reason;

    [GeneratedRegex(@"^(?:(?<folder>.*?)\\)??bin\\(?:[^\\]+\\)?(?<name>[^\\]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex BuildOutput();

    [GeneratedRegex(@"\$\w+\$")]
    private static partial Regex Token();
}
