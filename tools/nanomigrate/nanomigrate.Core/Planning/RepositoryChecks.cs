// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Projects;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Planning;

/// <summary>
/// Findings about files around the solution and its projects. None of them is changed.
/// </summary>
public static partial class RepositoryChecks
{
    private static readonly string[] s_textExtensions = [".yml", ".yaml", ".ps1", ".psm1", ".sh", ".cmd", ".bat", ".md", ".json", ".props", ".targets"];

    public static void Check(
        SolutionUnit unit,
        IReadOnlyList<ProjectContext> projects,
        ChangeSet changes,
        string root,
        MigrationReport report)
    {
        MsBuildFiles(unit, projects, root, report);
        Mentions(unit, changes, root, report);
        OtherSolutions(unit, root, report);
        SolutionFilters(unit, report);

        report.HasFoldersToDelete |= projects.Any(p =>
            new[] { "packages", "bin", "obj" }.Any(f => Directory.Exists(Path.Combine(p.Old.Folder, f))))
            || Directory.Exists(Path.Combine(unit.Folder, "packages"));
    }

    private static void MsBuildFiles(
        SolutionUnit unit,
        IReadOnlyList<ProjectContext> projects,
        string root,
        MigrationReport report)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ProjectContext project in projects)
        {
            for (string? folder = project.Old.Folder; folder is not null; folder = Path.GetDirectoryName(folder))
            {
                foreach (string name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
                {
                    string file = Path.Combine(folder, name);

                    if (!File.Exists(file) || !seen.Add(file))
                    {
                        continue;
                    }

                    if (name == "Directory.Packages.props" && CentralManagement().IsMatch(TextFile.Read(file).Text))
                    {
                        report.Add("NM0225", Paths.Display(unit.Folder, file));
                    }
                    else
                    {
                        report.Add("NM0602", Paths.Display(unit.Folder, file));
                    }
                }

                if (Paths.Equal(folder, root))
                {
                    break;
                }
            }
        }
    }

    private static void Mentions(
        SolutionUnit unit,
        ChangeSet changes,
        string root,
        MigrationReport report)
    {
        var names = changes.Deletes
            .Where(d => Path.GetExtension(d).ToLowerInvariant() is ".nfproj" or ".sln" or ".nuspec")
            .Select(d => Path.GetFileName(d))
            .Distinct(Paths.Comparer)
            .ToList();

        if (names.Count == 0)
        {
            return;
        }

        var pattern = new Regex(@"(?<![\w.\-])(" + string.Join('|', names.Select(Regex.Escape)) + @")(?![\w\-])", RegexOptions.IgnoreCase);

        foreach (string file in TextFiles(root))
        {
            if (changes.IsDeleted(file) || Path.GetFileName(file).StartsWith("MIGRATION-REPORT", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var found = pattern.Matches(TextFile.Read(file).Text).Select(m => m.Value).Distinct(Paths.Comparer).ToList();

            if (found.Count > 0)
            {
                report.Add("NM0604", Paths.Display(unit.Folder, file), string.Join(", ", found.Select(f => $"`{f}`")));
            }
        }
    }

    private static IEnumerable<string> TextFiles(string folder)
    {
        foreach (string file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
        {
            if (s_textExtensions.Contains(Path.GetExtension(file), Paths.Comparer) && new FileInfo(file).Length < 1_000_000)
            {
                yield return file;
            }
        }

        foreach (string child in Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal))
        {
            // .github and similar folders have pipelines, so only these are skipped
            if (Path.GetFileName(child).ToLowerInvariant() is ".git" or ".vs" or "bin" or "obj" or "packages" or "node_modules")
            {
                continue;
            }

            foreach (string file in TextFiles(child))
            {
                yield return file;
            }
        }
    }

    private static void OtherSolutions(
        SolutionUnit unit,
        string root,
        MigrationReport report)
    {
        var migrated = unit.Projects.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string solution in Paths.Find(root, "*.sln*")
            .Where(s => Path.GetExtension(s).ToLowerInvariant() is ".sln" or ".slnx")
            .Where(s => !report.MigratedSolutions.Contains(s)))
        {
            string text = TextFile.Read(solution).Text;
            string folder = Path.GetDirectoryName(solution)!;

            foreach (Match match in ProjectPath().Matches(text))
            {
                if (migrated.Contains(Paths.Resolve(folder, match.Groups[1].Value)))
                {
                    report.Add("NM0301", Paths.Display(unit.Folder, solution), $"`{Path.GetFileName(match.Groups[1].Value.Replace('\\', '/'))}`");
                }
            }
        }
    }

    private static void SolutionFilters(
        SolutionUnit unit,
        MigrationReport report)
    {
        foreach (string filter in Paths.Find(unit.Folder, "*.slnf"))
        {
            report.Add("NM0302", Paths.Display(unit.Folder, filter));
        }
    }

    [GeneratedRegex(@"<ManagePackageVersionsCentrally[^>]*>\s*true\s*</", RegexOptions.IgnoreCase)]
    private static partial Regex CentralManagement();

    [GeneratedRegex("\"([^\"\\r\\n]+\\.nfproj)\"", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectPath();
}
