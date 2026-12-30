// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.Nuspecs;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Tests;

[TestClass]
public class NuspecTests
{
    private const string _core = "nanoFramework.CoreLibrary/1.17.11";

    private static string Nuspec(
        string files,
        string metadata = "",
        string dependencies = "nanoFramework.CoreLibrary") => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
          <metadata>
            <id>Company.Lib</id>
            <version>1.2.3</version>
            <authors>me</authors>
            <description>A library.</description>
            {metadata}
            <dependencies>
              {string.Concat(dependencies.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(d => $"<dependency id=\"{d}\" version=\"1.0.0\" />"))}
            </dependencies>
          </metadata>
          <files>
            {files}
          </files>
        </package>
        """;

    private static TestFolder Lib() =>
        new TestFolder().Project("Lib/Lib.nfproj", packages: [_core]).Solution("Lib.sln", "Lib/Lib.nfproj");

    private const string _output = """<file src="Lib\bin\Release\Lib.*" target="lib\netnano1.0" />""";

    private static string[] Codes(MigrationReport report) => [.. report.Entries.Select(e => e.Code)];

    [TestMethod]
    public async Task MovesIntoTheProjectAndIsDeleted()
    {
        using TestFolder folder = Lib();
        folder.Write("Company.Lib.nuspec", Nuspec(
            _output + """<file src="README.md" target="docs\" /><file src="LICENSE.md" target="" />""",
            """
            <license type="file">LICENSE.md</license>
            <readme>docs\README.md</readme>
            <repository type="git" url="https://example.com/r" commit="$commit$" />
            <summary>Short.</summary>
            <releaseNotes>
            </releaseNotes>
            <tags>nanoFramework nfnc-$nativeContractHash$</tags>
            """));

        MigrationReport report = await folder.MigrateAsync();

        Assert.IsFalse(folder.Exists("Company.Lib.nuspec"));
        Assert.AreEqual(1, report.NuspecsMoved);
        string project = folder.Read("Lib/Lib.csproj");
        Assert.Contains("<PackageId>Company.Lib</PackageId>", project);
        Assert.Contains("<PackageVersion>1.2.3</PackageVersion>", project);
        Assert.Contains("<PackageTags>nanoFramework</PackageTags>", project);
        Assert.Contains("<PackageLicenseFile>LICENSE.md</PackageLicenseFile>", project);
        Assert.Contains("<GenerateRepositoryUrlAttribute>false</GenerateRepositoryUrlAttribute>", project);
        Assert.Contains("""<None Include="$(OutputPath)$(AssemblyName).pe" Pack="true" PackagePath="lib\netnano1.0\" />""", project);
        Assert.Contains("""<None Include="..\README.md" Pack="true" PackagePath="docs\" />""", project);
        Assert.Contains("""<None Include="..\LICENSE.md" Pack="true" PackagePath="\" />""", project);
        Assert.DoesNotContain("PackageReleaseNotes", project);
        CollectionAssert.Contains(Codes(report), "NM0409");
        CollectionAssert.DoesNotContain(Codes(report), "NM0405");
    }

    [TestMethod]
    public async Task FileNamesAreTheOnesOnDisk()
    {
        using TestFolder folder = Lib();
        folder.Write("README.md", "x").Write("x.nuspec", Nuspec(_output + """<file src="readme.md" target="" />"""));

        await folder.MigrateAsync();

        Assert.Contains("""<None Include="..\README.md" """, folder.Read("Lib/Lib.csproj"));
    }

    [TestMethod]
    public async Task OldLayoutAndDependenciesAreReported()
    {
        using TestFolder folder = Lib();
        folder.Write("x.nuspec", Nuspec(
            """<file src="Lib\bin\Release\Lib.dll" target="lib\Lib.dll" /><file src="Lib\bin\Release\Lib.pe" target="lib\Lib.pe" />""",
            dependencies: "Other.Package"));

        MigrationReport report = await folder.MigrateAsync();

        CollectionAssert.IsSubsetOf(new[] { "NM0405", "NM0406", "NM0408" }, Codes(report));
        string project = folder.Read("Lib/Lib.csproj");
        Assert.Contains("""$(AssemblyName).pe" Pack="true" PackagePath="lib\netnano1.0\" """, project);
        Assert.DoesNotContain("$(AssemblyName).dll", project);
    }

    [TestMethod]
    [DataRow("""<file src="Lib\bin\Release\Lib.*" target="lib" exclude="*.pdb" />""", "", "NM0403")]
    [DataRow("""<file src="Lib\bin\Release\Lib.*" target="lib" />""", "<language>en</language>", "NM0403")]
    [DataRow("""<file src="Lib\bin\Release\Lib.*" target="lib" />""", "<title>$title$</title>", "NM0403")]
    [DataRow("""<file src="Lib\bin\Release\Lib.*" target="lib" /><file src="Lib\bin\Release\Other.dll" target="lib" />""", "", "NM0403")]
    [DataRow("""<file src="README.md" target="docs\" />""", "", "NM0403")]
    [DataRow("""<file src="Gone\bin\Release\Gone.*" target="lib" />""", "", "NM0403")]
    public async Task IsLeftAlone(
        string files,
        string metadata,
        string code)
    {
        using TestFolder folder = Lib();
        folder.Write("x.nuspec", Nuspec(files, metadata));

        MigrationReport report = await folder.MigrateAsync();

        Assert.IsTrue(folder.Exists("x.nuspec"));
        CollectionAssert.Contains(Codes(report), code);
        CollectionAssert.DoesNotContain(Codes(report), "NM0407");
        Assert.DoesNotContain("PackageId", folder.Read("Lib/Lib.csproj"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SeveralProjects(bool hash)
    {
        using var folder = new TestFolder();
        folder.Project("A/A.nfproj", packages: [_core]).Project("B/B.nfproj", packages: [_core])
            .Solution("Lib.sln", "A/A.nfproj", "B/B.nfproj")
            .Write("x.nuspec", Nuspec(
                """<file src="A\bin\Release\A.*" target="lib" /><file src="B\bin\Release\B.*" target="lib" />""",
                hash ? "<tags>nfnc-$nativeContractHash$</tags>" : ""));

        MigrationReport report = await folder.MigrateAsync();

        Assert.IsTrue(folder.Exists("x.nuspec"));
        CollectionAssert.Contains(Codes(report), "NM0402");
        Assert.AreEqual(hash, Codes(report).Contains("NM0407"));
    }

    [TestMethod]
    public async Task TwoNuspecsForOneProject()
    {
        using TestFolder folder = Lib();
        folder.Write("x.nuspec", Nuspec(_output)).Write("y.nuspec", Nuspec(_output));

        MigrationReport report = await folder.MigrateAsync();

        Assert.IsTrue(folder.Exists("x.nuspec") && folder.Exists("y.nuspec"));
        CollectionAssert.Contains(Codes(report), "NM0404");
    }

    [TestMethod]
    public void SentenceAboutTheHashIsRemoved() => Assert.AreEqual(
        "This has nanoFramework.Runtime.Native.",
        NuspecStep.RemoveHashSentence(
            "This has nanoFramework.Runtime.Native.\nThis package requires a target with nanoFramework.Runtime.Native contract hash $nativeContractHash$."));
}
