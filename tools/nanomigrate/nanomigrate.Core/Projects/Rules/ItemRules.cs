// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Packages;

namespace nanoFramework.Tools.NanoMigrate.Projects.Rules;

/// <summary>
/// None and Content items.
/// </summary>
public sealed class ContentItemsRule : IProjectRule
{
    public Task ApplyAsync(ProjectContext context)
    {
        LegacyProject old = context.Old;

        foreach (LegacyItem item in old.Items.Where(i => i.Type is "None" or "Content"))
        {
            string file = Path.GetFileName(item.Include.Replace('\\', '/'));

            if (IsReplaced(file))
            {
                continue;
            }

            var metadata = item.Metadata.Where(m => !(m.Key == "SubType" && m.Value == "Designer")).ToList();
            bool wildcard = item.Include.Contains('*') || item.Include.Contains('?');
            bool globbed = !wildcard && context.IsGlobbed(Paths.Resolve(old.Folder, old.Expand(item.Include)));

            if (!globbed)
            {
                context.New.AddItem(NewProject.Item(item.Type, "Include", item.Include, metadata), item.Condition);
            }
            else if (metadata.Count > 0)
            {
                if (item.Type == "None")
                {
                    context.New.AddItem(NewProject.Item("None", "Update", item.Include, metadata), item.Condition);
                }
                else
                {
                    context.New.AddItem(NewProject.Item("None", "Remove", item.Include), item.Condition);
                    context.New.AddItem(NewProject.Item("Content", "Include", item.Include, metadata), item.Condition);
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>Files that the migration deletes or replaces.</summary>
    private static bool IsReplaced(string file) =>
        Paths.Comparer.Equals(file, "packages.config")
        || (file.StartsWith("packages.", StringComparison.OrdinalIgnoreCase) && file.EndsWith(".config", StringComparison.OrdinalIgnoreCase))
        || Paths.Comparer.Equals(file, "packages.lock.json")
        || file.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Reference items: the ones of packages go, the others stay.
/// </summary>
public sealed class ReferenceRule : IProjectRule
{
    public Task ApplyAsync(ProjectContext context)
    {
        LegacyProject old = context.Old;

        foreach (LegacyItem item in old.Items.Where(i => i.Type == "Reference"))
        {
            string? hint = item.Get("HintPath");

            if (hint is not null && PackageFolder(hint) is { } folder)
            {
                if (!old.Packages.Any(p => IsFolderOf(folder, p.Id)))
                {
                    context.Report("NM0209", $"`{item.Include.Split(',')[0]}` from `{folder}`");
                }

                continue;
            }

            context.New.AddItem(NewProject.Item("Reference", "Include", item.Include, item.Metadata), item.Condition);
            context.Report("NM0208", $"`{item.Include.Split(',')[0]}`");

            if (hint is not null && IsOldFormat(Path.ChangeExtension(Paths.Resolve(old.Folder, old.Expand(hint)), ".pe")))
            {
                context.Report("NM0101", $"`{hint}` is a file in the old format. Replace it.");
            }
        }

        return Task.CompletedTask;
    }

    private static string? PackageFolder(string hintPath)
    {
        string[] parts = hintPath.Split('\\', '/');
        int index = Array.FindIndex(parts, p => Paths.Comparer.Equals(p, "packages"));

        return index >= 0 && index + 1 < parts.Length - 1 ? parts[index + 1] : null;
    }

    private static bool IsFolderOf(
        string folder,
        string id) =>
        folder.Length > id.Length + 1
        && folder.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase)
        && char.IsAsciiDigit(folder[id.Length + 1]);

    private static bool IsOldFormat(string pe)
    {
        if (!File.Exists(pe))
        {
            return false;
        }

        using FileStream stream = File.OpenRead(pe);
        Span<byte> marker = stackalloc byte[6];

        return stream.ReadAtLeast(marker, marker.Length, false) == marker.Length && marker.SequenceEqual("NFMRK1"u8);
    }
}

/// <summary>
/// ProjectReference items point to the new project files.
/// </summary>
public sealed class ProjectReferenceRule : IProjectRule
{
    public Task ApplyAsync(ProjectContext context)
    {
        LegacyProject old = context.Old;

        foreach (LegacyItem item in old.Items.Where(i => i.Type == "ProjectReference"))
        {
            string target = Paths.Resolve(old.Folder, old.Expand(item.Include));
            string include = item.Include;

            // a project that was migrated before has the new name
            bool migrated = !File.Exists(target)
                && target.EndsWith(".nfproj", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.ChangeExtension(target, ".csproj"));

            if (migrated)
            {
                include = include[..^".nfproj".Length] + ".csproj";
            }
            else if (!File.Exists(target))
            {
                context.Report("NM0222", $"Project `{item.Include}`");
                continue;
            }

            if (!migrated && target.EndsWith(".nfproj", StringComparison.OrdinalIgnoreCase))
            {
                if (!context.Migration.ProjectPaths.Contains(target))
                {
                    context.Report("NM0224", $"`{item.Include}`");
                }

                include = include[..^".nfproj".Length] + ".csproj";
            }

            var metadata = item.Metadata.Where(m => m.Key is not ("Project" or "Name"));
            context.New.ProjectReferences.Add(NewProject.Item("ProjectReference", "Include", include, metadata));

            if (item.Condition is not null)
            {
                context.New.ProjectReferences[^1].SetAttributeValue("Condition", item.Condition);
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// The items of the old metadata processor, and the items the tool doesn't know.
/// </summary>
public sealed class OtherItemsRule : IProjectRule
{
    private static readonly HashSet<string> s_handled =
        ["Compile", "None", "Content", "EmbeddedResource", "Reference", "ProjectReference", "Folder", "ProjectCapability"];

    public Task ApplyAsync(ProjectContext context)
    {
        var excluded = new List<string>();

        foreach (LegacyItem item in context.Old.Items.Where(i => !s_handled.Contains(i.Type)))
        {
            switch (item.Type)
            {
                case "NFMDP_PE_ExcludeClassByName":
                    excluded.Add(item.Include);
                    break;

                case "NFMDP_PE_LoadHints":
                    context.Report("NM0211", $"`{item.Include}`");
                    break;

                default:
                    var copy = NewProject.Strip(item.Element);

                    if (!context.New.Copied.Any(c => c.Name == "ItemGroup" && c.Elements().Any(e => e.ToString() == copy.ToString())))
                    {
                        var group = new System.Xml.Linq.XElement("ItemGroup", copy);

                        if ((string?)item.Element.Parent?.Attribute("Condition") is { } condition)
                        {
                            group.SetAttributeValue("Condition", PropertiesRule.Rename(condition));
                        }

                        context.New.Copied.Add(group);
                        context.Report("NM0214", $"`{item.Type}` `{item.Include}`");
                    }

                    break;
            }
        }

        // the metadata processor excludes ThisAssembly by itself
        excluded.RemoveAll(e => e == "ThisAssembly" || e.EndsWith(".ThisAssembly", StringComparison.Ordinal));

        if (excluded.Count > 0)
        {
            context.Report("NM0210", string.Join(", ", excluded.Select(e => $"`{e}`")));
        }

        return Task.CompletedTask;
    }
}
