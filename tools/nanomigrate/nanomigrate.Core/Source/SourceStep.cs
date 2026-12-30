// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using NuGet.Versioning;
using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Planning;
using nanoFramework.Tools.NanoMigrate.Projects;
using nanoFramework.Tools.NanoMigrate.Projects.Rules;

namespace nanoFramework.Tools.NanoMigrate.Source;

/// <summary>
/// Replaces old APIs in the source files of the projects. The meaning of the code is read with the old packages,
/// as far as they can be had.
/// </summary>
internal sealed class SourceStep
{
    private readonly MigrationContext _migration;
    private readonly Dictionary<string, Task<List<MetadataReference>>> _packages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<Compiled>> _projects = new(StringComparer.OrdinalIgnoreCase);
    private readonly DeclaredNames _solutionNames = [];

    private SourceStep(MigrationContext migration) => _migration = migration;

    private sealed record Compiled(
        CSharpCompilation Compilation,
        IReadOnlyList<(string Path, SyntaxTree Tree)> Files,
        DeclaredNames Names);

    public static async Task ApplyAsync(
        MigrationContext migration,
        IReadOnlyList<ProjectContext> projects)
    {
        var step = new SourceStep(migration);
        var compiled = new List<(ProjectContext Context, Compiled Code)>();

        foreach (ProjectContext context in projects)
        {
            Compiled code = await step.CompileAsync(context.Old.FilePath, []);
            compiled.Add((context, code));
        }

        // names of every project that was read, including the referenced ones
        foreach (Task<Compiled> project in step._projects.Values)
        {
            step._solutionNames.UnionWith((await project).Names);
        }

        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach ((ProjectContext context, Compiled code) in compiled)
        {
            foreach ((string path, SyntaxTree tree) in code.Files)
            {
                if (done.Add(path))
                {
                    step.Rewrite(context, code, path, tree);
                }
            }
        }
    }

    private void Rewrite(
        ProjectContext context,
        Compiled code,
        string path,
        SyntaxTree tree)
    {
        if (_migration.Changes.IsDeleted(path) || !Paths.IsInside(_migration.RootFolder, path))
        {
            return;
        }

        var rewriter = new SourceRewriter(code.Compilation.GetSemanticModel(tree), code.Names, _solutionNames, context.IsTest);
        RewriteResult result = rewriter.Run();

        if (result.Changes.Count == 0 && result.Left.Count == 0)
        {
            return;
        }

        // a project that stays in the old format can't use the new API
        LegacyProject? staying = _migration.UsersOf(path).FirstOrDefault(p => !_migration.ProjectPaths.Contains(p.FilePath));

        if (staying is not null && result.Changes.Count > 0)
        {
            context.Report("NM0703", $"`{staying.Name}` also compiles this file and isn't converted, so it wasn't changed.", path);
            return;
        }

        foreach ((string leftCode, int line, string message) in result.Left)
        {
            context.Findings.Add(leftCode, $"{context.Place(path)}:{line}", message);
        }

        if (result.ChecksIndexes)
        {
            context.Report("NM0702", place: path);
        }

        if (result.Changes.Count == 0)
        {
            return;
        }

        TextFile file = _migration.Changes.Read(path);
        string text = SourceText.From(file.Text).WithChanges(result.Changes.OrderBy(c => c.Span.Start).ThenBy(c => c.Span.Length)).ToString();

        _migration.Changes.Write(path, file.Encode(text));
        context.Report("NM0701", string.Join(", ", result.Done.Select(d => $"{d.Value} × `{d.Key}`")), path);
    }

    /// <summary>The code of a project as the old packages see it.</summary>
    private Task<Compiled> CompileAsync(
        string path,
        HashSet<string> parents)
    {
        if (!_projects.TryGetValue(path, out Task<Compiled>? project))
        {
            _projects[path] = project = BuildAsync(path, new HashSet<string>(parents, StringComparer.OrdinalIgnoreCase) { path });
        }

        return project;
    }

    private async Task<Compiled> BuildAsync(
        string path,
        HashSet<string> parents)
    {
        LegacyProject project = _migration.Load(path);

        IEnumerable<string> symbols = project.Properties
            .Where(p => string.Equals(p.Name, "DefineConstants", StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.Value.Split([';', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Where(s => !s.StartsWith("$(", StringComparison.Ordinal))
            .Concat(["DEBUG", "TRACE"])
            .Distinct();

        var options = new CSharpParseOptions(LanguageVersion.Preview, DocumentationMode.Parse, preprocessorSymbols: symbols);
        var files = new List<(string, SyntaxTree)>();
        var names = new DeclaredNames();

        IEnumerable<string> sources = project.CompiledFiles().Select(f => f.Path)
            .Concat(CompileItemsRule.SharedProjectFiles(new ProjectContext(project, _migration)))
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.Exists(f))
            .Distinct(Paths.Comparer);

        foreach (string source in sources)
        {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(TextFile.Read(source).Text, options, source);
            files.Add((source, tree));
            names.AddFrom(await tree.GetRootAsync());
        }

        var references = new List<MetadataReference>();

        foreach (PackageEntry package in project.Packages)
        {
            references.AddRange(await PackageAsync(package));
        }

        foreach (LegacyItem item in project.Items.Where(i => i.Type == "ProjectReference"))
        {
            string referenced = Paths.Resolve(project.Folder, project.Expand(item.Include));

            if (!referenced.EndsWith(".nfproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(referenced) || parents.Contains(referenced))
            {
                continue;
            }

            try
            {
                Compiled other = await CompileAsync(referenced, parents);
                references.Add(other.Compilation.ToMetadataReference());

                // the types of a referenced project are names of this one too
                names.UnionWith(other.Names);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                // the project itself is reported by the other rules
            }
        }

        var compilation = CSharpCompilation.Create(
            project.AssemblyName,
            files.Select(f => f.Item2),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

        return new Compiled(compilation, files, names);
    }

    private Task<List<MetadataReference>> PackageAsync(PackageEntry package)
    {
        string key = $"{package.Id}/{package.Version}";

        if (!_packages.TryGetValue(key, out Task<List<MetadataReference>>? references))
        {
            _packages[key] = references = LoadAsync();
        }

        return references;

        async Task<List<MetadataReference>> LoadAsync()
        {
            if (!NuGetVersion.TryParse(package.Version, out NuGetVersion? version))
            {
                return [];
            }

            var assemblies = await _migration.Resolver.Source.GetAssembliesAsync(package.Id, version);

            return [.. assemblies.Select(a => (MetadataReference)MetadataReference.CreateFromImage(a.Image))];
        }
    }
}
