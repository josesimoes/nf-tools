// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Xml.Linq;
using nanoFramework.Tools.NanoMigrate.IO;

namespace nanoFramework.Tools.NanoMigrate.Projects.Rules;

/// <summary>
/// Moves the values of AssemblyInfo.cs to the project and deletes the file. Runs before the Compile items.
/// </summary>
public sealed class AssemblyInfoRule : IProjectRule
{
    public Task ApplyAsync(ProjectContext context)
    {
        foreach (string path in context.Old.CompiledFiles()
            .Select(f => f.Path)
            .Where(p => Paths.Comparer.Equals(Path.GetFileName(p), "AssemblyInfo.cs") && File.Exists(p))
            .Distinct(Paths.Comparer)
            .ToList())
        {
            Apply(context, path);
        }

        return Task.CompletedTask;
    }

    private static void Apply(
        ProjectContext context,
        string path)
    {
        TextFile file = TextFile.Read(path);
        AssemblyInfoFile info = AssemblyInfoFile.Parse(file.Text);
        IReadOnlyCollection<LegacyProject> users = context.Migration.UsersOf(path);
        bool mixed = users.Any(u => u.IsTestProject != context.IsTest);

        if (info.CantMove || mixed)
        {
            if (!context.IsTest)
            {
                context.New.SetProperty("GenerateAssemblyInfo", "false");
            }

            context.Report("NM0217", place: path);
            return;
        }

        if (!context.IsTest)
        {
            Move(context, info);
        }

        if (info.NativeVersion is not null)
        {
            context.Report("NM0215", $"`{info.NativeVersion}`", path);
        }

        string? remaining = info.Remaining(keepFriends: context.IsTest);
        bool allMigrated = users.All(u => context.Migration.ProjectPaths.Contains(u.FilePath));

        if (!allMigrated)
        {
            // the file stays for the others, and the projects of this migration don't compile it
            context.Report("NM0609", place: path);
            context.Dropped.Add(path);
            Remove(context, path);
        }
        else if (remaining is null)
        {
            context.Migration.Changes.Delete(path);
            context.Dropped.Add(path);
            context.Done($"`{context.Place(path)}` deleted.");
        }
        else
        {
            if (remaining != file.Text)
            {
                context.Migration.Changes.Write(path, file.Encode(remaining));
            }

            context.Report("NM0216", place: path);
        }
    }

    private static void Remove(
        ProjectContext context,
        string path)
    {
        if (context.IsGlobbed(path))
        {
            context.New.AddItem(NewProject.Item("Compile", "Remove", Paths.ForProject(context.Old.Folder, path)));
        }
    }

    private static void Move(
        ProjectContext context,
        AssemblyInfoFile info)
    {
        bool nerdbank = context.UsesNerdbank;
        var moved = new List<string>();

        foreach ((string attribute, string property) in AssemblyInfoFile.Properties)
        {
            bool isVersion = attribute.EndsWith("Version", StringComparison.Ordinal);

            if ((isVersion && nerdbank) || !info.Values.TryGetValue(attribute, out string? value))
            {
                continue;
            }

            context.New.SetProperty(property, value);
            moved.Add(property);
        }

        if (!nerdbank && info.Values.TryGetValue("AssemblyVersion", out string? version) && version.Contains('*'))
        {
            context.New.SetProperty("Deterministic", "false");

            if (!info.Values.ContainsKey("AssemblyFileVersion"))
            {
                context.New.SetProperty("FileVersion", "1.0.0.0");
            }
        }

        foreach (FriendAssembly friend in info.Friends)
        {
            var item = new XElement("InternalsVisibleTo", new XAttribute("Include", friend.Name));

            if (friend.PublicKey is not null)
            {
                item.SetAttributeValue("Key", friend.PublicKey);
            }

            context.New.AddItem(item);
            moved.Add($"InternalsVisibleTo {friend.Name}");
        }

        if (moved.Count > 0)
        {
            context.Done("Assembly attributes moved to the project.");
        }
    }
}
