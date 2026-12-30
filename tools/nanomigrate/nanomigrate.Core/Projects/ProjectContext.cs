// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Packages;
using nanoFramework.Tools.NanoMigrate.Planning;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Projects;

/// <summary>One rule of the migration of a project.</summary>
public interface IProjectRule
{
    Task ApplyAsync(ProjectContext context);
}

/// <summary>
/// What the rules of one project work on.
/// </summary>
public sealed class ProjectContext
{
    private HashSet<string>? _nestedFolders;

    public ProjectContext(
        LegacyProject old,
        MigrationContext migration)
    {
        Old = old;
        Migration = migration;
    }

    public LegacyProject Old { get; }

    public MigrationContext Migration { get; }

    public NewProject New { get; } = new();

    /// <summary>Findings of this project. Each solution that has the project copies them into its report.</summary>
    public MigrationReport Findings { get; } = new("");

    public ProjectSummary Summary { get; private set; } = new("", "");

    /// <summary>Full paths of the files that the new project compiles.</summary>
    public HashSet<string> Compiled { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsTest => Old.IsTestProject;

    public bool UsesNerdbank => Old.Packages.Any(p => Paths.Comparer.Equals(p.Id, "Nerdbank.GitVersioning"));

    public bool UsesStyleCop => Old.Packages.Any(p => Paths.Comparer.Equals(p.Id, "StyleCop.MSBuild"));

    /// <summary>Compiled files that the new project doesn't have.</summary>
    public HashSet<string> Dropped { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Set when another project is in the same folder: default items are off then.</summary>
    public bool SharesFolder { get; set; }

    public void Initialize() => Summary = new ProjectSummary(Old.Name, Old.NewPath);

    /// <summary>Path of a file as it's shown in the report.</summary>
    public string Place(string path) => Paths.Display(Migration.BaseFolder, path);

    public void Report(
        string code,
        string detail = "",
        string? place = null) =>
        Findings.Add(code, Place(place ?? Old.FilePath), detail);

    public void Done(string action) => Summary.Actions.Add(action);

    /// <summary>Folders below the project folder that hold another project.</summary>
    public IReadOnlyCollection<string> NestedProjectFolders =>
        _nestedFolders ??= new HashSet<string>(
            Paths.Find(Old.Folder, "*.*proj")
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".nfproj" or ".csproj")
                .Select(f => Path.GetDirectoryName(f)!)
                .Where(f => !Paths.Equal(f, Old.Folder)),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the default items of the SDK include this file.</summary>
    public bool IsGlobbed(string path)
    {
        if (SharesFolder || !Paths.IsInside(Old.Folder, path))
        {
            return false;
        }

        string[] parts = Path.GetRelativePath(Old.Folder, path).Split(Path.DirectorySeparatorChar);

        if ((parts.Length > 1 && (Paths.Comparer.Equals(parts[0], "bin") || Paths.Comparer.Equals(parts[0], "obj")))
            || parts.Any(p => p.StartsWith('.')))
        {
            return false;
        }

        return !NestedProjectFolders.Any(f => Paths.IsInside(f, path));
    }
}
