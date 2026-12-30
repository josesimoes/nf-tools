// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using NuGet.Versioning;

namespace nanoFramework.Tools.NanoMigrate.Packages;

/// <summary>
/// The assembly format of a package, read from the marker of its .pe files.
/// </summary>
public enum AssemblyFormat
{
    /// <summary>The package has no .pe file.</summary>
    None,

    /// <summary>NFMRK1, or a mix.</summary>
    Old,

    /// <summary>Only NFMRK2.</summary>
    New,
}

/// <summary>A version of a package on a source.</summary>
public sealed record PackageVersionInfo(
    NuGetVersion Version,
    bool IsListed,
    string? Replacement = null);

/// <summary>What the tool needs to know about the content of a package.</summary>
public sealed record PackageContent(
    AssemblyFormat Format,
    bool HasAnalyzers = false);

/// <summary>A .NET assembly of a package, used to read the meaning of the old source code.</summary>
public sealed record PackageAssembly(
    string Name,
    byte[] Image);

/// <summary>
/// Where packages come from.
/// </summary>
public interface IPackageSource
{
    /// <summary>For messages.</summary>
    string Description { get; }

    /// <returns>All versions, or null when the package doesn't exist.</returns>
    /// <exception cref="PackageSourceException">The source can't be reached.</exception>
    Task<IReadOnlyList<PackageVersionInfo>?> GetVersionsAsync(
        string id,
        CancellationToken cancellationToken = default);

    /// <exception cref="PackageSourceException">The source can't be reached.</exception>
    Task<PackageContent> GetContentAsync(
        string id,
        NuGetVersion version,
        CancellationToken cancellationToken = default);

    /// <returns>The assemblies under lib, or an empty list when the package can't be had.</returns>
    Task<IReadOnlyList<PackageAssembly>> GetAssembliesAsync(
        string id,
        NuGetVersion version,
        CancellationToken cancellationToken = default);
}

/// <summary>A package source can't be reached.</summary>
public sealed class PackageSourceException(
    string message,
    Exception? inner = null) : Exception(message, inner);
