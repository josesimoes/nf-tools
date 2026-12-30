// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace nanoFramework.Tools.NanoMigrate.Projects.Rules;

/// <summary>
/// Renames, replaces, removes and copies the properties.
/// </summary>
public sealed partial class PropertiesRule : IProjectRule
{
    private static readonly Dictionary<string, string> s_renamed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NF_IsCoreLibrary"] = "NanoIsCoreLibrary",
        ["NF_GenerateStubsDirectory"] = "NanoGenerateStubsDirectory",
        ["NF_GenerateStubsRootName"] = "NanoGenerateStubsRootName",
        ["NF_GenerateSkeletonProjectName"] = "NanoGenerateSkeletonProjectName",
        ["NFMDP_PE_Verbose"] = "NanoMdpVerbose",
        ["NFMDP_PE_VerboseMinimize"] = "NanoMdpVerboseMinimize",
        ["NFMDP_DUMP_METADATA"] = "NanoMdpDumpMetadata",
        ["NFMDP_GENERATE_STUBS"] = "NanoMdpGenerateStubs",
        ["NFMDP_DAT_FILES"] = "NanoMdpGenerateDatFiles",
        ["NFMDP_XML_FILES"] = "NanoMdpGenerateXmlFiles",
    };

    private static readonly HashSet<string> s_covered = new(StringComparer.OrdinalIgnoreCase)
    {
        "ProjectGuid", "ProjectTypeGuids", "FileAlignment", "AppDesignerFolder", "Name", "TargetFrameworkVersion",
        "NanoFrameworkProjectSystemPath", "NuGetPackageImportStamp",
    };

    private static readonly HashSet<string> s_coveredInTests = new(StringComparer.OrdinalIgnoreCase)
    {
        "IsTestProject", "TestProjectType", "IsCodedUITest", "RunSettingsFilePath", "AssemblyName",
    };

    private static readonly HashSet<string> s_dead = new(StringComparer.OrdinalIgnoreCase)
    {
        "NFMDP_DUMP_FILES", "NFMDP_STUB_Verbose", "NFMDP_STUB_VerboseMinimize", "NFMDP_PE_NoBitmapCompression",
    };

    private static readonly HashSet<string> s_kept = new(StringComparer.OrdinalIgnoreCase)
    {
        "OutputType", "RootNamespace", "AssemblyName", "LangVersion", "DefineConstants", "Nullable", "AllowUnsafeBlocks", "Optimize",
        "SignAssembly", "AssemblyOriginatorKeyFile", "DelaySign",
        "Deterministic", "DebugType", "DebugSymbols", "IncludeSymbols", "SymbolPackageFormat", "EmbedUntrackedSources",
        "ContinuousIntegrationBuild", "PublishRepositoryUrl",
        "RestorePackagesWithLockFile", "RestoreLockedMode",
        "NF_MSBUILDTASK_PATH", "NF_MDP_MSBUILDTASK_PATH",
    };

    /// <summary>Names that don't exist after the migration, so conditions can't use them.</summary>
    private static readonly string[] s_gone =
    [
        "NanoFrameworkProjectSystemPath", "ProjectGuid", "ProjectTypeGuids", "FileAlignment", "AppDesignerFolder",
        "TargetFrameworkVersion", "NuGetPackageImportStamp", "DocumentationFile", .. s_dead,
    ];

    public Task ApplyAsync(ProjectContext context)
    {
        foreach (LegacyProperty property in context.Old.Properties)
        {
            Apply(context, property);
        }

        return Task.CompletedTask;
    }

    private static void Apply(
        ProjectContext context,
        LegacyProperty property)
    {
        string name = property.Name;
        string? condition = Rename(property.Condition);
        string? groupCondition = Rename(property.GroupCondition);

        // an empty output type is a library, but the SDK wants the property left out
        if (name == "OutputType" && property.Value.Length == 0)
        {
            return;
        }

        if (name is "Configuration" or "Platform"
            && property.Value is "Debug" or "AnyCPU"
            && property.Condition?.Replace(" ", "").EndsWith("==''", StringComparison.Ordinal) == true)
        {
            return;
        }

        if (s_covered.Contains(name)
            || name.StartsWith("Scc", StringComparison.OrdinalIgnoreCase)
            || (context.IsTest && s_coveredInTests.Contains(name))
            || (context.UsesStyleCop && name.StartsWith("StyleCop", StringComparison.OrdinalIgnoreCase))
            || (name == "AllowedOutputExtensionsInPackageBuildOutputFolder" && OnlyAddsPdb().IsMatch(property.Value)))
        {
            return;
        }

        if (s_dead.Contains(name))
        {
            context.Report("NM0203", $"`{name}` = `{property.Value}`");
            return;
        }

        if (s_gone.FirstOrDefault(g => Uses(condition, g) || Uses(groupCondition, g)) is { } gone)
        {
            context.Report("NM0204", $"`{name}` = `{property.Value}`: the condition uses `$({gone})`");
            return;
        }

        var copy = new XElement(name, Rename(property.Element.Value));

        if (condition is not null)
        {
            copy.SetAttributeValue("Condition", condition);
        }

        if (name == "DocumentationFile")
        {
            if (property.Value.Length == 0)
            {
                return;
            }

            if (!IsDefaultDocumentationFile(property.Value, context.Old.AssemblyName))
            {
                context.Report("NM0219", $"`{property.Value}`");
            }

            copy.Name = "GenerateDocumentationFile";
            copy.Value = "true";
        }
        else if (s_renamed.TryGetValue(name, out string? newName))
        {
            copy.Name = newName;
        }
        else if (!s_kept.Contains(name))
        {
            if (name.StartsWith("NF_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("NFMDP_", StringComparison.OrdinalIgnoreCase))
            {
                context.Report("NM0202", $"`{name}` = `{property.Value}`");
                return;
            }

            context.Report("NM0201", $"`{name}` = `{property.Value}`");
        }

        context.New.CopyProperty(property.Group, groupCondition, copy);
    }

    /// <summary>Renames references to renamed properties.</summary>
    internal static string? Rename(string? value) =>
        value is null
            ? null
            : PropertyReference().Replace(value, m => s_renamed.TryGetValue(m.Groups[1].Value, out string? name) ? $"$({name}" : m.Value);

    private static bool Uses(
        string? condition,
        string name) =>
        condition is not null
        && PropertyReference().Matches(condition).Any(m => string.Equals(m.Groups[1].Value, name, StringComparison.OrdinalIgnoreCase));

    private static bool IsDefaultDocumentationFile(
        string path,
        string assemblyName)
    {
        string normalized = path.Replace('/', '\\').Replace("$(AssemblyName)", assemblyName, StringComparison.OrdinalIgnoreCase);
        int slash = normalized.LastIndexOf('\\');
        string folder = slash < 0 ? "" : normalized[..(slash + 1)];

        return string.Equals(normalized[(slash + 1)..], assemblyName + ".xml", StringComparison.OrdinalIgnoreCase)
            && (folder.Length == 0
                || folder.StartsWith(@"bin\", StringComparison.OrdinalIgnoreCase)
                || folder.StartsWith("$(Out", StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"\$\(\s*([A-Za-z_][A-Za-z0-9_\-]*)")]
    private static partial Regex PropertyReference();

    [GeneratedRegex(@"^\s*\$\(AllowedOutputExtensionsInPackageBuildOutputFolder\)\s*;\s*\.pdb\s*;?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex OnlyAddsPdb();
}
