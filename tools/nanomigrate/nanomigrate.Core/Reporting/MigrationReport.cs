// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace nanoFramework.Tools.NanoMigrate.Reporting;

/// <summary>
/// One finding.
/// </summary>
/// <param name="Code">Report code.</param>
/// <param name="Place">File, relative to the solution folder, with a line number when there is one.</param>
/// <param name="Detail">What was found there.</param>
public sealed record ReportEntry(
    string Code,
    string Place,
    string Detail = "")
{
    public ReportCode Info => ReportCodes.Get(Code);

    public Severity Severity => Info.Severity;
}

/// <summary>
/// What happened to one package.
/// </summary>
public sealed record PackageChange(
    string Id,
    string Before,
    string After,
    string Note = "")
{
    public bool IsChange => Before != After;
}

/// <summary>
/// What was done to one project.
/// </summary>
public sealed class ProjectSummary(
    string name,
    string path)
{
    public string Name { get; } = name;

    /// <summary>Path of the new project file, relative to the solution folder.</summary>
    public string Path { get; } = path;

    public List<string> Actions { get; } = [];
}

/// <summary>
/// Everything the report of one solution is made from.
/// </summary>
public sealed class MigrationReport(string name)
{
    private readonly HashSet<ReportEntry> _seen = [];
    private readonly List<ReportEntry> _entries = [];

    public string Name { get; } = name;

    /// <summary>Full paths of the solutions of this run.</summary>
    public HashSet<string> MigratedSolutions { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ReportEntry> Entries => _entries;

    public List<PackageChange> Packages { get; } = [];

    public List<ProjectSummary> Projects { get; } = [];

    public int NuspecsMoved { get; set; }

    /// <summary>Projects that built. Null when there was no build.</summary>
    public int? ProjectsBuilt { get; set; }

    public bool BuildFailed { get; set; }

    public bool BuildSkipped { get; set; }

    public bool DryRun { get; set; }

    /// <summary>Command that builds the result.</summary>
    public string BuildTarget { get; set; } = "";

    public bool HasTests { get; set; }

    public bool HasFoldersToDelete { get; set; }

    public bool IsBlocked => _entries.Any(e => e.Severity == Severity.Blocker);

    /// <summary>True when there's something to check or finish.</summary>
    public bool HasFindings => _entries.Any(e => e.Severity is Severity.ToDo or Severity.WorthChecking);

    public void Add(
        string code,
        string place,
        string detail = "") => Add(new ReportEntry(code, place, detail));

    public void Add(ReportEntry entry)
    {
        if (_seen.Add(entry))
        {
            _entries.Add(entry);
        }
    }

    public void AddPackage(PackageChange change)
    {
        if (!Packages.Contains(change))
        {
            Packages.Add(change);
        }
    }
}
