// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using nanoFramework.Tools.NanoMigrate.IO;

namespace nanoFramework.Tools.NanoMigrate.Projects.Rules;

/// <summary>
/// The run settings of a test project.
/// </summary>
public sealed partial class TestProjectRule : IProjectRule
{
    public Task ApplyAsync(ProjectContext context)
    {
        if (!context.IsTest)
        {
            return Task.CompletedTask;
        }

        context.Report("NM0510", $"`{context.Old.Name}`");
        context.Migration.HasTests = true;

        bool previewSdk = context.New.PackageReferences.Any(r =>
            (string?)r.Attribute("Include") == "nanoFramework.Test.Sdk" && ((string)r.Attribute("Version")!).Contains('-'));

        string? configured = context.Old.Property("RunSettingsFilePath");
        string? path = configured is null ? FindAbove(context) : ResolveConfigured(context, configured);

        // a file from the project template that the project doesn't name
        if (configured is null && path is null && File.Exists(Path.Combine(context.Old.Folder, "nano.runsettings")))
        {
            configured = @"$(MSBuildProjectDirectory)\nano.runsettings";
            path = Path.Combine(context.Old.Folder, "nano.runsettings");
        }

        if (path is null || !File.Exists(path))
        {
            if (previewSdk)
            {
                context.Report("NM0504");
            }

            return Task.CompletedTask;
        }

        if (configured is not null && !Paths.Comparer.Equals(Path.GetFileName(path), ".runsettings"))
        {
            context.New.SetProperty("RunSettingsFilePath", configured);
            context.Report("NM0502", $"`{context.Place(path)}`");
        }

        TextFile file = context.Migration.Changes.Read(path);
        string text = Update(file.Text, previewSdk, file.NewLine);

        if (LocalClr().IsMatch(Comment().Replace(text, "")))
        {
            context.Report("NM0503", place: path);
        }

        if (text != file.Text)
        {
            context.Migration.Changes.Write(path, file.Encode(text));
            context.Done($"`{context.Place(path)}` updated for the new Test SDK.");
        }

        return Task.CompletedTask;
    }

    private static string? ResolveConfigured(
        ProjectContext context,
        string value)
    {
        string expanded = context.Old.Expand(value)
            .Replace("$(SolutionDir)", Path.TrimEndingDirectorySeparator(context.Migration.BaseFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        return expanded.Contains("$(", StringComparison.Ordinal) ? null : Paths.Resolve(context.Old.Folder, expanded);
    }

    private static string? FindAbove(ProjectContext context)
    {
        for (string? folder = context.Old.Folder; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            string candidate = Path.Combine(folder, ".runsettings");

            if (File.Exists(candidate))
            {
                return candidate;
            }

            if (Paths.Equal(folder, context.Migration.RootFolder))
            {
                break;
            }
        }

        return null;
    }

    internal static string Update(
        string text,
        bool previewSdk,
        string newLine)
    {
        text = TargetFramework().Replace(text, "${1}net10.0${3}");

        if (!previewSdk)
        {
            return text;
        }

        foreach (string setting in new[] { "UsePreviewClr", "UsePreviewNanoClr" })
        {
            var element = new Regex($@"<{setting}>[^<]*</{setting}>", RegexOptions.IgnoreCase);
            string value = $"<{setting}>True</{setting}>";

            // a commented out element doesn't count
            Match? match = element.Matches(text).FirstOrDefault(m => !Comment().Matches(text).Any(c => m.Index > c.Index && m.Index < c.Index + c.Length));

            if (match is not null)
            {
                text = text[..match.Index] + value + text[(match.Index + match.Length)..];
                continue;
            }

            Match close = AdapterEnd().Match(text);

            if (close.Success)
            {
                string indent = close.Groups[1].Value;
                text = text.Insert(close.Index, $"{indent}    {value}{newLine}");
            }
            else
            {
                int end = text.LastIndexOf("</RunSettings>", StringComparison.OrdinalIgnoreCase);

                if (end >= 0)
                {
                    text = text.Insert(end, $"   <nanoFrameworkAdapter>{newLine}       {value}{newLine}   </nanoFrameworkAdapter>{newLine}");
                }
            }
        }

        return text;
    }

    [GeneratedRegex(@"(<TargetFrameworkVersion>)([^<]*)(</TargetFrameworkVersion>)", RegexOptions.IgnoreCase)]
    private static partial Regex TargetFramework();

    [GeneratedRegex(@"(?<=\n)([ \t]*)</nanoFrameworkAdapter>", RegexOptions.IgnoreCase)]
    private static partial Regex AdapterEnd();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"<PathToLocalCLRInstance>\s*[^<\s]", RegexOptions.IgnoreCase)]
    private static partial Regex LocalClr();
}
