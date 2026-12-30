// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using System.Text.RegularExpressions;
using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Planning;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Building;

/// <summary>A hint for a build error.</summary>
public sealed record BuildHint(
    string[] Codes,
    string[] Contains,
    string Hint);

/// <summary>An error of the build.</summary>
public sealed record BuildError(
    string Code,
    string Message,
    string? File,
    int Line,
    string? Project);

/// <summary>
/// Restores and builds the result.
/// </summary>
public static partial class Builder
{
    private static readonly Lazy<BuildHint[]> s_hints = new(() =>
    {
        using Stream stream = typeof(Builder).Assembly.GetManifestResourceStream("BuildHints.json")!;

        return JsonSerializer.Deserialize<BuildHint[]>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    });

    public static string? HintFor(BuildError error) =>
        s_hints.Value.FirstOrDefault(h =>
            (h.Codes.Length == 0 || h.Codes.Contains(error.Code))
            && h.Contains.All(c => error.Message.Contains(c, StringComparison.Ordinal)))?.Hint;

    /// <returns>The version of the .NET SDK that the folder uses, or null when there's none.</returns>
    public static async Task<Version?> SdkVersionAsync(string folder)
    {
        var result = await ProcessRunner.RunAsync("dotnet", folder, "--version");

        return result is { ExitCode: 0 } && Version.TryParse(result.Value.Output.Trim().Split('-')[0], out Version? version)
            ? version
            : null;
    }

    /// <returns>True when a .NET SDK 10 or newer is installed.</returns>
    public static async Task<bool> HasSdkAsync()
    {
        var result = await ProcessRunner.RunAsync("dotnet", Path.GetTempPath(), "--list-sdks");

        return result is { ExitCode: 0 } && result.Value.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Any(l => int.TryParse(l.Split('.')[0], out int major) && major >= 10);
    }

    public static async Task BuildAsync(
        SolutionPlan plan,
        bool restoreOnly,
        IReadOnlyList<string>? sources = null)
    {
        MigrationReport report = plan.Report;
        string folder = plan.Unit.Folder;
        var built = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<BuildError>();
        bool failed = false;

        foreach (string target in plan.BuildTargets)
        {
            List<string> arguments = restoreOnly
                ? ["restore", target]
                : ["build", target, "-c", "Release"];
            arguments.AddRange(["-nodeReuse:false", "-tl:off", "-v:minimal"]);

            foreach (string source in sources ?? [])
            {
                arguments.Add($"-p:RestoreAdditionalProjectSources={source}");
            }

            var result = await ProcessRunner.RunAsync("dotnet", folder, [.. arguments]);
            string output = result?.Output ?? "error : the dotnet command isn't installed";

            failed |= result is not { ExitCode: 0 };
            errors.AddRange(ParseErrors(output));
            built.UnionWith(BuiltProject().Matches(output).Select(m => m.Groups[1].Value));
        }

        foreach (BuildError error in errors.DistinctBy(e => (e.Code, e.Message, e.File, e.Line)))
        {
            string? file = error.File ?? error.Project;
            string place = file is null || !Path.IsPathRooted(file) ? "." : Paths.Display(folder, file) + (error.Line > 0 ? $":{error.Line}" : "");

            if (error.Code.StartsWith("NU", StringComparison.Ordinal))
            {
                report.Add("NM0108", place, $"`{error.Code}`: {error.Message}");
            }
            else if (HintFor(error) is { } hint)
            {
                report.Add("NM0901", place, $"`{error.Code}`: {error.Message} **Hint:** {hint}");
            }
            else
            {
                report.Add("NM0900", place, $"`{error.Code}`: {error.Message}");
            }
        }

        if (failed && errors.Count == 0)
        {
            report.Add("NM0900", ".", "The build failed without an error that the tool can read. Run `dotnet build` to see it.");
        }

        report.BuildFailed = failed;
        report.BuildSkipped = restoreOnly;

        if (!restoreOnly)
        {
            var failedProjects = errors
                .Where(e => e.Project is not null)
                .Select(e => Path.GetFileNameWithoutExtension(e.Project!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            report.ProjectsBuilt = !failed
                ? report.Projects.Count
                : report.Projects.Count(p => built.Contains(p.Name) && !failedProjects.Contains(p.Name));
        }
    }

    internal static IEnumerable<BuildError> ParseErrors(string output)
    {
        foreach (string line in output.Split('\n'))
        {
            Match match = ErrorLine().Match(line.TrimEnd('\r'));

            if (!match.Success)
            {
                continue;
            }

            string origin = match.Groups["origin"].Value.Trim();
            Match location = Location().Match(origin);

            yield return new BuildError(
                match.Groups["code"].Value,
                match.Groups["message"].Value.Trim(),
                location.Success ? location.Groups[1].Value : Path.IsPathRooted(origin) ? origin : null,
                location.Success ? int.Parse(location.Groups[2].Value) : 0,
                match.Groups["project"].Success ? match.Groups["project"].Value.Split("::")[0] : null);
        }
    }

    [GeneratedRegex(@"^\s*(?<origin>.*?)\s*:\s*(?:\w+ )?error (?<code>[A-Z]+\d+)\s*:\s*(?<message>.*?)(?:\s*\[(?<project>[^\]\[]+proj[^\]]*)\])?\s*$")]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"^(.*)\((\d+)(?:,\d+)*\)$")]
    private static partial Regex Location();

    // "  Name -> C:\path\Name.dll"
    [GeneratedRegex(@"^\s*(\S.*?) -> ", RegexOptions.Multiline)]
    private static partial Regex BuiltProject();
}
