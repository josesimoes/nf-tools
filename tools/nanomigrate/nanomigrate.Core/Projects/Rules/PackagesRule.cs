// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Xml.Linq;
using nanoFramework.Tools.NanoMigrate.IO;
using nanoFramework.Tools.NanoMigrate.Packages;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Projects.Rules;

/// <summary>
/// Turns packages.config into PackageReference items with new versions.
/// </summary>
public sealed class PackagesRule : IProjectRule
{
    private const string _coreLibrary = "nanoFramework.CoreLibrary";
    private const string _testFramework = "nanoFramework.TestFramework";
    private const string _testSdk = "nanoFramework.Test.Sdk";
    private const string _resourceManager = "nanoFramework.ResourceManager";

    public async Task ApplyAsync(ProjectContext context)
    {
        PackageResolver resolver = context.Migration.Resolver;
        IReadOnlyList<PackageEntry> packages = context.Old.Packages;
        bool hasSourceLinkGitHub = packages.Any(p => Is(p.Id, "Microsoft.SourceLink.GitHub"));

        foreach (PackageEntry package in packages)
        {
            if (Is(package.Id, "StyleCop.MSBuild"))
            {
                Change(context, package, "Removed", "StyleCop.MSBuild doesn't run with `dotnet build`");
                context.Report("NM0105");
                continue;
            }

            if (hasSourceLinkGitHub && (Is(package.Id, "Microsoft.SourceLink.Common") || Is(package.Id, "Microsoft.Build.Tasks.Git")))
            {
                Change(context, package, "Removed", "Comes with Microsoft.SourceLink.GitHub");
                continue;
            }

            await Guard(context, package.Id, async () =>
            {
                if (context.IsTest && Is(package.Id, _testFramework))
                {
                    string version = await resolver.ToolingVersionAsync(_testSdk);
                    Change(context, package, $"Replaced by {_testSdk} {version}", "");
                    Add(context, _testSdk, version, false);
                    context.Done($"`{_testFramework}` replaced by `{_testSdk}`.");
                    return;
                }

                PackageDecision decision = await resolver.ResolveAsync(package.Id, package.Version);
                Report(context, decision);

                string note = decision.Format == AssemblyFormat.Old ? "No version in the new format"
                    : NuGet.Versioning.NuGetVersion.Parse(decision.Version).Major != NuGet.Versioning.NuGetVersion.Parse(decision.CurrentVersion).Major
                        ? "New major version"
                        : "";

                Change(context, package, decision.Version, note);
                Add(context, package.Id, decision.Version, package.DevelopmentDependency || IsDevelopment(package.Id, decision));
            });
        }

        if (context.IsTest)
        {
            await AddIfMissingAsync(context, _coreLibrary);
        }

        if (HasResources(context.Old))
        {
            await AddIfMissingAsync(context, _resourceManager);
        }
    }

    private static bool Is(
        string id,
        string other) => Paths.Comparer.Equals(id, other);

    private static bool HasResources(LegacyProject project) =>
        project.Items.Any(i => i.Type == "EmbeddedResource" && i.Include.EndsWith(".resx", StringComparison.OrdinalIgnoreCase));

    private static bool IsDevelopment(
        string id,
        PackageDecision decision) =>
        decision.HasAnalyzers && decision.Format == AssemblyFormat.None
        || id.StartsWith("Microsoft.SourceLink.", StringComparison.OrdinalIgnoreCase)
        || Is(id, "Microsoft.Build.Tasks.Git")
        || Is(id, "Nerdbank.GitVersioning")
        || id.EndsWith(".Analyzers", StringComparison.OrdinalIgnoreCase);

    private static void Change(
        ProjectContext context,
        PackageEntry package,
        string after,
        string note) =>
        context.Findings.AddPackage(new PackageChange(package.Id, package.Version, after, package.Version == after ? "" : note));

    private static void Report(
        ProjectContext context,
        PackageDecision decision)
    {
        if (decision.Format == AssemblyFormat.Old)
        {
            string replacement = decision.Replacement is null ? "" : $" NuGet names `{decision.Replacement}` as the replacement. Its API is different.";
            context.Report("NM0101", $"`{decision.Id}` {decision.Version}.{replacement}");
        }

        if (decision.Downgrade != Downgrade.None)
        {
            string why = decision.Downgrade == Downgrade.OldVersionIsUnlisted
                ? "the old version is unlisted"
                : "the old version is in the old format";

            context.Report("NM0102", $"`{decision.Id}` {decision.CurrentVersion} to {decision.Version}: {why}");
        }
    }

    private static async Task AddIfMissingAsync(
        ProjectContext context,
        string id)
    {
        if (context.New.PackageReferences.Any(r => Is((string)r.Attribute("Include")!, id))
            || context.Old.Packages.Any(p => Is(p.Id, id)))
        {
            return;
        }

        await Guard(context, id, async () =>
        {
            PackageDecision decision = await context.Migration.Resolver.AddAsync(id);

            if (decision.Format == AssemblyFormat.Old)
            {
                context.Report("NM0101", $"`{id}` {decision.Version}");
            }

            context.Findings.AddPackage(new PackageChange(id, "-", decision.Version, "Added"));
            Add(context, id, decision.Version, false);
        });
    }

    private static void Add(
        ProjectContext context,
        string id,
        string version,
        bool isDevelopment)
    {
        var reference = new XElement("PackageReference", new XAttribute("Include", id), new XAttribute("Version", version));

        if (isDevelopment)
        {
            reference.SetAttributeValue("PrivateAssets", "all");
            reference.SetAttributeValue("IncludeAssets", "build; analyzers; buildtransitive");
        }

        context.New.PackageReferences.Add(reference);
    }

    /// <summary>A package that can't be had blocks the migration.</summary>
    private static async Task Guard(
        ProjectContext context,
        string id,
        Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is PackageNotFoundException or PackageSourceException)
        {
            context.Report("NM0106", $"`{id}`: {ex.Message}");
        }
    }
}
