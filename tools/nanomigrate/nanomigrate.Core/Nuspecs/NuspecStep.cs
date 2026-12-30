// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Planning;
using nanoFramework.Tools.NanoMigrate.Projects;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Nuspecs;

/// <summary>
/// Finds the nuspecs of the solutions and moves those of a single project into it.
/// It runs after the rules of the projects and before the new project files are written.
/// </summary>
internal static partial class NuspecStep
{
    private const string _libFolder = @"lib\netnano1.0\";

    /// <summary>Moves what can be moved. Returns the report entries of each solution.</summary>
    public static Dictionary<SolutionUnit, MigrationReport> Apply(
        MigrationContext migration,
        IReadOnlyList<SolutionUnit> units,
        IReadOnlyList<ProjectContext> projects)
    {
        var reports = units.ToDictionary(u => u, _ => new MigrationReport(""));
        var found = new Dictionary<string, (Nuspec Nuspec, List<SolutionUnit> Units)>(Paths.Comparer);

        foreach (SolutionUnit unit in units)
        {
            foreach (string path in Find(unit))
            {
                if (!found.TryGetValue(path, out var entry))
                {
                    found[path] = entry = (Nuspec.Load(path), []);
                }

                entry.Units.Add(unit);
            }
        }

        var matches = new List<(Nuspec Nuspec, ProjectContext Project, List<SolutionUnit> Units)>();

        foreach ((Nuspec nuspec, List<SolutionUnit> owners) in found.Values.OrderBy(v => v.Nuspec.Path, Paths.Comparer))
        {
            (ProjectContext? project, string code, string reason) = Match(nuspec, projects);

            if (project is null)
            {
                Leave(reports, owners, nuspec, code, reason);
            }
            else
            {
                matches.Add((nuspec, project, owners));
            }
        }

        // the package IDs of the projects, to compare the dependencies on referenced projects
        var ids = new Dictionary<string, string>(Paths.Comparer);

        foreach (var match in matches.Where(m => m.Nuspec.Id is not null))
        {
            ids.TryAdd(match.Project.Old.FilePath, match.Nuspec.Id!);
        }

        foreach (var group in matches.GroupBy(m => m.Project))
        {
            if (group.Count() > 1)
            {
                string names = string.Join(", ", group.Select(m => $"`{Path.GetFileName(m.Nuspec.Path)}`"));

                foreach (var match in group)
                {
                    Leave(reports, match.Units, match.Nuspec, "NM0404", $"{names} pack `{match.Project.Old.Name}`.");
                }

                continue;
            }

            (Nuspec nuspec, ProjectContext project, List<SolutionUnit> owners) = group.Single();
            Move(migration, nuspec, project, ids);

            foreach (SolutionUnit unit in owners)
            {
                reports[unit].NuspecsMoved++;
            }
        }

        return reports;
    }

    /// <summary>Beside the solution, in the project folders and in the solution items.</summary>
    private static IEnumerable<string> Find(SolutionUnit unit)
    {
        var folders = new HashSet<string>(unit.Projects.Select(p => Path.GetDirectoryName(p)!), Paths.Comparer) { unit.Folder };
        var found = new HashSet<string>(Paths.Comparer);

        foreach (string folder in folders.Where(Directory.Exists))
        {
            found.UnionWith(Directory.EnumerateFiles(folder, "*.nuspec"));
        }

        foreach (string item in (unit.Model?.SolutionFolders ?? []).SelectMany(f => f.Files ?? [])
            .Where(f => f.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)))
        {
            string path = Paths.Resolve(unit.Folder, item);

            if (File.Exists(path))
            {
                found.Add(path);
            }
        }

        return found;
    }

    /// <summary>A nuspec belongs to the project whose build output it packs. Names aren't used.</summary>
    private static (ProjectContext? Project, string Code, string Reason) Match(
        Nuspec nuspec,
        IReadOnlyList<ProjectContext> projects)
    {
        if (nuspec.Problem is not null)
        {
            return (null, "NM0403", nuspec.Problem);
        }

        string folder = Path.GetDirectoryName(nuspec.Path)!;
        List<string> outputs = [.. nuspec.Files
            .Where(f => f.OutputOwner is not null)
            .Select(f => Paths.Resolve(folder, f.OutputOwner!.Length == 0 ? "." : f.OutputOwner))
            .Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))
            .Distinct(Paths.Comparer)];

        if (outputs.Count == 0)
        {
            return (null, "NM0403", "It packs no build output.");
        }

        var owners = new List<ProjectContext>();

        foreach (string output in outputs)
        {
            List<ProjectContext> there = [.. projects.Where(p => Paths.Equal(p.Old.Folder, output))];

            if (there.Count == 0)
            {
                return (null, "NM0403", $"It packs the output of `{Path.GetRelativePath(folder, output)}`, where there's no project that is converted.");
            }

            owners.AddRange(there);
        }

        if (owners.Count > 1)
        {
            return (null, "NM0402", $"It packs {string.Join(", ", owners.Select(o => $"`{o.Old.Name}`"))}.");
        }

        ProjectContext project = owners[0];
        string assembly = AssemblyName(project);
        NuspecFile? other = nuspec.Files.FirstOrDefault(f => f.OutputOwner is not null && !IsOutputOf(f.OutputName, assembly));

        return other is null
            ? (project, "", "")
            : (null, "NM0403", $"It packs `{other.OutputName}`, which isn't the output of `{project.Old.Name}`.");
    }

    private static string AssemblyName(ProjectContext project) =>
        project.Old.Property("AssemblyName") is { Length: > 0 } name && !name.Contains("$(", StringComparison.Ordinal)
            ? name
            : project.Old.Name;

    private static bool IsOutputOf(
        string file,
        string assembly) =>
        file.StartsWith(assembly + ".", StringComparison.OrdinalIgnoreCase)
        && file[(assembly.Length + 1)..].ToLowerInvariant() is "*" or "dll" or "xml" or "pdb" or "pdbx" or "pe";

    private static void Leave(
        Dictionary<SolutionUnit, MigrationReport> reports,
        IEnumerable<SolutionUnit> units,
        Nuspec nuspec,
        string code,
        string reason)
    {
        foreach (SolutionUnit unit in units)
        {
            string place = Paths.Display(unit.Folder, nuspec.Path);
            reports[unit].Add(code, place, reason);

            if (nuspec.UsesContractHash)
            {
                reports[unit].Add("NM0407", place);
            }
        }
    }

    private static void Move(
        MigrationContext migration,
        Nuspec nuspec,
        ProjectContext project,
        Dictionary<string, string> ids)
    {
        string place = project.Place(nuspec.Path);

        MoveMetadata(nuspec, project, place);
        MoveFiles(nuspec, project, place);
        CompareDependencies(nuspec, project, ids, place);

        foreach (string element in nuspec.NotMoved)
        {
            project.Report("NM0409", $"`{element}`", nuspec.Path);
        }

        migration.Changes.Delete(nuspec.Path);
        project.Done($"Moved `{Path.GetFileName(nuspec.Path)}` into the project.");
    }

    private static void MoveMetadata(
        Nuspec nuspec,
        ProjectContext project,
        string place)
    {
        Set("id", "PackageId");
        Set("title", "Title");
        Set("authors", "Authors");
        Set("description", "PackageDescription", RemoveHashSentence);
        Set("releaseNotes", "PackageReleaseNotes");
        Set("tags", "PackageTags", v => string.Join(' ', v.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !t.Contains(Nuspec.HashToken, StringComparison.Ordinal))));
        Set("projectUrl", "PackageProjectUrl");
        Set("requireLicenseAcceptance", "PackageRequireLicenseAcceptance");
        Set("developmentDependency", "DevelopmentDependency");
        Set("license", nuspec.LicenseType == "file" ? "PackageLicenseFile" : "PackageLicenseExpression");
        Set("readme", "PackageReadmeFile");
        Set("icon", "PackageIcon");

        if (nuspec.Metadata.TryGetValue("copyright", out string? copyright))
        {
            string? previous = project.New.GetProperty("Copyright");

            if (previous is not null && previous.Trim() != copyright)
            {
                project.Findings.Add("NM0218", place, $"It was `{previous}`.");
            }

            project.New.SetProperty("Copyright", copyright);
        }

        if (nuspec.RepositoryType is { Length: > 0 } type)
        {
            project.New.SetProperty("RepositoryType", type);
        }

        if (nuspec.RepositoryUrl is { Length: > 0 } url)
        {
            project.New.SetProperty("RepositoryUrl", url);
        }

        if (nuspec.RepositoryCommit is { Length: > 0 } commit && commit != "$commit$")
        {
            project.New.SetProperty("RepositoryCommit", commit);
        }

        string version = nuspec.Metadata.GetValueOrDefault("version", "");

        if (version == "$version$")
        {
            if (!project.UsesNerdbank)
            {
                project.Findings.Add("NM0410", place);
            }
        }
        else if (version.Length > 0)
        {
            project.New.SetProperty("PackageVersion", version);
        }

        void Set(
            string element,
            string property,
            Func<string, string>? change = null)
        {
            if (nuspec.Metadata.TryGetValue(element, out string? value))
            {
                value = change?.Invoke(value) ?? value;

                if (value.Length > 0)
                {
                    project.New.SetProperty(property, value);
                }
            }
        }
    }

    /// <summary>The SDK writes the sentence about the native contract hash when it packs.</summary>
    internal static string RemoveHashSentence(string description)
    {
        IEnumerable<string> lines = description.Replace("\r", "").Split('\n')
            .Select(line => line.Contains(Nuspec.HashToken, StringComparison.Ordinal)
                ? string.Join(' ', SentenceEnd().Split(line.Trim()).Where(s => !s.Contains(Nuspec.HashToken, StringComparison.Ordinal)))
                : line.TrimEnd());

        return string.Join('\n', lines).Trim();
    }

    private static void MoveFiles(
        Nuspec nuspec,
        ProjectContext project,
        string place)
    {
        string folder = Path.GetDirectoryName(nuspec.Path)!;
        string assembly = AssemblyName(project);
        var packed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool oldLayout = false;

        foreach (NuspecFile file in nuspec.Files)
        {
            if (file.OutputOwner is null)
            {
                string full = Path.GetFullPath(file.Source.Replace('\\', Path.DirectorySeparatorChar), folder);

                // the file name in the package is the one on disk
                if (!full.Contains('*'))
                {
                    full = Paths.DiskCase(full);
                }

                string source = Path.GetRelativePath(project.Old.Folder, full).Replace('/', '\\');
                Pack(source, PackagePath(file.Source, file.Target));
                continue;
            }

            string extension = file.OutputName[(assembly.Length + 1)..].ToLowerInvariant();
            string target = PackagePath(file.OutputName, file.Target);

            if (target.StartsWith(@"lib\", StringComparison.OrdinalIgnoreCase) || target.Equals(@"lib", StringComparison.OrdinalIgnoreCase))
            {
                oldLayout |= !target.StartsWith(_libFolder, StringComparison.OrdinalIgnoreCase);
                target = _libFolder;
            }

            // nuget pack puts the pdb in the symbol package instead, when there is one
            bool symbolPackage = string.Equals(project.New.GetProperty("IncludeSymbols"), "true", StringComparison.OrdinalIgnoreCase)
                && string.Equals(project.New.GetProperty("SymbolPackageFormat"), "snupkg", StringComparison.OrdinalIgnoreCase);

            if (extension == "pdb" && symbolPackage)
            {
                continue;
            }

            // the dll and the xml file are packed by default
            foreach (string kind in extension == "*" ? ["pe", "pdbx"] : new[] { extension }.Where(e => e is "pe" or "pdbx" or "pdb"))
            {
                Pack($"$(OutputPath)$(AssemblyName).{kind}", target);
            }
        }

        if (oldLayout)
        {
            project.Findings.Add("NM0406", place);
        }

        void Pack(
            string include,
            string target)
        {
            if (!packed.Add($"{include}|{target}"))
            {
                return;
            }

            project.New.PackItems.Add(new XElement(
                "None",
                new XAttribute("Include", include),
                new XAttribute("Pack", "true"),
                new XAttribute("PackagePath", target)));
        }
    }

    /// <summary>The folder in the package, or the file name when the target renames the file.</summary>
    private static string PackagePath(
        string source,
        string target)
    {
        string path = target.Trim('\\');

        if (path.Length == 0)
        {
            return @"\";
        }

        string name = path[(path.LastIndexOf('\\') + 1)..];
        string sourceName = source[(source.LastIndexOf('\\') + 1)..];
        bool isFile = !sourceName.Contains('*')
            && Path.GetExtension(name).Length > 0
            && Path.GetExtension(name).Equals(Path.GetExtension(sourceName), StringComparison.OrdinalIgnoreCase);

        if (!isFile)
        {
            return path + "\\";
        }

        // NuGet takes a folder: keep the name only when it differs
        return name.Equals(sourceName, StringComparison.OrdinalIgnoreCase)
            ? PackagePath("", path[..^name.Length])
            : path;
    }

    private static void CompareDependencies(
        Nuspec nuspec,
        ProjectContext project,
        Dictionary<string, string> ids,
        string place)
    {
        var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (XElement reference in project.New.PackageReferences)
        {
            string id = (string?)reference.Attribute("Include") ?? "";
            string? assets = (string?)reference.Attribute("PrivateAssets") ?? (string?)reference.Element("PrivateAssets");
            (string.Equals(assets, "all", StringComparison.OrdinalIgnoreCase) ? hidden : references).Add(id);
        }

        foreach (XElement reference in project.New.ProjectReferences)
        {
            string include = (string?)reference.Attribute("Include") ?? "";
            string path = Path.GetFullPath(Path.ChangeExtension(include.Replace('\\', Path.DirectorySeparatorChar), ".nfproj"), project.Old.Folder);
            references.Add(ids.GetValueOrDefault(path) ?? Path.GetFileNameWithoutExtension(path));
        }

        foreach (string extra in references.Except(nuspec.Dependencies, StringComparer.OrdinalIgnoreCase))
        {
            project.Findings.Add("NM0405", place, $"`{extra}`");
        }

        foreach (string missing in nuspec.Dependencies.Where(d => !references.Contains(d) && !hidden.Contains(d)))
        {
            project.Findings.Add("NM0408", place, $"`{missing}`");
        }
    }

    [GeneratedRegex(@"(?<=\.)\s+")]
    private static partial Regex SentenceEnd();
}
