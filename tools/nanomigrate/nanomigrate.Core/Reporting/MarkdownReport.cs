// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;

namespace nanoFramework.Tools.NanoMigrate.Reporting;

/// <summary>
/// The report of one solution as Markdown.
/// </summary>
public static class MarkdownReport
{
    public static string Write(
        MigrationReport report,
        string toolVersion,
        DateOnly date,
        string newLine = "\n")
    {
        var text = new StringBuilder();

        text.AppendLine($"# Migration report: {report.Name}").AppendLine();
        text.AppendLine($"**{Result(report)}**").AppendLine();
        Counts(report, text);
        text.AppendLine().AppendLine($"nanomigrate {toolVersion}, {date:yyyy-MM-dd}.").AppendLine();

        Section(text, report, "Blocked", Severity.Blocker);
        Section(text, report, "To do", Severity.ToDo);
        Section(text, report, "Worth checking", Severity.WorthChecking);

        if (!report.IsBlocked)
        {
            Packages(report, text);
            Done(report, text);
        }

        NextSteps(report, text);

        return text.ToString().ReplaceLineEndings(newLine).TrimEnd() + newLine;
    }

    public static string Result(MigrationReport report)
    {
        if (report.IsBlocked)
        {
            return "Blocked. Nothing was changed.";
        }

        if (report.DryRun)
        {
            return "Dry run. Nothing was changed.";
        }

        if (report.BuildFailed)
        {
            int failing = report.Projects.Count - (report.ProjectsBuilt ?? 0);

            return report.BuildSkipped ? "Migrated, but the packages don't restore."
                : failing <= 1 ? "Migrated, but the build fails."
                : $"Migrated, but {failing} projects don't build yet.";
        }

        return report.BuildSkipped ? "Migrated. Not built."
            : report.HasFindings ? "Migrated and built. There are things to check."
            : "Migrated and built.";
    }

    private static void Counts(
        MigrationReport report,
        StringBuilder text)
    {
        string converted = report.IsBlocked ? $"{report.Projects.Count} found"
            : report.DryRun ? $"{report.Projects.Count} to convert"
            : report.ProjectsBuilt is { } built ? $"{report.Projects.Count} converted, {built} build"
            : $"{report.Projects.Count} converted";

        text.AppendLine("| | |").AppendLine("|:--|:--|");
        text.AppendLine($"| Projects | {converted} |");

        if (report.NuspecsMoved > 0)
        {
            text.AppendLine($"| Nuspecs | {report.NuspecsMoved} moved into the projects |");
        }

        text.AppendLine($"| Packages | {report.Packages.Where(p => p.IsChange).Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()} updated |");

        if (report.IsBlocked)
        {
            text.AppendLine($"| Blockers | {Codes(report, Severity.Blocker)} |");
        }

        text.AppendLine($"| To do | {Codes(report, Severity.ToDo)} |");
        text.AppendLine($"| Worth checking | {Codes(report, Severity.WorthChecking)} |");
    }

    private static int Codes(
        MigrationReport report,
        Severity severity) =>
        report.Entries.Where(e => e.Severity == severity).Select(e => e.Code).Distinct().Count();

    private static void Section(
        StringBuilder text,
        MigrationReport report,
        string title,
        Severity severity)
    {
        var groups = report.Entries
            .Where(e => e.Severity == severity)
            .GroupBy(e => e.Code)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        if (groups.Count == 0)
        {
            return;
        }

        text.AppendLine($"## {title}").AppendLine();

        foreach (IGrouping<string, ReportEntry> group in groups)
        {
            ReportCode code = ReportCodes.Get(group.Key);
            text.AppendLine($"### {code.Code}: {code.Title}").AppendLine();
            text.AppendLine(code.Explanation).AppendLine();

            foreach (ReportEntry entry in group.OrderBy(e => e.Place, StringComparer.Ordinal).ThenBy(e => e.Detail, StringComparer.Ordinal))
            {
                string place = entry.Place == "." ? "" : $"`{entry.Place}`";
                string line = string.Join(": ", new[] { place, entry.Detail }.Where(p => p.Length > 0));

                if (line.Length > 0)
                {
                    text.AppendLine($"- {line}");
                }
            }

            if (code.Hint.Length > 0)
            {
                text.AppendLine().AppendLine($"**What to do:** {code.Hint}");
            }

            text.AppendLine();
        }
    }

    private static void Packages(
        MigrationReport report,
        StringBuilder text)
    {
        var changes = report.Packages
            .Where(p => p.IsChange)
            .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Before, StringComparer.Ordinal)
            .ToList();
        int unchanged = report.Packages.Where(p => !p.IsChange).Select(p => p.Id)
            .Except(changes.Select(p => p.Id), StringComparer.OrdinalIgnoreCase)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        if (changes.Count == 0 && unchanged == 0)
        {
            return;
        }

        text.AppendLine("## Packages").AppendLine();

        if (changes.Count > 0)
        {
            text.AppendLine("| Package | Before | Now |").AppendLine("|:--|:--|:--|");

            foreach (PackageChange change in changes)
            {
                string now = change.After == "Removed" || change.After.StartsWith("Replaced", StringComparison.Ordinal)
                    ? string.Join(". ", new[] { change.After, change.Note }.Where(p => p.Length > 0))
                    : change.Note.Length > 0 ? $"{change.After} ({char.ToLowerInvariant(change.Note[0])}{change.Note[1..]})" : change.After;

                text.AppendLine($"| {change.Id} | {change.Before} | {now} |");
            }

            text.AppendLine();
        }

        if (unchanged > 0)
        {
            text.AppendLine(unchanged == 1 ? "1 other package didn't change." : $"{unchanged} other packages didn't change.").AppendLine();
        }
    }

    private static void Done(
        MigrationReport report,
        StringBuilder text)
    {
        var source = report.Entries.Where(e => e.Severity == Severity.Done).ToList();

        if (report.Projects.Count == 0 && source.Count == 0)
        {
            return;
        }

        text.AppendLine(report.DryRun ? "## What would be done" : "## What was done").AppendLine();

        foreach (ProjectSummary project in report.Projects.OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase))
        {
            text.AppendLine($"### {project.Name}").AppendLine();

            foreach (string action in project.Actions)
            {
                text.AppendLine($"- {action}");
            }

            text.AppendLine();
        }

        if (source.Count > 0)
        {
            text.AppendLine($"### {ReportCodes.Get("NM0701").Code}: {ReportCodes.Get("NM0701").Title}").AppendLine();

            foreach (ReportEntry entry in source.OrderBy(e => e.Place, StringComparer.Ordinal))
            {
                text.AppendLine($"- `{entry.Place}`: {entry.Detail}");
            }

            text.AppendLine();
        }
    }

    private static void NextSteps(
        MigrationReport report,
        StringBuilder text)
    {
        var steps = new List<string>();
        string target = report.BuildTarget.Length > 0 ? $" {report.BuildTarget}" : "";

        if (report.IsBlocked)
        {
            steps.Add("Fix the items under \"Blocked\", then run nanomigrate again.");
        }
        else
        {
            if (report.DryRun)
            {
                steps.Add("Run nanomigrate without `--dry-run`.");
            }

            if (report.Entries.Any(e => e.Severity == Severity.ToDo))
            {
                steps.Add("Fix the items under \"To do\".");
            }

            steps.Add(report.HasTests
                ? $"Build, then run the tests: `dotnet test{target} -c Release`"
                : $"Build: `dotnet build{target} -c Release`");
            steps.Add("Update your devices to v2 firmware, and test the application on it. The tool doesn't check if the package versions match your firmware.");

            if (report.HasFoldersToDelete)
            {
                steps.Add("Delete the old `packages`, `bin` and `obj` folders.");
            }
        }

        text.AppendLine("## Next steps").AppendLine();

        for (int i = 0; i < steps.Count; i++)
        {
            text.AppendLine($"{i + 1}. {steps[i]}");
        }
    }
}
