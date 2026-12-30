// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.VisualStudio.SolutionPersistence.Model;
using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Solutions;

namespace nanoFramework.Tools.NanoMigrate.Planning;

/// <summary>The tool can't start with what it was given.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>
/// A solution to migrate, or the projects that no solution has.
/// </summary>
public sealed class SolutionUnit
{
    public required string Name { get; init; }

    public required string Folder { get; init; }

    /// <summary>Null when there's no solution.</summary>
    public string? SolutionPath { get; init; }

    public SolutionModel? Model { get; init; }

    /// <summary>Full paths of the .nfproj files.</summary>
    public required List<string> Projects { get; init; }

    /// <summary>Entries of the solution that aren't on disk.</summary>
    public List<string> Missing { get; init; } = [];
}

/// <summary>
/// Finds what a path stands for.
/// </summary>
public static class Discovery
{
    public static async Task<IReadOnlyList<SolutionUnit>> FindAsync(
        string path,
        bool all)
    {
        path = Path.GetFullPath(path);

        if (File.Exists(path))
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".sln" or ".slnx" => [await OpenAsync(path)],
                ".nfproj" => [await ForProjectsAsync([path], Path.GetDirectoryName(path)!)],
                ".csproj" => [],
                _ => throw new UsageException($"{path} isn't a solution or a project."),
            };
        }

        if (!Directory.Exists(path))
        {
            throw new UsageException($"{path} doesn't exist.");
        }

        List<string> solutions = SolutionsIn(path);
        var units = new List<SolutionUnit>();

        foreach (string solution in solutions)
        {
            SolutionUnit unit = await OpenAsync(solution);

            if (unit.Projects.Count > 0)
            {
                units.Add(unit);
            }
        }

        if (units.Count > 1 && !all)
        {
            throw new UsageException(
                "There's more than one solution. Give one of them, or use --all:" + Environment.NewLine
                + string.Join(Environment.NewLine, units.Select(u => "  " + u.SolutionPath)));
        }

        if (units.Count > 0)
        {
            return units;
        }

        var projects = Paths.Find(path, "*.nfproj").ToList();

        return projects.Count == 0 ? [] : [await ForProjectsAsync(projects, path)];
    }

    /// <summary>Projects that are only migrated when no solution has them.</summary>
    private static async Task<SolutionUnit> ForProjectsAsync(
        List<string> projects,
        string folder)
    {
        string root = Git.FindRoot(folder) ?? Path.GetPathRoot(folder)!;

        for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            foreach (string solution in Directory.EnumerateFiles(current).Where(IsSolution))
            {
                SolutionUnit unit = await OpenAsync(solution);

                if (unit.Projects.Any(p => projects.Contains(p, Paths.Comparer)))
                {
                    throw new UsageException($"The project is part of a solution. Migrate the solution: {solution}");
                }
            }

            if (Paths.Equal(current, root))
            {
                break;
            }
        }

        return new SolutionUnit
        {
            Name = projects.Count == 1 ? Path.GetFileNameWithoutExtension(projects[0]) : Path.GetFileName(folder),
            Folder = folder,
            Projects = projects,
        };
    }

    private static List<string> SolutionsIn(string folder)
    {
        var solutions = Paths.Find(folder, "*.sln*").Where(IsSolution).ToList();

        return solutions;
    }

    private static bool IsSolution(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".sln" or ".slnx";

    public static async Task<SolutionUnit> OpenAsync(string path)
    {
        SolutionModel model;

        try
        {
            model = await SolutionFile.LoadAsync(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new UsageException($"{path} can't be read: {ex.Message}");
        }

        string folder = Path.GetDirectoryName(path)!;
        var projects = new List<string>();
        var missing = new List<string>();

        foreach (SolutionProjectModel project in model.SolutionProjects)
        {
            string full = Paths.Resolve(folder, project.FilePath);

            if (!File.Exists(full))
            {
                // a .slnx that already lists the new files isn't a problem
                missing.Add(project.FilePath);
            }
            else if (full.EndsWith(".nfproj", StringComparison.OrdinalIgnoreCase))
            {
                projects.Add(full);
            }
        }

        return new SolutionUnit
        {
            Name = Path.GetFileNameWithoutExtension(path),
            Folder = folder,
            SolutionPath = path,
            Model = model,
            Projects = projects,
            Missing = missing,
        };
    }
}
