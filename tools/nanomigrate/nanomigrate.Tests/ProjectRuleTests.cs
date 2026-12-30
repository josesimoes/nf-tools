// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Xml.Linq;
using nanoFramework.Tools.NanoMigrate.Planning;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Tests;

[TestClass]
public class ProjectRuleTests
{
    private const string _core = "nanoFramework.CoreLibrary/1.17.11";

    private static async Task<(XElement Project, MigrationReport Report)> MigrateAsync(
        TestFolder folder,
        string project = "App/App.csproj")
    {
        MigrationReport report = await folder.MigrateAsync();

        return (XElement.Parse(folder.Read(project)), report);
    }

    private static TestFolder App(
        string items = "",
        string properties = "",
        string root = "",
        params string[] packages) =>
        new TestFolder()
            .Project("App/App.nfproj", items, properties, root, packages.Length == 0 ? [_core] : packages)
            .Solution("App.sln", "App/App.nfproj");

    private static string? Property(
        XElement project,
        string name) => project.Elements("PropertyGroup").Elements(name).LastOrDefault()?.Value;

    private static string[] Items(
        XElement project,
        string type,
        string attribute = "Include") =>
        [.. project.Elements("ItemGroup").Elements(type).Select(e => (string?)e.Attribute(attribute)).OfType<string>()];

    private static string[] Details(
        MigrationReport report,
        string code) => [.. report.Entries.Where(e => e.Code == code).Select(e => e.Detail)];

    [TestMethod]
    public async Task EmptyOutputTypeIsLeftOut()
    {
        using var folder = new TestFolder();
        folder.Project("App/App.nfproj", properties: "<OutputType><!-- template --></OutputType>", packages: ["nanoFramework.CoreLibrary/1.17.11"]);

        await folder.MigrateAsync(path: "App/App.nfproj");

        Assert.DoesNotContain("<OutputType></OutputType>", folder.Read("App/App.csproj"));
        Assert.DoesNotContain("<OutputType />", folder.Read("App/App.csproj"));
    }

    [TestMethod]
    [DataRow(false, @"$(MSBuildProjectDirectory)\nano.runsettings", "net10.0")]
    [DataRow(true, null, "net48")]
    public async Task UnnamedRunSettingsAreUsedWhenThereIsNoOther(
        bool hasDefault,
        string? property,
        string framework)
    {
        using TestFolder folder = App(packages: [_core, "nanoFramework.TestFramework/2.1.107"]);
        const string settings = "<RunSettings><RunConfiguration><TargetFrameworkVersion>net48</TargetFrameworkVersion></RunConfiguration></RunSettings>";
        folder.Write("App/nano.runsettings", settings);

        if (hasDefault)
        {
            folder.Write(".runsettings", settings);
        }

        (XElement project, _) = await MigrateAsync(folder);

        Assert.AreEqual(property, Property(project, "RunSettingsFilePath"));
        Assert.Contains($">{framework}<", folder.Read("App/nano.runsettings"));
    }

    [TestMethod]
    public async Task ProjectIsConverted()
    {
        using TestFolder folder = App("""<Compile Include="Program.cs" />""");
        folder.Write("App/Program.cs", "class Program { }");

        (XElement project, _) = await MigrateAsync(folder);

        Assert.AreEqual("nanoFramework.NET.Sdk/1.0.0-preview.38", (string?)project.Attribute("Sdk"));
        Assert.IsEmpty(project.Elements("ItemGroup").Elements("Compile"));
        Assert.IsEmpty(project.Elements("Import"));
        Assert.AreEqual("Library", Property(project, "OutputType"));
        Assert.IsNull(Property(project, "ProjectGuid"));
        Assert.IsNull(Property(project, "Configuration"));
        Assert.IsNull(Property(project, "NanoFrameworkProjectSystemPath"));
        Assert.IsFalse(folder.Exists("App/App.nfproj"));
        Assert.IsFalse(folder.Exists("App/packages.config"));
    }

    [TestMethod]
    public async Task PropertiesAreRenamedReplacedRemovedAndCopied()
    {
        using TestFolder folder = App(properties: """
            <NF_IsCoreLibrary>true</NF_IsCoreLibrary>
            <NF_GenerateStubsDirectory>Stubs</NF_GenerateStubsDirectory>
            <DocumentationFile>bin\Release\App.xml</DocumentationFile>
            <NFMDP_DUMP_FILES>true</NFMDP_DUMP_FILES>
            <NF_Unknown>1</NF_Unknown>
            <Surprise Condition="'$(NF_IsCoreLibrary)' == 'true'">yes</Surprise>
            <Gone Condition="'$(NanoFrameworkProjectSystemPath)' != ''">x</Gone>
            <NF_MSBUILDTASK_PATH>c:\tasks</NF_MSBUILDTASK_PATH>
            <DefineConstants>A</DefineConstants>
            <DefineConstants>$(DefineConstants);B</DefineConstants>
            """);

        (XElement project, MigrationReport report) = await MigrateAsync(folder);

        Assert.AreEqual("true", Property(project, "NanoIsCoreLibrary"));
        Assert.AreEqual("Stubs", Property(project, "NanoGenerateStubsDirectory"));
        Assert.AreEqual("true", Property(project, "GenerateDocumentationFile"));
        Assert.IsNull(Property(project, "DocumentationFile"));
        Assert.IsEmpty(Details(report, "NM0219"));
        Assert.IsNull(Property(project, "NFMDP_DUMP_FILES"));
        Assert.HasCount(1, Details(report, "NM0203"));
        Assert.IsNull(Property(project, "NF_Unknown"));
        Assert.HasCount(1, Details(report, "NM0202"));
        Assert.AreEqual("'$(NanoIsCoreLibrary)' == 'true'", (string?)project.Elements("PropertyGroup").Elements("Surprise").Single().Attribute("Condition"));
        Assert.HasCount(1, Details(report, "NM0201"));
        Assert.IsNull(Property(project, "Gone"));
        Assert.HasCount(1, Details(report, "NM0204"));
        Assert.AreEqual(@"c:\tasks", Property(project, "NF_MSBUILDTASK_PATH"));
        Assert.HasCount(2, project.Elements("PropertyGroup").Elements("DefineConstants"));
    }

    [TestMethod]
    public async Task ConditionedGroupStaysAGroup()
    {
        using TestFolder folder = App(root: """
            <PropertyGroup Condition="'$(TF_BUILD)' == 'true'">
              <ContinuousIntegrationBuild>True</ContinuousIntegrationBuild>
            </PropertyGroup>
            """);

        (XElement project, _) = await MigrateAsync(folder);

        XElement group = project.Elements("PropertyGroup").Single(g => g.Attribute("Condition") is not null);
        Assert.AreEqual("True", group.Element("ContinuousIntegrationBuild")?.Value);
    }

    [TestMethod]
    public async Task FilesThatWerentCompiledStayOut()
    {
        using TestFolder folder = App("""
            <Compile Include="Program.cs" />
            <Compile Include="..\Shared\Helper.cs"><Link>Helper.cs</Link></Compile>
            <Compile Include="Extra.cs"><DependentUpon>Program.cs</DependentUpon></Compile>
            """);
        folder.Write("App/Program.cs", "").Write("App/Extra.cs", "").Write("App/Old.cs", "").Write("Shared/Helper.cs", "")
            .Write("App/obj/Generated.cs", "");

        (XElement project, MigrationReport report) = await MigrateAsync(folder);

        CollectionAssert.AreEqual(new[] { "Old.cs" }, Items(project, "Compile", "Remove"));
        CollectionAssert.AreEqual(new[] { @"..\Shared\Helper.cs" }, Items(project, "Compile"));
        CollectionAssert.AreEqual(new[] { "Extra.cs" }, Items(project, "Compile", "Update"));
        Assert.Contains("Old.cs", Details(report, "NM0205").Single());
    }

    [TestMethod]
    public async Task FolderOfAnotherProjectIsRemoved()
    {
        using TestFolder folder = App("""<Compile Include="Program.cs" />""");
        folder.Write("App/Program.cs", "").Write("App/Tests/Test.cs", "").Project("App/Tests/Tests.nfproj", packages: [_core]);

        (XElement project, MigrationReport report) = await MigrateAsync(folder);

        CollectionAssert.AreEqual(new[] { @"Tests\**" }, Items(project, "Compile", "Remove"));
        CollectionAssert.AreEqual(new[] { @"Tests\**" }, Items(project, "None", "Remove"));
        CollectionAssert.AreEqual(new[] { @"Tests\**" }, Items(project, "EmbeddedResource", "Remove"));
        Assert.IsEmpty(Details(report, "NM0205"));
    }

    [TestMethod]
    public async Task TwoProjectsInOneFolderListTheirFiles()
    {
        using var folder = new TestFolder();
        folder.Project("App/One.nfproj", """<Compile Include="A.cs" />""", packages: [_core])
            .Project("App/Two.nfproj", """<Compile Include="B.cs" />""")
            .Write("App/A.cs", "").Write("App/B.cs", "")
            .Solution("App.sln", "App/One.nfproj", "App/Two.nfproj");

        (XElement one, MigrationReport report) = await MigrateAsync(folder, "App/One.csproj");

        Assert.AreEqual("false", Property(one, "EnableDefaultItems"));
        CollectionAssert.AreEqual(new[] { "A.cs" }, Items(one, "Compile"));
        Assert.HasCount(2, Details(report, "NM0206"));
    }

    [TestMethod]
    [DataRow("App.Other", "false")]
    [DataRow("App.Resources", null)]
    public async Task ResourceDesignerNamespace(
        string designerNamespace,
        string? expected)
    {
        using TestFolder folder = App("""
            <Compile Include="Resources\Resource.Designer.cs" />
            <EmbeddedResource Include="Resources\Resource.resx">
              <Generator>nFResXFileCodeGenerator</Generator>
              <LastGenOutput>Resource.Designer.cs</LastGenOutput>
            </EmbeddedResource>
            """);
        folder.Write("App/Resources/Resource.resx", "<root />")
            .Write("App/Resources/Resource.Designer.cs", $"namespace {designerNamespace} {{ class Resource {{ }} }}");

        (XElement project, MigrationReport report) = await MigrateAsync(folder);

        Assert.AreEqual(expected, Property(project, "NanoGenerateResourceDesigner"));
        Assert.HasCount(expected is null ? 0 : 1, Details(report, "NM0207"));
        CollectionAssert.AreEqual(new[] { @"Resources\Resource.resx" }, Items(project, "EmbeddedResource", "Update"));
        CollectionAssert.Contains(Items(project, "PackageReference"), "nanoFramework.ResourceManager");
    }

    [TestMethod]
    public async Task NoneAndContentKeepTheOnesWithMetadata()
    {
        using TestFolder folder = App("""
            <None Include="packages.config" />
            <None Include="key.snk" />
            <None Include="data.bin"><CopyToOutputDirectory>Always</CopyToOutputDirectory></None>
            <Content Include="logo.gif"><CopyToOutputDirectory>Always</CopyToOutputDirectory></Content>
            <Folder Include="Empty\" />
            <ProjectCapability Include="TestContainer" />
            """);
        folder.Write("App/key.snk", "").Write("App/data.bin", "").Write("App/logo.gif", "");

        (XElement project, _) = await MigrateAsync(folder);

        CollectionAssert.AreEqual(new[] { "data.bin" }, Items(project, "None", "Update"));
        CollectionAssert.AreEqual(new[] { "logo.gif" }, Items(project, "None", "Remove"));
        CollectionAssert.AreEqual(new[] { "logo.gif" }, Items(project, "Content"));
        Assert.IsEmpty(Items(project, "None"));
        Assert.IsEmpty(Items(project, "Folder"));
        Assert.IsEmpty(Items(project, "ProjectCapability"));
    }

    [TestMethod]
    public async Task ReferencesOfPackagesGoAndTheOthersStay()
    {
        using TestFolder folder = App("""
            <Reference Include="mscorlib"><HintPath>..\packages\nanoFramework.CoreLibrary.1.17.11\lib\mscorlib.dll</HintPath></Reference>
            <Reference Include="Missing"><HintPath>..\packages\Some.Package.1.0.0\lib\Missing.dll</HintPath></Reference>
            <Reference Include="NF.Native"><HintPath>..\lib\NF.Native.dll</HintPath></Reference>
            """);
        folder.Write("lib/NF.Native.dll", "").Write("lib/NF.Native.pe", "NFMRK1");

        (XElement project, MigrationReport report) = await MigrateAsync(folder);

        CollectionAssert.AreEqual(new[] { "NF.Native" }, Items(project, "Reference"));
        Assert.HasCount(1, Details(report, "NM0208"));
        Assert.HasCount(1, Details(report, "NM0209"));
        Assert.HasCount(1, Details(report, "NM0101"));
    }

    [TestMethod]
    public async Task ProjectReferencePointsToTheNewProject()
    {
        using var folder = new TestFolder();
        folder.Project("App/App.nfproj", """<ProjectReference Include="..\Lib\Lib.nfproj"><Name>Lib</Name></ProjectReference>""", packages: [_core])
            .Project("Lib/Lib.nfproj", packages: [_core])
            .Solution("App.sln", "App/App.nfproj", "Lib/Lib.nfproj");

        (XElement project, _) = await MigrateAsync(folder);

        CollectionAssert.AreEqual(new[] { @"..\Lib\Lib.csproj" }, Items(project, "ProjectReference"));
        Assert.IsEmpty(project.Elements("ItemGroup").Elements("ProjectReference").Elements("Name"));
    }

    [TestMethod]
    public async Task NativeItemsAreRemovedAndReported()
    {
        using TestFolder folder = App("""
            <NFMDP_PE_ExcludeClassByName Include="ThisAssembly" />
            <NFMDP_PE_ExcludeClassByName Include="App.Helper" />
            <NFMDP_PE_LoadHints Include="x" />
            <Mystery Include="thing" />
            """);

        (XElement project, MigrationReport report) = await MigrateAsync(folder);

        Assert.AreEqual("`App.Helper`", Details(report, "NM0210").Single());
        Assert.HasCount(1, Details(report, "NM0211"));
        Assert.HasCount(1, Details(report, "NM0214"));
        CollectionAssert.AreEqual(new[] { "thing" }, Items(project, "Mystery"));
    }

    [TestMethod]
    public async Task ImportsAndTargets()
    {
        using TestFolder folder = App(root: """
            <Import Project="..\Shared\Shared.projitems" Label="Shared" />
            <Import Project="..\packages\Nerdbank.GitVersioning.3.10.94\build\Nerdbank.GitVersioning.targets" />
            <Import Project="custom.targets" />
            <Target Name="EnsureNuGetPackageBuildImports" BeforeTargets="PrepareForBuild" />
            <Target Name="Mine" AfterTargets="Build"><Message Text="hi" /></Target>
            """);
        folder.Write("Shared/Shared.projitems", "<Project />").Write("App/custom.targets", "<Project />");

        (XElement project, MigrationReport report) = await MigrateAsync(folder);

        CollectionAssert.AreEqual(
            new[] { "custom.targets", @"..\Shared\Shared.projitems" },
            project.Elements("Import").Select(i => (string)i.Attribute("Project")!).ToArray());
        CollectionAssert.AreEqual(new[] { "Mine" }, project.Elements("Target").Select(i => (string)i.Attribute("Name")!).ToArray());
        Assert.HasCount(1, Details(report, "NM0212"));
        Assert.HasCount(1, Details(report, "NM0213"));
    }

    [TestMethod]
    public async Task Packages()
    {
        using TestFolder folder = App(packages:
        [
            _core, "nanoFramework.Json/2.2.213", "Old.Only/1.0.0", "StyleCop.MSBuild/6.2.0",
            "Microsoft.SourceLink.GitHub/11.0.101", "Microsoft.SourceLink.Common/11.0.101", "Microsoft.Build.Tasks.Git/11.0.101",
            "Nerdbank.GitVersioning/3.10.94",
        ],
        properties: "<StyleCopTreatErrorsAsWarnings>false</StyleCopTreatErrorsAsWarnings>");

        (XElement project, MigrationReport report) = await MigrateAsync(folder);

        CollectionAssert.AreEqual(
            new[] { "nanoFramework.CoreLibrary", "nanoFramework.Json", "Old.Only", "Microsoft.SourceLink.GitHub", "Nerdbank.GitVersioning" },
            Items(project, "PackageReference"));
        XElement json = project.Elements("ItemGroup").Elements("PackageReference").Single(r => (string?)r.Attribute("Include") == "nanoFramework.Json");
        Assert.AreEqual("3.0.0-preview.40", (string?)json.Attribute("Version"));
        XElement link = project.Elements("ItemGroup").Elements("PackageReference").Single(r => (string?)r.Attribute("Include") == "Nerdbank.GitVersioning");
        Assert.AreEqual("all", (string?)link.Attribute("PrivateAssets"));
        Assert.Contains("New.One", Details(report, "NM0101").Single());
        Assert.HasCount(1, Details(report, "NM0105"));
        Assert.IsNull(Property(project, "StyleCopTreatErrorsAsWarnings"));
    }

    [TestMethod]
    public async Task SourceLinkCommonStaysWithoutSourceLinkGitHub()
    {
        using TestFolder folder = App(packages: [_core, "Microsoft.SourceLink.Common/11.0.101"]);

        (XElement project, _) = await MigrateAsync(folder);

        CollectionAssert.Contains(Items(project, "PackageReference"), "Microsoft.SourceLink.Common");
    }

    [TestMethod]
    public async Task RepositoryUrlAttributeIsTurnedOff()
    {
        using TestFolder folder = App(properties: "<PublishRepositoryUrl>true</PublishRepositoryUrl>");

        (XElement project, _) = await MigrateAsync(folder);

        Assert.AreEqual("false", Property(project, "GenerateRepositoryUrlAttribute"));
    }

    [TestMethod]
    public async Task LineEndingsAndEncodingFollowTheOldProject()
    {
        using TestFolder folder = App();
        string old = folder.Read("App/App.nfproj").ReplaceLineEndings("\r\n");
        folder.Write("App/App.nfproj", old, new System.Text.UTF8Encoding(true));

        await folder.MigrateAsync();

        byte[] bytes = File.ReadAllBytes(folder["App/App.csproj"]);
        CollectionAssert.AreEqual(System.Text.Encoding.UTF8.Preamble.ToArray(), bytes.Take(3).ToArray());
        string text = folder.Read("App/App.csproj");
        Assert.AreEqual(text.Count(c => c == '\n'), text.Split("\r\n").Length - 1);
    }
}
