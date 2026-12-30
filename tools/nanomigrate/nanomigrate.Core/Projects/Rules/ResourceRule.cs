// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using nanoFramework.Tools.NanoMigrate.IO;

namespace nanoFramework.Tools.NanoMigrate.Projects.Rules;

/// <summary>
/// EmbeddedResource items, and the namespace of the resource designer files.
/// </summary>
public sealed class ResourceRule : IProjectRule
{
    private const string _designerGenerator = "nFResXFileCodeGenerator";

    public Task ApplyAsync(ProjectContext context)
    {
        LegacyProject old = context.Old;
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (LegacyItem item in old.Items.Where(i => i.Type == "EmbeddedResource"))
        {
            string path = Paths.Resolve(old.Folder, old.Expand(item.Include));
            listed.Add(path);

            if (!File.Exists(path))
            {
                context.Report("NM0227", $"`{item.Include}` is embedded and isn't there. It was left out.");
                continue;
            }

            bool isResx = item.Include.EndsWith(".resx", StringComparison.OrdinalIgnoreCase);

            if (isResx && context.IsGlobbed(path))
            {
                if (item.Condition is not null)
                {
                    context.New.AddItem(NewProject.Item("EmbeddedResource", "Remove", item.Include));
                    context.New.AddItem(NewProject.Item("EmbeddedResource", "Include", item.Include, item.Metadata), item.Condition);
                }
                else if (item.Metadata.Count > 0)
                {
                    context.New.AddItem(NewProject.Item("EmbeddedResource", "Update", item.Include, item.Metadata));
                }
            }
            else
            {
                context.New.AddItem(NewProject.Item("EmbeddedResource", "Include", item.Include, item.Metadata), item.Condition);
            }

            if (isResx && item.Get("Generator") == _designerGenerator && context.New.GetProperty("NanoGenerateResourceDesigner") is null)
            {
                CheckDesigner(context, item, path);
            }
        }

        if (!context.SharesFolder)
        {
            foreach (string file in Paths.Find(old.Folder, "*.resx").Where(f => context.IsGlobbed(f) && !listed.Contains(f)))
            {
                string relative = Paths.ForProject(old.Folder, file);
                context.New.AddItem(NewProject.Item("EmbeddedResource", "Remove", relative));
                context.Report("NM0205", $"`{Paths.Display(old.Folder, file)}`");
            }
        }

        return Task.CompletedTask;
    }

    private static void CheckDesigner(
        ProjectContext context,
        LegacyItem item,
        string resx)
    {
        string name = item.Get("LastGenOutput") is { Length: > 0 } output ? output : Path.GetFileNameWithoutExtension(resx) + ".Designer.cs";
        string designer = Paths.Resolve(Path.GetDirectoryName(resx)!, name);

        if (!File.Exists(designer))
        {
            return;
        }

        string? actual = CSharpSyntaxTree.ParseText(TextFile.Read(designer).Text)
            .GetRoot().DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString();
        string expected = ExpectedNamespace(context.Old, resx, item.Get("Link"));

        if (actual is not null && actual != expected)
        {
            context.New.SetProperty("NanoGenerateResourceDesigner", "false");
            context.Report("NM0207", $"`{actual}` in the file, `{expected}` by the SDK", designer);
        }
    }

    /// <summary>The namespace that the SDK uses: the root namespace plus the folder.</summary>
    internal static string ExpectedNamespace(
        LegacyProject project,
        string resx,
        string? link)
    {
        string relative = link ?? Paths.ForProject(project.Folder, resx);
        IEnumerable<string> folders = relative.Replace('\\', '/').Split('/').SkipLast(1)
            .Where(f => f != "..")
            .SelectMany(f => f.Split('.'))
            .Select(f => new string([.. f.Select(c => SyntaxFacts.IsIdentifierPartCharacter(c) ? c : '_')]))
            .Select(f => f.Length > 0 && !SyntaxFacts.IsIdentifierStartCharacter(f[0]) ? "_" + f : f);

        return string.Join('.', new[] { project.RootNamespace }.Concat(folders).Where(p => p.Length > 0));
    }
}
