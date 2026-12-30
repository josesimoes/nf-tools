// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using nanoFramework.Tools.NanoMigrate.Packages;
using nanoFramework.Tools.NanoMigrate.Planning;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Tests;

/// <summary>
/// A temporary folder with a small solution in it.
/// </summary>
public sealed class TestFolder : IDisposable
{
    public TestFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "nanomigrate-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string this[string relative] => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public TestFolder Write(
        string relative,
        string content,
        Encoding? encoding = null)
    {
        string path = this[relative];
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));

        return this;
    }

    public string Read(string relative) => File.ReadAllText(this[relative]);

    public bool Exists(string relative) => File.Exists(this[relative]);

    /// <summary>Every file and its content, to see that nothing changed.</summary>
    public Dictionary<string, string> Snapshot() =>
        Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(Root, f), f => Convert.ToBase64String(File.ReadAllBytes(f)));

    /// <summary>An old project file.</summary>
    public TestFolder Project(
        string relative,
        string items = "",
        string properties = "",
        string root = "",
        params string[] packages)
    {
        string name = Path.GetFileNameWithoutExtension(relative);

        Write(relative, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Project DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup Label="Globals">
                <NanoFrameworkProjectSystemPath>$(MSBuildExtensionsPath)\nanoFramework\v1.0\</NanoFrameworkProjectSystemPath>
              </PropertyGroup>
              <Import Project="$(NanoFrameworkProjectSystemPath)NFProjectSystem.Default.props" Condition="Exists('$(NanoFrameworkProjectSystemPath)NFProjectSystem.Default.props')" />
              <PropertyGroup>
                <Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration>
                <Platform Condition=" '$(Platform)' == '' ">AnyCPU</Platform>
                <ProjectTypeGuids>{"{11A8DD76-328B-46DF-9F39-F559912D0360};{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}"}</ProjectTypeGuids>
                <ProjectGuid>0ad3e53e-8408-4252-add2-70daafa1d1e2</ProjectGuid>
                <FileAlignment>512</FileAlignment>
                <OutputType>Library</OutputType>
                <RootNamespace>{name}</RootNamespace>
                <AssemblyName>{name}</AssemblyName>
                <TargetFrameworkVersion>v1.0</TargetFrameworkVersion>
                {properties}
              </PropertyGroup>
              <ItemGroup>
                {items}
              </ItemGroup>
              {root}
              <Import Project="$(NanoFrameworkProjectSystemPath)NFProjectSystem.CSharp.targets" Condition="Exists('$(NanoFrameworkProjectSystemPath)NFProjectSystem.CSharp.targets')" />
              <ProjectExtensions>
                <ProjectCapabilities>
                  <ProjectConfigurationsDeclaredAsItems />
                </ProjectCapabilities>
              </ProjectExtensions>
            </Project>
            """);

        if (packages.Length > 0)
        {
            string entries = string.Join("\n", packages.Select(p => p.Split('/'))
                .Select(p => $"  <package id=\"{p[0]}\" version=\"{p[1]}\" targetFramework=\"netnano1.0\" />"));

            Write(
                Path.Combine(Path.GetDirectoryName(relative) ?? "", "packages.config"),
                $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<packages>\n{entries}\n</packages>\n");
        }

        return this;
    }

    /// <summary>A .sln with the given projects.</summary>
    public TestFolder Solution(
        string relative,
        params string[] projects)
    {
        var text = new StringBuilder("\r\nMicrosoft Visual Studio Solution File, Format Version 12.00\r\n# Visual Studio Version 17\r\n");

        for (int i = 0; i < projects.Length; i++)
        {
            string name = Path.GetFileNameWithoutExtension(projects[i]);
            text.Append($"Project(\"{{11A8DD76-328B-46DF-9F39-F559912D0360}}\") = \"{name}\", \"{projects[i].Replace('/', '\\')}\", \"{{00000000-0000-0000-0000-{i + 1:D12}}}\"\r\nEndProject\r\n");
        }

        text.Append("Global\r\n\tGlobalSection(SolutionConfigurationPlatforms) = preSolution\r\n\t\tDebug|Any CPU = Debug|Any CPU\r\n\t\tRelease|Any CPU = Release|Any CPU\r\n\tEndGlobalSection\r\nEndGlobal\r\n");

        return Write(relative, text.ToString());
    }

    /// <summary>Plans the migration of a path, without writing.</summary>
    public async Task<MigrationPlan> PlanAsync(
        IPackageSource? source = null,
        bool preview = false,
        string path = ".",
        bool all = false)
    {
        var migrator = new Migrator(new PackageResolver(source ?? FakePackageSource.Standard(), preview));
        IReadOnlyList<MigrationPlan> plans = await migrator.PlanAsync(await Discovery.FindAsync(Path.Combine(Root, path), all));

        return plans.Single();
    }

    /// <summary>Plans and writes.</summary>
    public async Task<MigrationReport> MigrateAsync(
        IPackageSource? source = null,
        bool preview = false,
        string path = ".")
    {
        MigrationPlan plan = await PlanAsync(source, preview, path);
        Assert.IsFalse(plan.IsBlocked, string.Join("\n", plan.Solutions[0].Report.Entries));
        PlanWriter.Apply(plan.Changes);

        return plan.Solutions[0].Report;
    }

    public void Dispose()
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Root, true);
        }
        catch (IOException)
        {
            // a temporary folder
        }
    }
}
