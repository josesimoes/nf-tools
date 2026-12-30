// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.Planning;

namespace nanoFramework.Tools.NanoMigrate.Tests;

[TestClass]
public class RunnerTests
{
    private const string _core = "nanoFramework.CoreLibrary/1.17.11";

    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    private static TestFolder App(params string[] packages)
    {
        TestFolder folder = new TestFolder()
            .Project("App/App.nfproj", packages: packages.Length == 0 ? [_core] : packages)
            .Solution("App.sln", "App/App.nfproj");

        // a repository without changes, so that there are no warnings
        foreach (string[] arguments in new string[][]
        {
            ["init", "-q"], ["add", "-A"], ["-c", "user.name=test", "-c", "user.email=test@example.com", "commit", "-qm", "base"],
        })
        {
            IO.ProcessRunner.RunAsync("git", folder.Root, arguments).GetAwaiter().GetResult();
        }

        return folder;
    }

    private Runner Runner(
        bool buildFails = false,
        IFileSystem? files = null) => new(_output, _error)
    {
        PackageSource = (_, _) => FakePackageSource.Standard(),
        Build = (plan, restoreOnly) =>
        {
            plan.Report.BuildFailed = buildFails;
            plan.Report.BuildSkipped = restoreOnly;
            plan.Report.ProjectsBuilt = buildFails ? 0 : plan.Report.Projects.Count;
            return Task.CompletedTask;
        },
        Files = files,
    };

    [TestMethod]
    public async Task MigratedAndBuiltIsZero()
    {
        using TestFolder folder = App();

        Assert.AreEqual(ExitCode.Success, await Runner().RunAsync(new Options { Path = folder.Root }), _output.ToString());
        Assert.Contains("# Migration report: App", folder.Read("MIGRATION-REPORT.md"));
    }

    [TestMethod]
    public async Task SecondRunIsZeroAndChangesNothing()
    {
        using TestFolder folder = App();
        await Runner().RunAsync(new Options { Path = folder.Root });
        var before = folder.Snapshot();

        Assert.AreEqual(ExitCode.Success, await Runner().RunAsync(new Options { Path = folder.Root }));
        CollectionAssert.AreEquivalent(before, folder.Snapshot());
    }

    [TestMethod]
    public async Task ThingsToCheckIsOne()
    {
        using TestFolder folder = App(_core, "Old.Only/1.0.0");

        Assert.AreEqual(ExitCode.ThingsToCheck, await Runner().RunAsync(new Options { Path = folder.Root }));
    }

    [TestMethod]
    public async Task NoBuildIsOne()
    {
        using TestFolder folder = App();

        Assert.AreEqual(ExitCode.ThingsToCheck, await Runner().RunAsync(new Options { Path = folder.Root, NoBuild = true }));
    }

    [TestMethod]
    public async Task BlockedIsTwoAndChangesNothing()
    {
        using TestFolder folder = App(_core, "Nope/1.0.0");
        var before = folder.Snapshot();

        Assert.AreEqual(ExitCode.Blocked, await Runner().RunAsync(new Options { Path = folder.Root }));
        CollectionAssert.AreEquivalent(before, folder.Snapshot());
        Assert.Contains("NM0106", _output.ToString());
    }

    [TestMethod]
    public async Task FailedBuildIsThreeAndKeepsTheFiles()
    {
        using TestFolder folder = App();

        Assert.AreEqual(ExitCode.BuildFailed, await Runner(buildFails: true).RunAsync(new Options { Path = folder.Root }));
        Assert.IsTrue(folder.Exists("App/App.csproj"));
    }

    [TestMethod]
    public async Task DryRunWritesOnlyTheReportThatWasAskedFor()
    {
        using TestFolder folder = App();
        var before = folder.Snapshot();

        Assert.AreEqual(ExitCode.Success, await Runner().RunAsync(new Options { Path = folder.Root, DryRun = true }));
        CollectionAssert.AreEquivalent(before, folder.Snapshot());
        Assert.Contains("Dry run", _output.ToString());

        string report = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".md");
        await Runner().RunAsync(new Options { Path = folder.Root, DryRun = true, Report = report });
        Assert.IsTrue(File.Exists(report));
        File.Delete(report);
    }

    [TestMethod]
    public async Task WrongPathIsFour()
    {
        Assert.AreEqual(ExitCode.Failed, await Runner().RunAsync(new Options { Path = "does-not-exist" }));
    }

    [TestMethod]
    public async Task WriteErrorIsFourAndListsTheFiles()
    {
        using TestFolder folder = App();

        int code = await Runner(files: new FailingFiles("App.csproj")).RunAsync(new Options { Path = folder.Root });

        Assert.AreEqual(ExitCode.Failed, code);
        string error = _error.ToString();
        Assert.Contains("App.slnx", error);
        Assert.Contains("Deleted: nothing", error);
        Assert.IsTrue(folder.Exists("App/App.nfproj"), "old files stay when writing a new one fails");
        Assert.IsTrue(folder.Exists("App.sln"));
    }

    private sealed class FailingFiles(string name) : IFileSystem
    {
        private readonly DiskFileSystem _disk = new();

        public void Write(
            string path,
            byte[] content)
        {
            if (Path.GetFileName(path) == name)
            {
                throw new IOException("disk full");
            }

            _disk.Write(path, content);
        }

        public void Delete(string path) => _disk.Delete(path);
    }
}
