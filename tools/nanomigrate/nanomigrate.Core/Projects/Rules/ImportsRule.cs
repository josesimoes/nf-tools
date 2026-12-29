// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Xml.Linq;
using nanoFramework.Tools.NanoMigrate.IO;

namespace nanoFramework.Tools.NanoMigrate.Projects.Rules;

/// <summary>
/// Imports, targets and other elements of the root.
/// </summary>
public sealed class ImportsRule : IProjectRule
{
    public Task ApplyAsync(ProjectContext context)
    {
        LegacyProject old = context.Old;

        foreach (XElement import in old.Imports)
        {
            string project = (string?)import.Attribute("Project") ?? "";

            if (project.EndsWith(".projitems", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(Paths.Resolve(old.Folder, old.Expand(project))))
                {
                    context.Report("NM0222", $"Shared project `{project}`");
                }

                context.New.SharedImports.Add(Copy(import));
            }
            else if (!IsReplaced(project))
            {
                context.New.Copied.Add(Copy(import));
                context.Report("NM0212", $"`{project}`");
            }
        }

        foreach (XElement element in old.Others)
        {
            string name = element.Name.LocalName;

            if (name == "ProjectExtensions"
                || (name == "Target" && (string?)element.Attribute("Name") == "EnsureNuGetPackageBuildImports"))
            {
                continue;
            }

            context.New.Copied.Add(Copy(element));
            string detail = (string?)element.Attribute("Name") ?? (string?)element.Attribute("TaskName") ?? "";
            context.Report("NM0213", $"`{name}` {detail}".TrimEnd());
        }

        return Task.CompletedTask;
    }

    private static XElement Copy(XElement element)
    {
        XElement copy = NewProject.Strip(element);

        foreach (XElement descendant in copy.DescendantsAndSelf())
        {
            foreach (XAttribute attribute in descendant.Attributes())
            {
                attribute.Value = PropertiesRule.Rename(attribute.Value)!;
            }
        }

        return copy;
    }

    /// <summary>Imports of the old project system and of packages.</summary>
    private static bool IsReplaced(string project)
    {
        string path = project.Replace('/', '\\');
        string file = path[(path.LastIndexOf('\\') + 1)..];

        return path.Contains("$(NanoFrameworkProjectSystemPath)", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("NFProjectSystem.", StringComparison.OrdinalIgnoreCase)
            || file is "Microsoft.Common.props" or "Microsoft.CSharp.targets"
            || IsPackageImport(path);
    }

    private static bool IsPackageImport(string path)
    {
        string[] parts = path.Split('\\');
        int index = Array.FindLastIndex(parts, p => Paths.Comparer.Equals(p, "packages"));

        // packages\<id>.<version>\build\<file>
        return index >= 0
            && index + 3 <= parts.Length - 1
            && parts[index + 2].StartsWith("build", StringComparison.OrdinalIgnoreCase);
    }
}
