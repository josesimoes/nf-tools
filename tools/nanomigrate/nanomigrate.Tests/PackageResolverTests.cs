// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.Packages;

namespace nanoFramework.Tools.NanoMigrate.Tests;

[TestClass]
public class PackageResolverTests
{
    private const string _id = "nanoFramework.X";

    private static Task<PackageDecision> ResolveAsync(
        FakePackageSource source,
        string current,
        bool preview = false) =>
        new PackageResolver(source, preview).ResolveAsync(_id, current);

    [TestMethod]
    [DataRow(false, "2.0.0")]
    [DataRow(true, "2.1.0-preview.1")]
    public async Task StableExists(
        bool preview,
        string expected)
    {
        var source = new FakePackageSource()
            .Add(_id, "1.0.0", AssemblyFormat.Old)
            .Add(_id, "2.0.0")
            .Add(_id, "2.1.0-preview.1");

        Assert.AreEqual(expected, (await ResolveAsync(source, "1.0.0", preview)).Version);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreviewOnly(bool preview)
    {
        var source = new FakePackageSource()
            .Add(_id, "1.0.0", AssemblyFormat.Old)
            .Add(_id, "2.0.0-preview.3");

        Assert.AreEqual("2.0.0-preview.3", (await ResolveAsync(source, "1.0.0", preview)).Version);
    }

    [TestMethod]
    [DataRow(false, "1.5.0")]
    [DataRow(true, "1.6.0-preview.1")]
    public async Task NoNewFormatTakesTheNewest(
        bool preview,
        string expected)
    {
        var source = new FakePackageSource()
            .Add(_id, "1.0.0", AssemblyFormat.Old)
            .Add(_id, "1.5.0", AssemblyFormat.Old, replacement: "nanoFramework.Y")
            .Add(_id, "1.6.0-preview.1", AssemblyFormat.Old);

        PackageDecision decision = await ResolveAsync(source, "1.0.0", preview);

        Assert.AreEqual(expected, decision.Version);
        Assert.AreEqual(AssemblyFormat.Old, decision.Format);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnlistedIsNotPicked(bool preview)
    {
        var source = new FakePackageSource()
            .Add(_id, "1.0.0", AssemblyFormat.Old)
            .Add(_id, "2.0.0-preview.1")
            .Add(_id, "2.0.1", listed: false);

        Assert.AreEqual("2.0.0-preview.1", (await ResolveAsync(source, "1.0.0", preview)).Version);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnlistedInUseGoesDown(bool preview)
    {
        var source = new FakePackageSource()
            .Add(_id, "2.0.0-preview.1")
            .Add(_id, "2.0.1", listed: false);

        PackageDecision decision = await ResolveAsync(source, "2.0.1", preview);

        Assert.AreEqual("2.0.0-preview.1", decision.Version);
        Assert.AreEqual(Downgrade.OldVersionIsUnlisted, decision.Downgrade);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LowerNumberInTheNewFormat(bool preview)
    {
        // as AMQPNetLite.nanoFramework
        var source = new FakePackageSource()
            .Add(_id, "2.5.5.2", AssemblyFormat.Old)
            .Add(_id, "2.5.5-preview.3");

        PackageDecision decision = await ResolveAsync(source, "2.5.5.2", preview);

        Assert.AreEqual("2.5.5-preview.3", decision.Version);
        Assert.AreEqual(Downgrade.OldVersionIsOldFormat, decision.Downgrade);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NewerPreviewInUseStays(bool preview)
    {
        var source = new FakePackageSource()
            .Add(_id, "2.0.0")
            .Add(_id, "2.1.0-preview.4");

        Assert.AreEqual("2.1.0-preview.4", (await ResolveAsync(source, "2.1.0-preview.4", preview)).Version);
    }

    [TestMethod]
    [DataRow(false, "3.0.0")]
    [DataRow(true, "4.0.0-preview.1")]
    public async Task StableAndPreviewTogether(
        bool preview,
        string expected)
    {
        var source = new FakePackageSource()
            .Add(_id, "2.0.0", AssemblyFormat.Old)
            .Add(_id, "3.0.0")
            .Add(_id, "4.0.0-preview.1");

        Assert.AreEqual(expected, (await ResolveAsync(source, "2.0.0", preview)).Version);
    }

    [TestMethod]
    public async Task OldStableNumberIsNotPickedForItsMajor()
    {
        // nanoFramework.Json: the newest stable is in the old format
        var source = FakePackageSource.Standard();

        PackageDecision decision = await new PackageResolver(source, false).ResolveAsync("nanoFramework.Json", "2.2.213");

        Assert.AreEqual("3.0.0-preview.40", decision.Version);
    }

    [TestMethod]
    public async Task OnlyTheNewestOfALineIsDownloaded()
    {
        var source = new FakePackageSource();

        for (int i = 0; i < 20; i++)
        {
            source.Add(_id, $"1.1.{i}", AssemblyFormat.Old);
        }

        await ResolveAsync(source, "1.1.0");

        CollectionAssert.AreEquivalent(new[] { $"{_id} 1.1.0", $"{_id} 1.1.19" }, source.Downloads.Distinct().ToArray());
    }

    [TestMethod]
    public async Task PackageWithoutPeKeepsItsVersion()
    {
        var source = new FakePackageSource()
            .Add(_id, "1.0.0", AssemblyFormat.None)
            .Add(_id, "2.0.0", AssemblyFormat.None);

        Assert.AreEqual("1.0.0", (await ResolveAsync(source, "1.0.0")).Version);
    }

    [TestMethod]
    public async Task UnknownPackageAndVersionThrow()
    {
        var source = new FakePackageSource().Add(_id, "1.0.0");

        await Assert.ThrowsExactlyAsync<PackageNotFoundException>(() => ResolveAsync(source, "9.0.0"));
        await Assert.ThrowsExactlyAsync<PackageNotFoundException>(() => new PackageResolver(source, false).ResolveAsync("Nope", "1.0.0"));
    }

    [TestMethod]
    public async Task SdkSkipsTheUnlistedVersion()
    {
        var resolver = new PackageResolver(FakePackageSource.Standard(), false);

        Assert.AreEqual("1.0.0-preview.38", await resolver.ToolingVersionAsync("nanoFramework.NET.Sdk"));
    }

    [TestMethod]
    public void PeMarkerDecidesTheFormat()
    {
        Assert.AreEqual(AssemblyFormat.New, NuGetPackageSource.Inspect(Zip(("lib/a.pe", "NFMRK2.."))).Format);
        Assert.AreEqual(AssemblyFormat.Old, NuGetPackageSource.Inspect(Zip(("lib/a.pe", "NFMRK1.."))).Format);
        Assert.AreEqual(AssemblyFormat.Old, NuGetPackageSource.Inspect(Zip(("lib/a.pe", "NFMRK2.."), ("lib/b.pe", "NFMRK1.."))).Format);
        Assert.AreEqual(AssemblyFormat.None, NuGetPackageSource.Inspect(Zip(("lib/a.dll", "MZ"))).Format);
        Assert.IsTrue(NuGetPackageSource.Inspect(Zip(("analyzers/dotnet/a.dll", "MZ"))).HasAnalyzers);
    }

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        var stream = new MemoryStream();

        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            foreach ((string name, string content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }
}
