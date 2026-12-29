// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using nanoFramework.Tools.NanoMigrate.IO;

namespace nanoFramework.Tools.NanoMigrate.Projects.Rules;

/// <summary>
/// Removes the Compile items that the SDK adds by itself, and keeps out the files that weren't compiled.
/// </summary>
public sealed partial class CompileItemsRule : IProjectRule
{
    public Task ApplyAsync(ProjectContext context)
    {
        LegacyProject old = context.Old;

        if (context.SharesFolder)
        {
            context.New.SetProperty("EnableDefaultItems", "false");
            context.Report("NM0206");
        }
        else
        {
            foreach (string folder in context.NestedProjectFolders
                .Where(f => !context.NestedProjectFolders.Any(o => Paths.IsInside(o, f)))
                .Order(StringComparer.Ordinal))
            {
                string pattern = Paths.ForProject(old.Folder, folder) + @"\**";

                foreach (string type in new[] { "Compile", "None", "EmbeddedResource" })
                {
                    context.New.AddItem(NewProject.Item(type, "Remove", pattern));
                }
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<(XElement Element, string? Condition)>();

        foreach ((LegacyItem item, string path) in old.CompiledFiles())
        {
            if (!seen.Add(path + "|" + item.Condition))
            {
                continue;
            }

            if (!File.Exists(path))
            {
                context.Report("NM0227", $"`{item.Include}` is compiled and isn't there. It was left out.");
                continue;
            }

            context.Compiled.Add(path);

            if (context.Dropped.Contains(path))
            {
                continue;
            }

            var metadata = item.Metadata.Where(m => !(m.Key == "SubType" && m.Value == "Code")).ToList();
            bool isWildcard = item.Include.Contains('*') || item.Include.Contains('?');
            string relative = isWildcard ? Paths.ForProject(old.Folder, path) : item.Include;

            if (!context.IsGlobbed(path))
            {
                items.Add((NewProject.Item("Compile", "Include", relative, metadata), item.Condition));
            }
            else if (item.Condition is not null)
            {
                context.New.AddItem(NewProject.Item("Compile", "Remove", relative));
                items.Add((NewProject.Item("Compile", "Include", relative, metadata), item.Condition));
            }
            else if (metadata.Count > 0)
            {
                items.Add((NewProject.Item("Compile", "Update", relative, metadata), null));
            }
        }

        if (!context.SharesFolder)
        {
            RemoveFilesNotCompiled(context);
        }

        foreach ((XElement element, string? condition) in items)
        {
            context.New.AddItem(element, condition);
        }

        return Task.CompletedTask;
    }

    private static void RemoveFilesNotCompiled(ProjectContext context)
    {
        string folder = context.Old.Folder;
        HashSet<string> shared = SharedProjectFiles(context);
        var left = new List<string>();

        foreach (string file in Directory.EnumerateFiles(folder, "*.cs", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, MatchCasing = MatchCasing.CaseInsensitive })
            .Where(context.IsGlobbed)
            .Order(StringComparer.Ordinal))
        {
            if (context.Compiled.Contains(file))
            {
                continue;
            }

            context.New.AddItem(NewProject.Item("Compile", "Remove", Paths.ForProject(folder, file)));

            // a file of a shared project is compiled through its import
            if (!shared.Contains(file))
            {
                left.Add(Paths.Display(folder, file));
            }
        }

        if (left.Count > 0)
        {
            context.Report("NM0205", string.Join(", ", left.Select(f => $"`{f}`")));
            context.Done($"{left.Count} file(s) that weren't compiled before are still left out: {string.Join(", ", left.Select(f => $"`{f}`"))}.");
        }
    }

    internal static HashSet<string> SharedProjectFiles(ProjectContext context)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (XElement import in context.Old.Imports)
        {
            string? project = (string?)import.Attribute("Project");

            if (project?.EndsWith(".projitems", StringComparison.OrdinalIgnoreCase) != true)
            {
                continue;
            }

            string path = Paths.Resolve(context.Old.Folder, context.Old.Expand(project));

            if (!File.Exists(path))
            {
                continue;
            }

            foreach (Match match in SharedCompile().Matches(TextFile.Read(path).Text))
            {
                files.UnionWith(Paths.Expand(Path.GetDirectoryName(path)!, match.Groups[1].Value));
            }
        }

        return files;
    }

    [GeneratedRegex("""<Compile\s+Include="\$\(MSBuildThisFileDirectory\)([^"]+)"\s*""")]
    private static partial Regex SharedCompile();
}
