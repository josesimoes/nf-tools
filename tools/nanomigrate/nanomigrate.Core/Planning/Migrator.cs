// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Xml.Linq;
using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Nuspecs;
using nanoFramework.Tools.NanoMigrate.Packages;
using nanoFramework.Tools.NanoMigrate.Projects;
using nanoFramework.Tools.NanoMigrate.Projects.Rules;
using nanoFramework.Tools.NanoMigrate.Reporting;
using nanoFramework.Tools.NanoMigrate.Solutions;
using nanoFramework.Tools.NanoMigrate.Source;

namespace nanoFramework.Tools.NanoMigrate.Planning;

/// <summary>A solution of a plan with its report.</summary>
public sealed class SolutionPlan(
    SolutionUnit unit,
    MigrationReport report)
{
    public SolutionUnit Unit { get; } = unit;

    public MigrationReport Report { get; } = report;

    /// <summary>What has to be built: the new solution, or the new projects.</summary>
    public List<string> BuildTargets { get; } = [];
}

/// <summary>
/// Solutions that are written together, because they share projects. It's all or nothing.
/// </summary>
public sealed class MigrationPlan(
    IReadOnlyList<SolutionPlan> solutions,
    ChangeSet changes)
{
    public IReadOnlyList<SolutionPlan> Solutions { get; } = solutions;

    public ChangeSet Changes { get; } = changes;

    public bool IsBlocked => Solutions.Any(s => s.Report.IsBlocked);
}

/// <summary>
/// Works out the whole migration in memory. Nothing is written here.
/// </summary>
public sealed class Migrator(
    PackageResolver resolver,
    IProgress<string>? progress = null)
{
    private const string _sdk = "nanoFramework.NET.Sdk";

    private static readonly IProjectRule[] s_rules =
    [
        new AssemblyInfoRule(),
        new PackagesRule(),
        new PropertiesRule(),
        new CompileItemsRule(),
        new ResourceRule(),
        new ContentItemsRule(),
        new ReferenceRule(),
        new ProjectReferenceRule(),
        new OtherItemsRule(),
        new ImportsRule(),
        new TestProjectRule(),
    ];

    public async Task<IReadOnlyList<MigrationPlan>> PlanAsync(IReadOnlyList<SolutionUnit> units)
    {
        var plans = new List<MigrationPlan>();

        foreach (List<SolutionUnit> group in Group(units))
        {
            plans.Add(await PlanGroupAsync(group, units));
        }

        return plans;
    }

    /// <summary>Puts solutions that share a project in one group.</summary>
    internal static IEnumerable<List<SolutionUnit>> Group(IReadOnlyList<SolutionUnit> units)
    {
        var groups = new List<List<SolutionUnit>>();

        foreach (SolutionUnit unit in units)
        {
            var related = groups.Where(g => g.Any(u => u.Projects.Intersect(unit.Projects, Paths.Comparer).Any())).ToList();
            List<SolutionUnit> merged = [.. related.SelectMany(g => g), unit];
            groups.RemoveAll(related.Contains);
            groups.Add(merged);
        }

        return groups;
    }

    private async Task<MigrationPlan> PlanGroupAsync(
        List<SolutionUnit> group,
        IReadOnlyList<SolutionUnit> all)
    {
        string baseFolder = group.Select(u => u.Folder).Distinct(Paths.Comparer).Count() == 1
            ? group[0].Folder
            : CommonFolder(group.Select(u => u.Folder));
        string root = Git.FindRoot(baseFolder) ?? baseFolder;
        List<string> paths = [.. group.SelectMany(u => u.Projects).Distinct(Paths.Comparer)];
        var migration = new MigrationContext(resolver, baseFolder, root, paths);
        var problems = new MigrationReport("");
        var contexts = new List<ProjectContext>();
        string sdkVersion = "";

        try
        {
            sdkVersion = await resolver.ToolingVersionAsync(_sdk);
        }
        catch (Exception ex) when (ex is PackageNotFoundException or PackageSourceException)
        {
            problems.Add("NM0106", ".", $"`{_sdk}`: {ex.Message}");
        }

        foreach (string path in paths)
        {
            progress?.Report($"Reading {Paths.Display(baseFolder, path)}");
            ProjectContext? context = await PlanProjectAsync(migration, path, sdkVersion, problems);

            if (context is not null)
            {
                contexts.Add(context);
            }
        }

        var solutions = new List<SolutionPlan>();

        foreach (SolutionUnit unit in group)
        {
            var report = new MigrationReport(unit.Name);
            report.MigratedSolutions.UnionWith(all.Where(u => u.SolutionPath is not null).Select(u => u.SolutionPath!));
            solutions.Add(new SolutionPlan(unit, report));
        }

        Dictionary<SolutionUnit, MigrationReport> nuspecs = [];

        if (!problems.IsBlocked && !contexts.Any(c => c.Findings.IsBlocked))
        {
            nuspecs = NuspecStep.Apply(migration, group, contexts);
            progress?.Report("Reading the source code");
            await SourceStep.ApplyAsync(migration, contexts);

            foreach (ProjectContext context in contexts)
            {
                Finish(migration, context);
            }
        }

        foreach (SolutionPlan solution in solutions)
        {
            if (nuspecs.TryGetValue(solution.Unit, out MigrationReport? found))
            {
                solution.Report.NuspecsMoved = found.NuspecsMoved;

                foreach (ReportEntry entry in found.Entries)
                {
                    solution.Report.Add(entry);
                }
            }

            await PlanSolutionAsync(migration, solution, contexts, problems, root);
        }

        return new MigrationPlan(solutions, migration.Changes);
    }

    private static async Task<ProjectContext?> PlanProjectAsync(
        MigrationContext migration,
        string path,
        string sdkVersion,
        MigrationReport problems)
    {
        string place = Paths.Display(migration.BaseFolder, path);

        try
        {
            LegacyProject old = migration.Load(path);

            if (old.IsCoreLibrary)
            {
                problems.Add("NM0220", place);
                return null;
            }

            if (File.Exists(old.NewPath))
            {
                problems.Add("NM0223", Paths.Display(migration.BaseFolder, old.NewPath));
                return null;
            }

            var context = new ProjectContext(old, migration)
            {
                SharesFolder = Directory.EnumerateFiles(old.Folder, "*.*proj")
                    .Count(f => Path.GetExtension(f).ToLowerInvariant() is ".nfproj" or ".csproj") > 1,
            };
            context.Initialize();
            context.New.SdkVersion = sdkVersion;

            foreach (IProjectRule rule in s_rules)
            {
                await rule.ApplyAsync(context);
            }

            return context;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            problems.Add("NM0221", place, ex.Message);
            return null;
        }
    }

    /// <summary>Puts the new project file and the deletions in the changes.</summary>
    private static void Finish(
        MigrationContext migration,
        ProjectContext context)
    {
        LegacyProject old = context.Old;

        SetRepositoryUrlAttribute(context);

        migration.Changes.Write(old.NewPath, old.File.Encode(context.New.Write(old.File.NewLine)));
        migration.Changes.Delete(old.FilePath);

        if (old.PackagesConfigPath is not null)
        {
            migration.Changes.Delete(old.PackagesConfigPath);
        }

        string lockFile = Path.Combine(old.Folder, "packages.lock.json");

        if (File.Exists(lockFile))
        {
            if (string.Equals(old.Property("RestorePackagesWithLockFile"), "true", StringComparison.OrdinalIgnoreCase))
            {
                // the restore writes a new one
                migration.Changes.Delete(lockFile);
            }
            else
            {
                context.Report("NM0605", place: lockFile);
            }
        }

        context.Summary.Actions.Insert(0, $"Converted to `{Path.GetFileName(old.NewPath)}`.");
    }

    /// <summary>nanoFramework has no AssemblyMetadataAttribute, which the SDK uses for the repository URL.</summary>
    private static void SetRepositoryUrlAttribute(ProjectContext context)
    {
        NewProject project = context.New;

        if (!context.IsTest
            && project.GetProperty("GenerateAssemblyInfo") != "false"
            && (project.GetProperty("RepositoryUrl") is not null || project.GetProperty("PublishRepositoryUrl") is not null))
        {
            project.SetProperty("GenerateRepositoryUrlAttribute", "false");
        }
    }

    private async Task PlanSolutionAsync(
        MigrationContext migration,
        SolutionPlan solution,
        IReadOnlyList<ProjectContext> contexts,
        MigrationReport problems,
        string root)
    {
        SolutionUnit unit = solution.Unit;
        MigrationReport report = solution.Report;
        List<ProjectContext> own = [.. contexts.Where(c => unit.Projects.Contains(c.Old.FilePath, Paths.Comparer))];

        foreach (ReportEntry entry in problems.Entries.Concat(own.SelectMany(c => c.Findings.Entries)))
        {
            report.Add(Relative(migration, unit, entry));
        }

        foreach (string missing in unit.Missing)
        {
            report.Add("NM0222", Path.GetFileName(unit.SolutionPath!), $"Solution entry `{missing}`");
        }

        foreach (PackageChange change in own.SelectMany(c => c.Findings.Packages))
        {
            report.AddPackage(change);
        }

        report.Projects.AddRange(own.Select(c => new ProjectSummaryBuilder(c, unit).Build()));
        report.HasTests = own.Any(c => c.IsTest);

        string? newSolution = unit.SolutionPath is null ? null : Path.ChangeExtension(unit.SolutionPath, ".slnx");

        if (newSolution is not null && !Paths.Equal(newSolution, unit.SolutionPath!) && File.Exists(newSolution))
        {
            report.Add("NM0303", Path.GetFileName(newSolution));
        }

        if (!report.IsBlocked && newSolution is not null)
        {
            byte[] content = await SolutionFile.ConvertAsync(unit.SolutionPath!, migration.Changes.IsDeleted);
            migration.Changes.Write(newSolution, content);

            if (!Paths.Equal(newSolution, unit.SolutionPath!))
            {
                migration.Changes.Delete(unit.SolutionPath!);
            }

            solution.BuildTargets.Add(newSolution);
        }
        else if (!report.IsBlocked)
        {
            solution.BuildTargets.AddRange(own.Select(c => c.Old.NewPath));
        }

        report.BuildTarget = newSolution is not null
            ? Path.GetFileName(newSolution)
            : solution.BuildTargets.Count == 1 ? Paths.Display(unit.Folder, solution.BuildTargets[0]) : "";

        RepositoryChecks.Check(unit, own, migration.Changes, root, report);
        await Git.CheckAsync(unit.Folder, migration.Changes.Deletes, report, unit.Folder);
    }

    /// <summary>Places are relative to the folder of the group. This makes them relative to the folder of the solution.</summary>
    private static ReportEntry Relative(
        MigrationContext migration,
        SolutionUnit unit,
        ReportEntry entry) =>
        Paths.Equal(migration.BaseFolder, unit.Folder)
            ? entry
            : entry with { Place = Paths.Display(unit.Folder, Path.GetFullPath(entry.Place, migration.BaseFolder)) };

    private static string CommonFolder(IEnumerable<string> folders)
    {
        List<string> list = [.. folders];
        string common = list[0];

        foreach (string folder in list.Skip(1))
        {
            while (!Paths.Equal(common, folder) && !Paths.IsInside(common, folder))
            {
                common = Path.GetDirectoryName(common)!;
            }
        }

        return common;
    }

    private sealed class ProjectSummaryBuilder(
        ProjectContext context,
        SolutionUnit unit)
    {
        public ProjectSummary Build()
        {
            var summary = new ProjectSummary(context.Old.Name, Paths.Display(unit.Folder, context.Old.NewPath));
            summary.Actions.AddRange(context.Summary.Actions);

            return summary;
        }
    }
}
