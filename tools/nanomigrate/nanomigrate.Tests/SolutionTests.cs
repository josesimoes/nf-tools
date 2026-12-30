// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.Building;
using nanoFramework.Tools.NanoMigrate.Planning;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Tests;

[TestClass]
public class SolutionTests
{
    private const string _core = "nanoFramework.CoreLibrary/1.17.11";

    private static TestFolder App() =>
        new TestFolder().Project("App/App.nfproj", packages: [_core]).Solution("App.sln", "App/App.nfproj");

    private static string[] Codes(MigrationPlan plan) => [.. plan.Solutions.SelectMany(s => s.Report.Entries).Select(e => e.Code).Distinct()];

    [TestMethod]
    public async Task ReferenceToAProjectThatWasMigratedBefore()
    {
        using var folder = new TestFolder();
        folder.Project("App/App.nfproj", """<ProjectReference Include="..\Lib\Lib.nfproj" />""", packages: [_core])
            .Write("Lib/Lib.csproj", "<Project />");

        await folder.MigrateAsync(path: "App/App.nfproj");

        Assert.Contains(@"..\Lib\Lib.csproj", folder.Read("App/App.csproj"));
    }

    [TestMethod]
    public async Task SlnBecomesSlnx()
    {
        using TestFolder folder = App();
        folder.Write("Other/Other.csproj", "<Project />");

        await folder.MigrateAsync();

        Assert.IsFalse(folder.Exists("App.sln"));
        string solution = folder.Read("App.slnx");
        Assert.Contains("App/App.csproj", solution);
        Assert.DoesNotContain("nfproj", solution);
        Assert.DoesNotContain("11a8dd76", solution);
    }

    [TestMethod]
    public async Task SecondRunHasNothingToDo()
    {
        using TestFolder folder = App();
        await folder.MigrateAsync();
        var before = folder.Snapshot();

        IReadOnlyList<SolutionUnit> units = await Discovery.FindAsync(folder.Root, false);

        Assert.AreEqual(0, units.Sum(u => u.Projects.Count));
        CollectionAssert.AreEquivalent(before, folder.Snapshot());
    }

    [TestMethod]
    public async Task PlanningWritesNothing()
    {
        using TestFolder folder = App();
        var before = folder.Snapshot();

        await folder.PlanAsync();

        CollectionAssert.AreEquivalent(before, folder.Snapshot());
    }

    [TestMethod]
    public async Task SeveralSolutionsNeedAll()
    {
        using TestFolder folder = App();
        folder.Project("Two/Two.nfproj", packages: [_core]).Solution("Two/Two.sln", "Two.nfproj");

        UsageException ex = await Assert.ThrowsExactlyAsync<UsageException>(() => Discovery.FindAsync(folder.Root, false));

        Assert.Contains("App.sln", ex.Message);
        Assert.HasCount(2, await Discovery.FindAsync(folder.Root, true));
    }

    [TestMethod]
    public async Task ProjectOfASolutionIsRefused()
    {
        using TestFolder folder = App();

        UsageException ex = await Assert.ThrowsExactlyAsync<UsageException>(() => Discovery.FindAsync(folder["App/App.nfproj"], false));

        Assert.Contains("App.sln", ex.Message);
    }

    [TestMethod]
    public async Task ProjectWithoutSolutionIsMigrated()
    {
        using var folder = new TestFolder();
        folder.Project("App/App.nfproj", packages: [_core]);

        await folder.MigrateAsync(path: "App/App.nfproj");

        Assert.IsTrue(folder.Exists("App/App.csproj"));
    }

    [TestMethod]
    public async Task SolutionsThatShareAProjectAreWrittenTogether()
    {
        using TestFolder folder = App();
        folder.Solution("Sub/Second.sln", "../App/App.nfproj");

        MigrationPlan plan = await folder.PlanAsync(all: true);
        PlanWriter.Apply(plan.Changes);

        Assert.HasCount(2, plan.Solutions);
        Assert.Contains("../App/App.csproj", folder.Read("Sub/Second.slnx"));
        CollectionAssert.DoesNotContain(Codes(plan), "NM0301");
    }

    [TestMethod]
    public async Task OtherSolutionWithTheProjectIsReported()
    {
        using TestFolder folder = App();
        folder.Solution("Sub/Second.sln", "../App/App.nfproj").Write("App.slnf", "{}");

        MigrationPlan plan = await folder.PlanAsync(path: "App.sln");

        CollectionAssert.Contains(Codes(plan), "NM0301");
        CollectionAssert.Contains(Codes(plan), "NM0302");
    }

    [TestMethod]
    public async Task AllBlockersAreReportedAtOnce()
    {
        using var folder = new TestFolder();
        folder.Project(
                "App/App.nfproj",
                """<ProjectReference Include="..\Lib\Lib.nfproj" />""",
                root: """<Import Project="..\Gone\Gone.projitems" Label="Shared" />""",
                packages: [_core, "Nope/1.0.0"])
            .Project("Lib/Lib.nfproj", packages: [_core])
            .Project("Core/Core.nfproj", properties: "<IsCoreAssembly>true</IsCoreAssembly>")
            .Project("Taken/Taken.nfproj", packages: [_core])
            .Write("Taken/Taken.csproj", "<Project />")
            .Write("Broken/Broken.nfproj", "<Project>")
            .Write("Directory.Packages.props", "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup></Project>")
            .Write("App.slnx", "<Solution />")
            .Solution("App.sln", "App/App.nfproj", "Core/Core.nfproj", "Taken/Taken.nfproj", "Broken/Broken.nfproj", "No/No.nfproj");
        var before = folder.Snapshot();

        MigrationPlan plan = await folder.PlanAsync(path: "App.sln");

        Assert.IsTrue(plan.IsBlocked);
        CollectionAssert.IsSubsetOf(
            new[] { "NM0106", "NM0220", "NM0221", "NM0222", "NM0223", "NM0224", "NM0225", "NM0303" },
            Codes(plan));
        CollectionAssert.AreEquivalent(before, folder.Snapshot());
    }

    [TestMethod]
    public async Task OfflineSourceBlocks()
    {
        using TestFolder folder = App();
        FakePackageSource source = FakePackageSource.Standard();
        source.Offline = true;

        MigrationPlan plan = await folder.PlanAsync(source);

        Assert.IsTrue(plan.IsBlocked);
        CollectionAssert.Contains(Codes(plan), "NM0106");
    }

    [TestMethod]
    public async Task NoGitIsAWarning()
    {
        using TestFolder folder = App();

        MigrationPlan plan = await folder.PlanAsync();

        CollectionAssert.Contains(Codes(plan), "NM0606");
        Assert.IsFalse(plan.IsBlocked);
    }

    [TestMethod]
    public async Task UncommittedAndUntrackedFilesAreWarnings()
    {
        using TestFolder folder = App();
        await GitAsync(folder, "init", "-q");
        await GitAsync(folder, "add", "App.sln", "App/App.nfproj");
        await GitAsync(folder, "-c", "user.name=test", "-c", "user.email=test@example.com", "commit", "-qm", "base");

        MigrationPlan plan = await folder.PlanAsync();

        CollectionAssert.Contains(Codes(plan), "NM0607");
        Assert.AreEqual("App/packages.config", plan.Solutions[0].Report.Entries.Single(e => e.Code == "NM0608").Place);
        CollectionAssert.DoesNotContain(Codes(plan), "NM0606");
    }

    private static async Task GitAsync(
        TestFolder folder,
        params string[] arguments)
    {
        var result = await IO.ProcessRunner.RunAsync("git", folder.Root, arguments);
        Assert.AreEqual(0, result?.ExitCode, result?.Output);
    }

    [TestMethod]
    public async Task FilesThatMentionRemovedFilesAreListed()
    {
        using TestFolder folder = App();
        folder.Write("azure-pipelines.yml", "solution: App.sln").Write(".github/workflows/x.yml", "project: App\\App.nfproj")
            .Write("other.md", "MyApp.sln is another one").Write("Directory.Build.props", "<Project />");

        MigrationPlan plan = await folder.PlanAsync();

        CollectionAssert.AreEquivalent(
            new[] { ".github/workflows/x.yml", "azure-pipelines.yml" },
            plan.Solutions[0].Report.Entries.Where(e => e.Code == "NM0604").Select(e => e.Place).ToArray());
        CollectionAssert.Contains(Codes(plan), "NM0602");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task LockFile(bool used)
    {
        using var folder = new TestFolder();
        folder.Project("App/App.nfproj", properties: used ? "<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>" : "", packages: [_core])
            .Write("App/packages.lock.json", "{}")
            .Solution("App.sln", "App/App.nfproj");

        MigrationReport report = await folder.MigrateAsync();

        Assert.AreEqual(!used, folder.Exists("App/packages.lock.json"));
        Assert.AreEqual(!used, report.Entries.Any(e => e.Code == "NM0605"));
    }

    [TestMethod]
    public void BuildErrorsAreParsedAndGetAHint()
    {
        const string output = """
              Lib -> C:\x\Lib\bin\Lib.dll
            C:\x\App\A.cs(12,9): error CS0246: The type or namespace name 'SpanByte' could not be found [C:\x\App\App.csproj]
            C:\x\App\App.csproj : error NU1605: Detected package downgrade: a [C:\x\App.slnx]
            C:\sdk\x.targets(1,2): error NFSDK0002: Projects that include .resx resources [C:\x\App\App.csproj::TargetFramework=netnano1.0]
            """;

        List<BuildError> errors = [.. Builder.ParseErrors(output)];

        Assert.HasCount(3, errors);
        Assert.AreEqual(12, errors[0].Line);
        Assert.Contains("Span<byte>", Builder.HintFor(errors[0])!);
        Assert.AreEqual("NU1605", errors[1].Code);
        Assert.AreEqual(@"C:\x\App\App.csproj", errors[2].Project);
        Assert.Contains("ResourceManager", Builder.HintFor(errors[2])!);
    }
}
