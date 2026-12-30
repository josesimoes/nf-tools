// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace nanoFramework.Tools.NanoMigrate.Reporting;

/// <summary>
/// Where a report entry goes.
/// </summary>
public enum Severity
{
    /// <summary>The migration can't be done. Nothing is written.</summary>
    Blocker,

    /// <summary>A problem that needs the user.</summary>
    ToDo,

    /// <summary>Done, but the user may want to look.</summary>
    WorthChecking,

    /// <summary>For information, shown with what was done.</summary>
    Done,
}

/// <summary>
/// The fixed texts of a report code.
/// </summary>
public sealed record ReportCode(
    string Code,
    Severity Severity,
    string Title,
    string Explanation,
    string Hint = "");

/// <summary>
/// All the codes of the report.
/// </summary>
public static class ReportCodes
{
    private static readonly Dictionary<string, ReportCode> s_codes = new ReportCode[]
    {
        // packages
        new("NM0101", Severity.WorthChecking, "No version in the new format",
            "The result is in the old assembly format, so it won't run on v2 firmware.",
            "Watch for a new version of the package, or replace it."),
        new("NM0102", Severity.WorthChecking, "Package version went down", "The new version number is lower than the old one."),
        new("NM0105", Severity.WorthChecking, "StyleCop.MSBuild removed", "Its build task doesn't load with `dotnet build`.",
            "Add the `StyleCop.Analyzers` package if you want the same checks."),
        new("NM0106", Severity.Blocker, "Package not found", "The package, the version or its source can't be reached.",
            "Check the package sources, or give them with `--source`."),
        new("NM0108", Severity.ToDo, "Package restore problem", "This is the message of NuGet."),

        // project file
        new("NM0201", Severity.WorthChecking, "Unknown property, copied", "The tool doesn't know this property, so it kept it as it was.",
            "Remove it if the SDK doesn't use it."),
        new("NM0202", Severity.WorthChecking, "Unknown nanoFramework property, left out", "The SDK doesn't read this name.",
            "Check the property list of the SDK for the new name."),
        new("NM0203", Severity.WorthChecking, "Property removed", "Nothing reads this property."),
        new("NM0204", Severity.WorthChecking, "Property left out", "Its condition uses a property that no longer exists.",
            "Add it again with a condition that works in an SDK-style project."),
        new("NM0205", Severity.WorthChecking, "Files that weren't compiled are still left out",
            "They're in the project folder but weren't part of the project.", "Delete them if you don't need them."),
        new("NM0206", Severity.WorthChecking, "Projects share a folder", "They also share the `obj` folder, which SDK-style projects don't support well.",
            "Move each project to its own folder."),
        new("NM0207", Severity.WorthChecking, "Resource designer file isn't generated",
            "The namespace in the designer file isn't the one the SDK would use, so `NanoGenerateResourceDesigner` is `false`.",
            "To generate it again, change the namespace in the code to the root namespace plus the folder, and remove the property."),
        new("NM0208", Severity.WorthChecking, "Reference kept", "It doesn't come from a package, so it was copied as it was."),
        new("NM0209", Severity.WorthChecking, "Reference removed", "It points into a package folder, but the package isn't in `packages.config`.",
            "Add a `PackageReference` if the code needs it."),
        new("NM0210", Severity.WorthChecking, "Excluded types", "`NFMDP_PE_ExcludeClassByName` has no equivalent and was removed.",
            "Don't add `[ExcludeType]` without comparing the native contract hash."),
        new("NM0211", Severity.WorthChecking, "Load hints removed", "`NFMDP_PE_LoadHints` has no equivalent."),
        new("NM0212", Severity.WorthChecking, "Import copied", "The tool doesn't know this import.", "Check that it works in an SDK-style project."),
        new("NM0213", Severity.WorthChecking, "Build logic copied", "The tool doesn't know what it does.",
            "Check that it works in an SDK-style project."),
        new("NM0214", Severity.WorthChecking, "Unknown item, copied", "The tool doesn't know this item, so it kept it as it was."),
        new("NM0215", Severity.WorthChecking, "AssemblyNativeVersion removed", "CoreLibrary no longer has this attribute."),
        new("NM0216", Severity.WorthChecking, "Part of AssemblyInfo.cs kept", "It has content that has no project property."),
        new("NM0217", Severity.WorthChecking, "AssemblyInfo.cs left as it was",
            "An attribute that would move isn't plain text, so `GenerateAssemblyInfo` is `false`."),
        new("NM0218", Severity.WorthChecking, "Copyright text changed", "The nuspec had another copyright text, and it's used for both."),
        new("NM0219", Severity.WorthChecking, "Documentation file path changed",
            "The XML documentation is now written to the output folder, with the name of the assembly."),
        new("NM0220", Severity.Blocker, "CoreLibrary", "The tool doesn't migrate CoreLibrary."),
        new("NM0221", Severity.Blocker, "File can't be read", "The file is missing, or isn't valid."),
        new("NM0222", Severity.Blocker, "Referenced file doesn't exist", "A project points to a file that isn't there."),
        new("NM0223", Severity.Blocker, "New file already exists", "The tool doesn't overwrite files.", "Delete or rename it first."),
        new("NM0224", Severity.Blocker, "Referenced project isn't migrated", "It's outside this migration and still an `.nfproj`.",
            "Run the tool on a solution that has both projects."),
        new("NM0225", Severity.Blocker, "Central package management", "This version of the tool doesn't support it."),
        new("NM0226", Severity.Blocker, "Blocked with another solution", "Solutions that share projects are migrated together."),
        new("NM0227", Severity.WorthChecking, "Missing file left out", "The project lists a file that isn't there."),

        // solution
        new("NM0301", Severity.WorthChecking, "Another solution uses a migrated project", "It still points to the `.nfproj`.",
            "Migrate it too, or run with `--all`."),
        new("NM0302", Severity.WorthChecking, "Solution filter", "Solution filters aren't changed.", "Update the names by hand."),
        new("NM0303", Severity.Blocker, "Both .sln and .slnx exist", "The tool can't tell which one counts.", "Delete one of them."),

        // nuspec
        new("NM0402", Severity.WorthChecking, "Nuspec for several projects, left as it was", "A project can't pack the output of another one.",
            "The paths in the nuspec need the `netnano1.0` folder now."),
        new("NM0403", Severity.WorthChecking, "Nuspec left as it was", "The tool can't move it safely."),
        new("NM0404", Severity.WorthChecking, "Several nuspecs for one project, left as they were", "The tool picks neither."),
        new("NM0405", Severity.WorthChecking, "New package dependency", "The project references it, but the nuspec didn't list it.",
            "Add `PrivateAssets=\"all\"` to the reference if you don't want that."),
        new("NM0406", Severity.WorthChecking, "Package layout changed", "Files that were in `lib\\` are now in `lib\\netnano1.0\\`."),
        new("NM0407", Severity.ToDo, "The nfnc tag of this package would be wrong",
            "The nuspec uses `$nativeContractHash$`, and nothing passes its value after the migration.",
            "Give the project its own package, so that the SDK writes the tag. Or pass the value from the build output: `nuget pack X.nuspec -Properties nativeContractHash=0x...`."),
        new("NM0408", Severity.WorthChecking, "Dependency only in the nuspec", "No project references it, so it wasn't added."),
        new("NM0409", Severity.WorthChecking, "Nuspec element not moved", "NuGet replaced or dropped it."),
        new("NM0410", Severity.WorthChecking, "Package version not set", "The nuspec got its version from the command line.",
            "Set `PackageVersion`, or pass `-p:PackageVersion=` when packing."),

        // tests
        new("NM0501", Severity.ToDo, "Test calls left as they were", "The new test framework can't express them without a change.",
            "See the message for each call."),
        new("NM0502", Severity.WorthChecking, "Run settings file kept by name",
            "The Test SDK only finds a file called `.runsettings`, so `RunSettingsFilePath` stays.",
            "Rename the file to `.runsettings` and remove the property."),
        new("NM0503", Severity.WorthChecking, "Local path in the run settings", "`PathToLocalCLRInstance` only works on this computer."),
        new("NM0504", Severity.WorthChecking, "No .runsettings file",
            "While the Test SDK is a preview, the tests need the preview nanoCLR.",
            "Add a `.runsettings` file with `UsePreviewClr` and `UsePreviewNanoClr` set to `True`."),
        new("NM0510", Severity.WorthChecking, "Compare the test results",
            "The tool didn't run the tests. A test that fails now may have failed before the migration too.",
            "Check out the commit from before the migration, run the tests in Visual Studio, and compare."),

        // other files
        new("NM0601", Severity.WorthChecking, ".NET SDK older than 10", "SDK-style nanoFramework projects need the .NET 10 SDK.",
            "Check `global.json`."),
        new("NM0602", Severity.WorthChecking, "MSBuild file that the new projects read", "SDK-style projects import it. The tool didn't change it.",
            "Check that its content works for them."),
        new("NM0604", Severity.WorthChecking, "Files that mention removed files", "The tool doesn't change them.", "Update the names."),
        new("NM0605", Severity.WorthChecking, "Lock file left as it was", "The project doesn't use lock files.", "Delete it if you don't need it."),
        new("NM0606", Severity.WorthChecking, "Not under version control", "Deleted files can't be brought back."),
        new("NM0607", Severity.WorthChecking, "Uncommitted changes", "They're mixed with the changes of the migration."),
        new("NM0608", Severity.WorthChecking, "Deleted file that git doesn't track", "Version control can't bring it back."),
        new("NM0609", Severity.WorthChecking, "Shared AssemblyInfo file kept", "A project outside this migration uses it."),

        // source code
        new("NM0701", Severity.Done, "Source code changed", "Old API calls were replaced."),
        new("NM0702", Severity.WorthChecking, "Index checks with spans",
            "`Span<byte>` throws `IndexOutOfRangeException` for an index past the end, where `SpanByte` threw `ArgumentOutOfRangeException`."),
        new("NM0703", Severity.WorthChecking, "Old API left as it was", "The tool couldn't replace it safely.", "Change it by hand if the build fails."),

        // build
        new("NM0900", Severity.ToDo, "Build error", "This is the message of the compiler."),
        new("NM0901", Severity.ToDo, "Build error", "This is the message of the compiler, with a hint."),
    }.ToDictionary(c => c.Code);

    /// <summary>All codes, in order.</summary>
    public static IEnumerable<ReportCode> All => s_codes.Values.OrderBy(c => c.Code, StringComparer.Ordinal);

    public static ReportCode Get(string code) => s_codes[code];
}
