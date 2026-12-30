// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Packages;
using nanoFramework.Tools.NanoMigrate.Projects;

namespace nanoFramework.Tools.NanoMigrate.Planning;

/// <summary>
/// What the projects that are migrated together share.
/// </summary>
public sealed class MigrationContext
{
    private readonly Dictionary<string, LegacyProject?> _projects = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<LegacyProject>>? _assemblyInfoUsers;

    public MigrationContext(
        PackageResolver resolver,
        string baseFolder,
        string rootFolder,
        IEnumerable<string> projectPaths)
    {
        Resolver = resolver;
        BaseFolder = baseFolder;
        RootFolder = rootFolder;
        ProjectPaths = new HashSet<string>(projectPaths, StringComparer.OrdinalIgnoreCase);
    }

    public PackageResolver Resolver { get; }

    /// <summary>Folder of the solution. Places in the report are relative to it.</summary>
    public string BaseFolder { get; }

    /// <summary>Root of the repository, or the solution folder.</summary>
    public string RootFolder { get; }

    /// <summary>The .nfproj files of this migration.</summary>
    public HashSet<string> ProjectPaths { get; }

    public ChangeSet Changes { get; } = new();

    public bool HasTests { get; set; }

    /// <summary>Reads a project once.</summary>
    public LegacyProject Load(string path)
    {
        if (!_projects.TryGetValue(path, out LegacyProject? project) || project is null)
        {
            project = LegacyProject.Load(path);
            _projects[path] = project;
        }

        return project;
    }

    /// <summary>The old projects of the repository that compile an AssemblyInfo.cs file.</summary>
    public IReadOnlyCollection<LegacyProject> UsersOf(string assemblyInfo)
    {
        if (_assemblyInfoUsers is null)
        {
            _assemblyInfoUsers = new(StringComparer.OrdinalIgnoreCase);

            foreach (string path in Paths.Find(RootFolder, "*.nfproj").Concat(ProjectPaths).Distinct(Paths.Comparer))
            {
                LegacyProject project;

                try
                {
                    project = Load(path);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    continue;
                }

                foreach ((_, string file) in project.CompiledFiles()
                    .Where(f => Paths.Comparer.Equals(Path.GetFileName(f.Path), "AssemblyInfo.cs")))
                {
                    if (!_assemblyInfoUsers.TryGetValue(file, out List<LegacyProject>? users))
                    {
                        _assemblyInfoUsers[file] = users = [];
                    }

                    if (!users.Contains(project))
                    {
                        users.Add(project);
                    }
                }
            }
        }

        return _assemblyInfoUsers.TryGetValue(assemblyInfo, out List<LegacyProject>? found) ? found : [];
    }
}
