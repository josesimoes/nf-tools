// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.Packages;
using NuGet.Versioning;

namespace nanoFramework.Tools.NanoMigrate.Tests;

/// <summary>
/// Packages in memory, so that the tests don't need the network.
/// </summary>
public sealed class FakePackageSource : IPackageSource
{
    private readonly Dictionary<string, List<(PackageVersionInfo Info, PackageContent Content)>> _packages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<PackageAssembly>> _assemblies = new(StringComparer.OrdinalIgnoreCase);

    public string Description => "the fake source";

    public bool Offline { get; set; }

    /// <summary>The versions whose content was asked for.</summary>
    public List<string> Downloads { get; } = [];

    public FakePackageSource Add(
        string id,
        string version,
        AssemblyFormat format = AssemblyFormat.New,
        bool listed = true,
        string? replacement = null)
    {
        if (!_packages.TryGetValue(id, out var versions))
        {
            _packages[id] = versions = [];
        }

        versions.Add((new PackageVersionInfo(NuGetVersion.Parse(version), listed, replacement), new PackageContent(format)));

        return this;
    }

    public FakePackageSource AddAssembly(
        string id,
        string version,
        PackageAssembly assembly)
    {
        string key = $"{id}/{NuGetVersion.Parse(version)}";

        if (!_assemblies.TryGetValue(key, out List<PackageAssembly>? list))
        {
            _assemblies[key] = list = [];
        }

        list.Add(assembly);

        return this;
    }

    public Task<IReadOnlyList<PackageVersionInfo>?> GetVersionsAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        if (Offline)
        {
            throw new PackageSourceException("the fake source can't be reached");
        }

        return Task.FromResult<IReadOnlyList<PackageVersionInfo>?>(
            _packages.TryGetValue(id, out var versions) ? [.. versions.Select(v => v.Info)] : null);
    }

    public Task<PackageContent> GetContentAsync(
        string id,
        NuGetVersion version,
        CancellationToken cancellationToken = default)
    {
        lock (Downloads)
        {
            Downloads.Add($"{id} {version}");
        }

        return Task.FromResult(_packages[id].First(v => v.Info.Version == version).Content);
    }

    public Task<IReadOnlyList<PackageAssembly>> GetAssembliesAsync(
        string id,
        NuGetVersion version,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PackageAssembly>>(_assemblies.TryGetValue($"{id}/{version}", out List<PackageAssembly>? list) ? list : []);

    /// <summary>The packages that the small solutions of the tests use, as they are on nuget.org.</summary>
    public static FakePackageSource Standard() => new FakePackageSource()
        .Add("nanoFramework.NET.Sdk", "1.0.0-preview.38", AssemblyFormat.None)
        .Add("nanoFramework.NET.Sdk", "1.0.0", AssemblyFormat.None, listed: false)
        .Add("nanoFramework.Test.Sdk", "4.0.0-preview.78", AssemblyFormat.None)
        .Add("nanoFramework.CoreLibrary", "1.17.11", AssemblyFormat.Old)
        .Add("nanoFramework.CoreLibrary", "2.0.0-preview.149")
        .Add("nanoFramework.TestFramework", "3.0.87", AssemblyFormat.Old)
        .Add("nanoFramework.TestFramework", "4.0.0-preview.78")
        .Add("nanoFramework.Json", "2.2.213", AssemblyFormat.Old)
        .Add("nanoFramework.Json", "3.0.0-preview.40")
        .Add("nanoFramework.ResourceManager", "1.2.32", AssemblyFormat.Old)
        .Add("nanoFramework.ResourceManager", "2.0.0-preview.10")
        .Add("Nerdbank.GitVersioning", "3.10.94", AssemblyFormat.None)
        .Add("Microsoft.SourceLink.GitHub", "11.0.101", AssemblyFormat.None)
        .Add("Microsoft.SourceLink.Common", "11.0.101", AssemblyFormat.None)
        .Add("Microsoft.Build.Tasks.Git", "11.0.101", AssemblyFormat.None)
        .Add("StyleCop.MSBuild", "6.2.0", AssemblyFormat.None)
        .Add("Old.Only", "1.0.0", AssemblyFormat.Old, replacement: "New.One");
}
