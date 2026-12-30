// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Reflection;
using System.Text;
using nanoFramework.Tools.NanoMigrate.Building;
using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Packages;
using nanoFramework.Tools.NanoMigrate.Planning;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate;

/// <summary>The exit codes of the tool.</summary>
public static class ExitCode
{
    public const int Success = 0;
    public const int ThingsToCheck = 1;
    public const int Blocked = 2;
    public const int BuildFailed = 3;
    public const int Failed = 4;

    /// <summary>The most serious one: 4, 3, 2, 1, 0.</summary>
    public static int Worst(
        int a,
        int b) => Math.Max(a, b);
}

public enum Verbosity
{
    Quiet,
    Normal,
    Detailed,
}

/// <summary>The command line.</summary>
public sealed record Options
{
    public string Path { get; init; } = ".";

    public bool Preview { get; init; }

    public bool DryRun { get; init; }

    public bool All { get; init; }

    public bool NoBuild { get; init; }

    public IReadOnlyList<string> Sources { get; init; } = [];

    public string? Report { get; init; }

    public Verbosity Verbosity { get; init; } = Verbosity.Normal;
}

/// <summary>
/// Runs one migration: plan, write, build and report.
/// </summary>
public sealed class Runner(
    TextWriter output,
    TextWriter error)
{
    /// <summary>For tests: where packages come from.</summary>
    public Func<Options, string, IPackageSource>? PackageSource { get; init; }

    /// <summary>For tests: what restores and builds.</summary>
    public Func<SolutionPlan, bool, Task> Build { get; init; } = (plan, restoreOnly) => Builder.BuildAsync(plan, restoreOnly);

    /// <summary>For tests: where files are written.</summary>
    public IFileSystem? Files { get; init; }

    public static string Version { get; } =
        (typeof(Runner).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    public async Task<int> RunAsync(Options options)
    {
        IPackageSource? source = null;

        try
        {
            if (!await Builder.HasSdkAsync())
            {
                error.WriteLine("The .NET 10 SDK, or a newer one, isn't installed.");
                return ExitCode.Failed;
            }

            IReadOnlyList<SolutionUnit> units = await Discovery.FindAsync(options.Path, options.All);

            if (units.Sum(u => u.Projects.Count) == 0)
            {
                output.WriteLine("Nothing to migrate: no .nfproj project.");
                return ExitCode.Success;
            }

            units = [.. units.Where(u => u.Projects.Count > 0)];
            string folder = units[0].Folder;
            source = PackageSource?.Invoke(options, folder) ?? new NuGetPackageSource(folder, options.Sources, FormatCache());

            var progress = new Progress(options.Verbosity == Verbosity.Detailed ? output : TextWriter.Null);
            var migrator = new Migrator(new PackageResolver(source, options.Preview), progress);
            IReadOnlyList<MigrationPlan> plans = await migrator.PlanAsync(units);

            int result = ExitCode.Success;
            var reports = new List<(SolutionPlan Solution, bool Blocked)>();

            foreach (MigrationPlan plan in plans)
            {
                result = ExitCode.Worst(result, await ApplyAsync(plan, options));
                reports.AddRange(plan.Solutions.Select(s => (s, plan.IsBlocked)));
            }

            WriteReports(reports, options);

            return result;
        }
        catch (UsageException ex)
        {
            error.WriteLine(ex.Message);
            return ExitCode.Failed;
        }
        catch (PlanWriteException ex)
        {
            error.WriteLine($"Writing failed: {ex.Message}");
            List("Written", ex.Written);
            List("Deleted", ex.Deleted);
            error.WriteLine("Go back with version control before trying again.");
            return ExitCode.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine(ex.Message);
            return ExitCode.Failed;
        }
        finally
        {
            (source as IDisposable)?.Dispose();
        }

        void List(
            string title,
            IReadOnlyList<string> files)
        {
            error.WriteLine($"{title}:{(files.Count == 0 ? " nothing" : "")}");

            foreach (string file in files)
            {
                error.WriteLine($"  {file}");
            }
        }
    }

    private static string FormatCache() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nanomigrate", "formats.json");

    private async Task<int> ApplyAsync(
        MigrationPlan plan,
        Options options)
    {
        if (plan.IsBlocked)
        {
            return ExitCode.Blocked;
        }

        foreach (SolutionPlan solution in plan.Solutions)
        {
            solution.Report.DryRun = options.DryRun;
        }

        if (!options.DryRun)
        {
            PlanWriter.Apply(plan.Changes, Files);
        }

        int result = ExitCode.Success;

        foreach (SolutionPlan solution in plan.Solutions)
        {
            MigrationReport report = solution.Report;

            if (!options.DryRun)
            {
                await CheckSdkAsync(solution);

                if (options.Verbosity != Verbosity.Quiet)
                {
                    output.WriteLine(options.NoBuild ? $"Restoring {report.Name}..." : $"Building {report.Name}...");
                }

                await (options.Sources.Count == 0
                    ? Build(solution, options.NoBuild)
                    : Builder.BuildAsync(solution, options.NoBuild, options.Sources));
            }

            int code = report.BuildFailed ? ExitCode.BuildFailed
                : report.HasFindings || (options.NoBuild && !options.DryRun) ? ExitCode.ThingsToCheck
                : ExitCode.Success;
            result = ExitCode.Worst(result, code);
        }

        return result;
    }

    private static async Task CheckSdkAsync(SolutionPlan solution)
    {
        Version? version = await Builder.SdkVersionAsync(solution.Unit.Folder);

        if (version is null || version.Major < 10)
        {
            solution.Report.Add("NM0601", ".", version is null ? "No SDK resolves in this folder." : $"The folder resolves to {version}.");
        }
    }

    private void WriteReports(
        List<(SolutionPlan Solution, bool Blocked)> reports,
        Options options)
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);

        // one file when the user names it
        var named = new StringBuilder();

        foreach ((SolutionPlan solution, bool blocked) in reports)
        {
            MigrationReport report = solution.Report;

            if (blocked && !report.IsBlocked)
            {
                report.Add("NM0226", ".", "A solution that shares projects with this one is blocked.");
            }

            string text = MarkdownReport.Write(report, Version, today, Environment.NewLine);
            string? path = null;

            if (options.Report is not null)
            {
                named.Append(named.Length > 0 ? Environment.NewLine : "").Append(text);
                path = System.IO.Path.GetFullPath(options.Report);
            }
            else if (!blocked && !options.DryRun)
            {
                bool sharesFolder = reports.Count(r => Paths.Equal(r.Solution.Unit.Folder, solution.Unit.Folder)) > 1;
                path = System.IO.Path.Combine(solution.Unit.Folder, sharesFolder ? $"MIGRATION-REPORT.{report.Name}.md" : "MIGRATION-REPORT.md");
                File.WriteAllText(path, text);
            }

            Print(report, text, path, options);
        }

        if (options.Report is not null)
        {
            string path = System.IO.Path.GetFullPath(options.Report);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, named.ToString());
        }
    }

    private void Print(
        MigrationReport report,
        string text,
        string? path,
        Options options)
    {
        bool full = options.Verbosity == Verbosity.Detailed || (options.Verbosity == Verbosity.Normal && (options.DryRun || report.IsBlocked));

        if (full)
        {
            output.WriteLine();
            output.Write(text);
        }
        else
        {
            output.WriteLine($"{report.Name}: {MarkdownReport.Result(report)}");

            if (options.Verbosity == Verbosity.Normal)
            {
                foreach (IGrouping<string, ReportEntry> group in report.Entries
                    .Where(e => e.Severity is Severity.ToDo or Severity.WorthChecking)
                    .GroupBy(e => e.Code)
                    .OrderBy(g => g.First().Severity)
                    .ThenBy(g => g.Key, StringComparer.Ordinal))
                {
                    string kind = group.First().Severity == Severity.ToDo ? "To do" : "Check";
                    output.WriteLine($"  {kind,-5} {group.Key} {ReportCodes.Get(group.Key).Title} ({group.Count()})");
                }
            }
        }

        if (path is not null && options.Verbosity != Verbosity.Quiet)
        {
            output.WriteLine($"Report: {path}");
        }
    }

    private sealed class Progress(TextWriter writer) : IProgress<string>
    {
        public void Report(string value) => writer.WriteLine(value);
    }
}
