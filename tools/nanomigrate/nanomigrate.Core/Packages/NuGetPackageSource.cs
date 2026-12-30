// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace nanoFramework.Tools.NanoMigrate.Packages;

/// <summary>
/// The package sources of the NuGet configuration, or the ones given.
/// </summary>
public sealed class NuGetPackageSource : IPackageSource, IDisposable
{
    private readonly SourceCacheContext _cache = new();
    private readonly List<SourceRepository> _repositories;
    private readonly PackageSourceMapping? _mapping;
    private readonly string _globalPackages;
    private readonly string? _formatCachePath;
    private readonly ConcurrentDictionary<string, PackageContent> _formats;
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> _packages = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _downloads = new(8);

    /// <param name="folder">Where the search for NuGet.Config starts.</param>
    /// <param name="sources">Sources to use in place of the configured ones.</param>
    /// <param name="formatCachePath">File that remembers the format of packages, outside the repository. Null for none.</param>
    public NuGetPackageSource(
        string folder,
        IReadOnlyList<string>? sources = null,
        string? formatCachePath = null)
    {
        ISettings settings = Settings.LoadDefaultSettings(folder);
        List<PackageSource> packageSources;

        if (sources is { Count: > 0 })
        {
            packageSources = [.. sources.Select(s => new PackageSource(s.Contains("://") ? s : Path.GetFullPath(s)))];
        }
        else
        {
            packageSources = [.. SettingsUtility.GetEnabledSources(settings)];
            _mapping = PackageSourceMapping.GetPackageSourceMapping(settings);
        }

        _repositories = [.. packageSources.Select(s => Repository.Factory.GetCoreV3(s))];
        _globalPackages = SettingsUtility.GetGlobalPackagesFolder(settings);
        _formatCachePath = formatCachePath;
        _formats = LoadFormats(formatCachePath);
        Description = packageSources.Count == 0 ? "any package source" : string.Join(", ", packageSources.Select(s => s.Source));
    }

    public string Description { get; }

    private IEnumerable<SourceRepository> RepositoriesFor(string id)
    {
        if (_mapping is { IsEnabled: true })
        {
            IReadOnlyList<string> names = _mapping.GetConfiguredPackageSources(id);
            return _repositories.Where(r => names.Contains(r.PackageSource.Name, StringComparer.OrdinalIgnoreCase));
        }

        return _repositories;
    }

    public async Task<IReadOnlyList<PackageVersionInfo>?> GetVersionsAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        var versions = new Dictionary<NuGetVersion, PackageVersionInfo>();

        foreach (SourceRepository repository in RepositoriesFor(id))
        {
            try
            {
                var metadata = await repository.GetResourceAsync<PackageMetadataResource>(cancellationToken)
                    ?? throw new PackageSourceException($"{repository.PackageSource.Source} doesn't give package metadata");

                // the registration data has the listed flag, the flat list of versions doesn't
                foreach (IPackageSearchMetadata package in await metadata.GetMetadataAsync(id, true, true, _cache, NullLogger.Instance, cancellationToken))
                {
                    var deprecation = await package.GetDeprecationMetadataAsync();
                    var info = new PackageVersionInfo(package.Identity.Version, package.IsListed, deprecation?.AlternatePackage?.PackageId);

                    if (!versions.TryGetValue(info.Version, out PackageVersionInfo? known) || (!known.IsListed && info.IsListed))
                    {
                        versions[info.Version] = info;
                    }
                }
            }
            catch (FatalProtocolException ex)
            {
                throw new PackageSourceException($"{repository.PackageSource.Source} can't be reached: {ex.Message}", ex);
            }
        }

        return versions.Count == 0 ? null : [.. versions.Values];
    }

    public async Task<PackageContent> GetContentAsync(
        string id,
        NuGetVersion version,
        CancellationToken cancellationToken = default)
    {
        string key = $"{id}/{version.ToNormalizedString()}|{Description}".ToLowerInvariant();

        if (_formats.TryGetValue(key, out PackageContent? known))
        {
            return known;
        }

        byte[] bytes = await DownloadAsync(id, version, cancellationToken)
            ?? throw new PackageSourceException($"{id} {version} can't be downloaded from {Description}");

        PackageContent content = Inspect(bytes);
        _formats[key] = content;

        return content;
    }

    public async Task<IReadOnlyList<PackageAssembly>> GetAssembliesAsync(
        string id,
        NuGetVersion version,
        CancellationToken cancellationToken = default)
    {
        byte[]? bytes;

        try
        {
            bytes = await DownloadAsync(id, version, cancellationToken);
        }
        catch (PackageSourceException)
        {
            return [];
        }

        if (bytes is null)
        {
            return [];
        }

        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var assemblies = new List<PackageAssembly>();

        foreach (ZipArchiveEntry entry in zip.Entries.Where(e =>
            e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            using Stream stream = entry.Open();
            var copy = new MemoryStream();
            await stream.CopyToAsync(copy, cancellationToken);
            assemblies.Add(new PackageAssembly(entry.Name, copy.ToArray()));
        }

        return assemblies;
    }

    internal static PackageContent Inspect(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        AssemblyFormat format = AssemblyFormat.None;
        bool analyzers = false;
        byte[] marker = new byte[8];

        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            analyzers |= entry.FullName.StartsWith("analyzers/", StringComparison.OrdinalIgnoreCase);

            if (!entry.Name.EndsWith(".pe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using Stream stream = entry.Open();
            int read = stream.ReadAtLeast(marker, marker.Length, false);

            if (!Encoding.ASCII.GetString(marker, 0, read).StartsWith("NFMRK2", StringComparison.Ordinal))
            {
                format = AssemblyFormat.Old;
            }
            else if (format == AssemblyFormat.None)
            {
                format = AssemblyFormat.New;
            }
        }

        return new PackageContent(format, analyzers);
    }

    private Task<byte[]?> DownloadAsync(
        string id,
        NuGetVersion version,
        CancellationToken cancellationToken) =>
        _packages.GetOrAdd($"{id}/{version.ToNormalizedString()}", _ => new(() => DownloadCoreAsync(id, version, cancellationToken))).Value;

    private async Task<byte[]?> DownloadCoreAsync(
        string id,
        NuGetVersion version,
        CancellationToken cancellationToken)
    {
        string lowerId = id.ToLowerInvariant();
        string lowerVersion = version.ToNormalizedString().ToLowerInvariant();
        string installed = Path.Combine(_globalPackages, lowerId, lowerVersion, $"{lowerId}.{lowerVersion}.nupkg");

        if (File.Exists(installed))
        {
            return await File.ReadAllBytesAsync(installed, cancellationToken);
        }

        await _downloads.WaitAsync(cancellationToken);

        try
        {
            foreach (SourceRepository repository in RepositoriesFor(id))
            {
                try
                {
                    var resource = await repository.GetResourceAsync<FindPackageByIdResource>(cancellationToken)
                        ?? throw new PackageSourceException($"{repository.PackageSource.Source} doesn't give packages");
                    var stream = new MemoryStream();

                    if (await resource.CopyNupkgToStreamAsync(id, version, stream, _cache, NullLogger.Instance, cancellationToken))
                    {
                        return stream.ToArray();
                    }
                }
                catch (FatalProtocolException ex)
                {
                    throw new PackageSourceException($"{repository.PackageSource.Source} can't be reached: {ex.Message}", ex);
                }
            }

            return null;
        }
        finally
        {
            _downloads.Release();
        }
    }

    private static ConcurrentDictionary<string, PackageContent> LoadFormats(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path)
                && JsonSerializer.Deserialize<Dictionary<string, PackageContent>>(File.ReadAllText(path)) is { } formats)
            {
                return new(formats);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // it's only a cache
        }

        return new();
    }

    public void Dispose()
    {
        if (_formatCachePath is not null && !_formats.IsEmpty)
        {
            try
            {
                // merged with what another run may have added in the meantime
                foreach ((string key, PackageContent content) in LoadFormats(_formatCachePath))
                {
                    _formats.TryAdd(key, content);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(_formatCachePath)!);
                string temporary = _formatCachePath + "." + Environment.ProcessId;
                File.WriteAllText(temporary, JsonSerializer.Serialize(_formats));
                File.Move(temporary, _formatCachePath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // it's only a cache
            }
        }

        _cache.Dispose();
        _downloads.Dispose();
    }
}
