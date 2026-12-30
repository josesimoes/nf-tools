// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Concurrent;
using NuGet.Versioning;

namespace nanoFramework.Tools.NanoMigrate.Packages;

/// <summary>Why a version number went down.</summary>
public enum Downgrade
{
    None,
    OldVersionIsOldFormat,
    OldVersionIsUnlisted,
}

/// <summary>What to do with the version of one package.</summary>
public sealed record PackageDecision(
    string Id,
    string CurrentVersion,
    string Version,
    AssemblyFormat Format,
    bool HasAnalyzers = false,
    Downgrade Downgrade = Downgrade.None,
    string? Replacement = null);

/// <summary>A package or a version that isn't on the sources.</summary>
public sealed class PackageNotFoundException(string message) : Exception(message);

/// <summary>
/// Picks package versions by assembly format, never by version number.
/// </summary>
public sealed class PackageResolver(
    IPackageSource source,
    bool preview)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<PackageVersionInfo>?>>> _versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string, string), Lazy<Task<PackageContent>>> _contents = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<PackageVersionInfo?>>> _candidates = new(StringComparer.OrdinalIgnoreCase);

    public IPackageSource Source { get; } = source;

    public bool Preview { get; } = preview;

    private async Task<IReadOnlyList<PackageVersionInfo>> VersionsAsync(string id)
    {
        IReadOnlyList<PackageVersionInfo>? versions =
            await _versions.GetOrAdd(id, key => new(() => Source.GetVersionsAsync(key))).Value;

        return versions is { Count: > 0 }
            ? versions
            : throw new PackageNotFoundException($"{id} isn't on {Source.Description}");
    }

    private Task<PackageContent> ContentAsync(
        string id,
        NuGetVersion version) =>
        _contents.GetOrAdd((id.ToLowerInvariant(), version.ToNormalizedString()), _ => new(() => Source.GetContentAsync(id, version))).Value;

    /// <summary>
    /// The version of a package without a format, such as the SDK: the newest stable one, else the newest preview.
    /// </summary>
    public async Task<string> ToolingVersionAsync(string id)
    {
        PackageVersionInfo newest = Newest(await VersionsAsync(id))
            ?? throw new PackageNotFoundException($"{id} has no listed version on {Source.Description}");

        return newest.Version.ToNormalizedString();
    }

    private PackageVersionInfo? Newest(IEnumerable<PackageVersionInfo> versions)
    {
        var listed = versions.Where(v => v.IsListed).OrderByDescending(v => v.Version).ToList();

        return (Preview ? null : listed.FirstOrDefault(v => !v.Version.IsPrerelease)) ?? listed.FirstOrDefault();
    }

    /// <summary>
    /// The newest listed version in the new format. Only the newest version of each major.minor line is looked at,
    /// so that a package with hundreds of old versions isn't downloaded hundreds of times.
    /// </summary>
    private async Task<PackageVersionInfo?> CandidateAsync(string id)
    {
        var lines = (await VersionsAsync(id))
            .Where(v => v.IsListed)
            .GroupBy(v => (v.Version.Major, v.Version.Minor, v.Version.IsPrerelease))
            .Select(g => g.MaxBy(v => v.Version)!)
            .OrderByDescending(v => v.Version)
            .ToList();

        IEnumerable<PackageVersionInfo> ordered = Preview
            ? lines
            : lines.Where(v => !v.Version.IsPrerelease).Concat(lines.Where(v => v.Version.IsPrerelease));

        foreach (PackageVersionInfo version in ordered)
        {
            if ((await ContentAsync(id, version.Version)).Format == AssemblyFormat.New)
            {
                return version;
            }
        }

        return null;
    }

    /// <exception cref="PackageNotFoundException">The package or the version in use doesn't exist.</exception>
    /// <exception cref="PackageSourceException">A source can't be reached.</exception>
    public async Task<PackageDecision> ResolveAsync(
        string id,
        string currentVersion)
    {
        IReadOnlyList<PackageVersionInfo> versions = await VersionsAsync(id);

        PackageVersionInfo current = (NuGetVersion.TryParse(currentVersion, out NuGetVersion? parsed)
                ? versions.FirstOrDefault(v => v.Version == parsed)
                : null)
            ?? throw new PackageNotFoundException($"{id} {currentVersion} isn't on {Source.Description}");

        PackageContent content = await ContentAsync(id, current.Version);
        var keep = new PackageDecision(id, currentVersion, currentVersion, content.Format, content.HasAnalyzers);

        if (content.Format == AssemblyFormat.None)
        {
            return keep;
        }

        PackageVersionInfo? candidate = await _candidates.GetOrAdd(id, key => new(() => CandidateAsync(key))).Value;
        PackageVersionInfo pick;

        if (candidate is not null)
        {
            bool newerInUse = current.IsListed && content.Format == AssemblyFormat.New && current.Version > candidate.Version;
            pick = newerInUse ? current : candidate;
        }
        else
        {
            PackageVersionInfo? newest = Newest(versions);
            pick = newest is null || (current.IsListed && current.Version > newest.Version) ? current : newest;
        }

        PackageContent picked = await ContentAsync(id, pick.Version);

        Downgrade downgrade = pick.Version >= current.Version ? Downgrade.None
            : !current.IsListed ? Downgrade.OldVersionIsUnlisted
            : Downgrade.OldVersionIsOldFormat;

        string? replacement = picked.Format == AssemblyFormat.New
            ? null
            : versions.Where(v => v.IsListed).MaxBy(v => v.Version)?.Replacement;

        return keep with
        {
            Version = pick.Version == current.Version ? currentVersion : pick.Version.ToNormalizedString(),
            Format = picked.Format,
            HasAnalyzers = picked.HasAnalyzers,
            Downgrade = downgrade,
            Replacement = replacement,
        };
    }

    /// <summary>The newest version in the new format of a package that the project didn't have.</summary>
    public async Task<PackageDecision> AddAsync(string id)
    {
        PackageVersionInfo pick = await _candidates.GetOrAdd(id, key => new(() => CandidateAsync(key))).Value
            ?? Newest(await VersionsAsync(id))
            ?? throw new PackageNotFoundException($"{id} has no listed version on {Source.Description}");

        PackageContent content = await ContentAsync(id, pick.Version);
        string version = pick.Version.ToNormalizedString();

        return new PackageDecision(id, "", version, content.Format, content.HasAnalyzers);
    }
}
