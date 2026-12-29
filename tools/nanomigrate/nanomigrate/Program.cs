// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.CommandLine;
using System.Text;

namespace nanoFramework.Tools.NanoMigrate;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // ensure console output supports UTF-8
        Console.OutputEncoding = Encoding.UTF8;

        var path = new Argument<string>("path")
        {
            Description = "A .sln, a .nfproj or a folder. Defaults to the current folder.",
            DefaultValueFactory = _ => ".",
        };
        var preview = new Option<bool>("--preview") { Description = "Take the newest package version, even if it's a preview." };
        var dryRun = new Option<bool>("--dry-run") { Description = "Work everything out and print the report. Write nothing." };
        var all = new Option<bool>("--all") { Description = "Migrate every solution found under the folder." };
        var noBuild = new Option<bool>("--no-build") { Description = "Skip the build at the end." };
        var source = new Option<string[]>("--source") { Description = "Package source, instead of the ones of NuGet.Config. Can be repeated." };
        var report = new Option<string>("--report") { Description = "Where the report goes. Defaults to MIGRATION-REPORT.md beside the solution." };
        var verbosity = new Option<Verbosity>("--verbosity") { Description = "Console output.", DefaultValueFactory = _ => Verbosity.Normal };

        var rootCommand = new RootCommand("Converts .NET nanoFramework solutions and projects from .nfproj to SDK-style projects.")
        {
            path, preview, dryRun, all, noBuild, source, report, verbosity,
        };

        rootCommand.SetAction((result, _) => new Runner(Console.Out, Console.Error).RunAsync(new Options
        {
            Path = result.GetValue(path)!,
            Preview = result.GetValue(preview),
            DryRun = result.GetValue(dryRun),
            All = result.GetValue(all),
            NoBuild = result.GetValue(noBuild),
            Sources = result.GetValue(source) ?? [],
            Report = result.GetValue(report),
            Verbosity = result.GetValue(verbosity),
        }));

        ParseResult parsed = rootCommand.Parse(args);
        int code = await parsed.InvokeAsync();

        // wrong arguments
        return parsed.Errors.Count > 0 ? ExitCode.Failed : code;
    }
}
