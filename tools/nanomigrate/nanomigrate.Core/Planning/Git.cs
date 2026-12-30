// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Planning;

/// <summary>
/// The tool has no undo, so it warns when version control can't bring everything back.
/// </summary>
public static class Git
{
    /// <summary>Folder that has the .git folder or file, or null.</summary>
    public static string? FindRoot(string folder)
    {
        for (string? current = Path.GetFullPath(folder); current is not null; current = Path.GetDirectoryName(current))
        {
            string git = Path.Combine(current, ".git");

            if (Directory.Exists(git) || File.Exists(git))
            {
                return current;
            }
        }

        return null;
    }

    public static async Task CheckAsync(
        string folder,
        IReadOnlyCollection<string> deletes,
        MigrationReport report,
        string baseFolder)
    {
        string? root = FindRoot(folder);

        if (root is null)
        {
            report.Add("NM0606", ".", "The folder isn't in a git repository.");
            return;
        }

        var status = await ProcessRunner.RunAsync("git", root, "status", "--porcelain");

        if (status is not { ExitCode: 0 })
        {
            report.Add("NM0606", ".", "git isn't installed, or can't read the repository.");
            return;
        }

        if (status.Value.Output.Trim().Length > 0)
        {
            report.Add("NM0607", ".");
        }

        var tracked = await ProcessRunner.RunAsync("git", root, "ls-files", "-z");

        if (tracked is { ExitCode: 0 })
        {
            var files = new HashSet<string>(
                tracked.Value.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(f => Path.GetFullPath(f, root)),
                StringComparer.OrdinalIgnoreCase);

            foreach (string file in deletes.Where(d => !files.Contains(d)).Order(StringComparer.Ordinal))
            {
                report.Add("NM0608", Paths.Display(baseFolder, file));
            }
        }
    }
}
