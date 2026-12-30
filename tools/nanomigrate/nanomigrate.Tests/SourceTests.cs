// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using nanoFramework.Tools.NanoMigrate.Packages;
using nanoFramework.Tools.NanoMigrate.Reporting;

namespace nanoFramework.Tools.NanoMigrate.Tests;

[TestClass]
public class SourceTests
{
    private const string _core = "nanoFramework.CoreLibrary/1.17.11";
    private const string _framework = "nanoFramework.TestFramework/3.0.87";

    private static TestFolder Project(
        string code,
        bool test = true,
        string other = "")
    {
        var folder = new TestFolder();
        folder.Project(
                "App/App.nfproj",
                "<Compile Include=\"A.cs\" />" + (other.Length > 0 ? "<Compile Include=\"B.cs\" />" : ""),
                packages: test ? [_core, _framework] : [_core])
            .Solution("App.sln", "App/App.nfproj")
            .Write("App/A.cs", code);

        if (other.Length > 0)
        {
            folder.Write("App/B.cs", other);
        }

        return folder;
    }

    private static async Task<(string Code, MigrationReport Report)> Migrate(
        string code,
        bool test = true,
        string other = "")
    {
        using TestFolder folder = Project(code, test, other);
        MigrationReport report = await folder.MigrateAsync();

        return (folder.Read("App/A.cs"), report);
    }

    private static string Body(string statements) =>
        "using System;\nusing nanoFramework.TestFramework;\nclass C { void M(object x, byte[] b, Type t) {\n" + statements + "\n} }\n";

    [TestMethod]
    [DataRow("SpanByte s = b;", "Span<byte> s = b;")]
    [DataRow("var s = new SpanByte(b, 1, 2);", "var s = new Span<byte>(b, 1, 2);")]
    [DataRow("var s = System.SpanByte.Empty;", "var s = System.Span<byte>.Empty;")]
    [DataRow("SpanByte[] s = null; var n = nameof(SpanByte.Length);", "Span<byte>[] s = null; var n = nameof(Span<byte>.Length);")]
    [DataRow("Assert.ThrowsException(typeof(ArgumentException), () => {});", "Assert.ThrowsExactly<ArgumentException>(() => {});")]
    [DataRow("Assert.Throws(typeof(Exception), () => {}, message: \"m\");", "Assert.ThrowsExactly<Exception>(() => {}, message: \"m\");")]
    [DataRow("Assert.IsInstanceOfType(x, t);", "Assert.IsExactInstanceOfType(x, t);")]
    [DataRow("Assert.IsNotInstanceOfType(x, t);", "Assert.IsNotExactInstanceOfType(x, t);")]
    [DataRow("Assert.IsType(typeof(int), x, \"m\");", "Assert.IsExactInstanceOfType(x, typeof(int), \"m\");")]
    [DataRow("Assert.IsNotType(typeof(int), x);", "Assert.IsNotExactInstanceOfType(x, typeof(int));")]
    [DataRow("Assert.DoesNotContains(\"a\", \"b\");", "Assert.DoesNotContain(\"a\", \"b\");")]
    [DataRow("Assert.Empty(b); CollectionAssert.NotEmpty(b);", "Assert.IsEmpty(b); Assert.IsNotEmpty(b);")]
    [DataRow("Assert.Equal(1, 2); Assert.NotEqual(1, 2); Assert.True(true); Assert.False(true);", "Assert.AreEqual(1, 2); Assert.AreNotEqual(1, 2); Assert.IsTrue(true); Assert.IsFalse(true);")]
    [DataRow("Assert.Null(x); Assert.NotNull(x); Assert.Same(x, x); Assert.NotSame(x, x);", "Assert.IsNull(x); Assert.IsNotNull(x); Assert.AreSame(x, x); Assert.AreNotSame(x, x);")]
    [DataRow("nanoFramework.Runtime.Native.GC.Run(true);", "System.GC.Collect();")]
    [DataRow("nanoFramework.Runtime.Native.GC.Run(false);", "System.GC.GetTotalMemory(false);")]
    [DataRow("var f = nanoFramework.Runtime.Native.GC.Run(true);", "var f = (uint)System.GC.GetTotalMemory(true);")]
    [DataRow("var f = nanoFramework.Runtime.Native.GC.Run(true).ToString();", "var f = ((uint)System.GC.GetTotalMemory(true)).ToString();")]
    [DataRow("nanoFramework.Runtime.Native.GC.EnableGCMessages(true);", "System.GC.EnableGCMessages(true);")]
    public async Task IsReplaced(
        string before,
        string after)
    {
        (string code, MigrationReport report) = await Migrate(Body(before));

        Assert.AreEqual(Body(after), code);
        Assert.IsTrue(report.Entries.Any(e => e.Code == "NM0701"));
    }

    [TestMethod]
    [DataRow("// SpanByte Assert.True(true)\nvar writeSpanByte = \"SpanByte\";", null)]
    [DataRow("var n = nameof(SpanByte);", "NM0703")]
    [DataRow("#if NEVER\nSpanByte s;\n#endif", "NM0703")]
    [DataRow("Assert.ThrowsException(t, () => {});", "NM0501")]
    [DataRow("Assert.IsType(t, x);", "NM0501")]
    [DataRow("Assert.DoesNotContains(null, \"a\");", "NM0501")]
    [DataRow("Assert.Equal(expected: 1, actual: 2);", "NM0501")]
    public async Task IsLeftAlone(
        string statements,
        string? entry)
    {
        (string code, MigrationReport report) = await Migrate(Body(statements));

        Assert.AreEqual(Body(statements), code);
        CollectionAssert.AreEqual(
            entry is null ? [] : new[] { entry },
            report.Entries.Select(e => e.Code).Where(c => c is "NM0501" or "NM0701" or "NM0703").ToArray());
    }

    [TestMethod]
    public async Task DocumentationReferences()
    {
        (string code, _) = await Migrate("using System;\n/// <see cref=\"SpanByte\"/> <see cref=\"M(SpanByte)\"/>\nclass C { void M(SpanByte s) {} }\n");

        Assert.Contains("cref=\"Span{T}\"", code);
        Assert.Contains("cref=\"M(Span{byte})\"", code);
    }

    [TestMethod]
    public async Task AliasesGetTheNewType()
    {
        (string code, _) = await Migrate(
            "using Bytes = System.SpanByte;\nusing Gc = nanoFramework.Runtime.Native.GC;\nclass C { void M(Bytes b) { Gc.Run(true); } }\n", test: false);

        Assert.AreEqual("using Bytes = System.Span<byte>;\nusing Gc = System.GC;\nclass C { void M(Bytes b) { System.GC.Collect(); } }\n", code);
    }

    [TestMethod]
    public async Task OwnNamesAreLeftAlone()
    {
        const string code = "class C { void M() { Assert.True(true); SpanByte s; } }\n";

        (string result, MigrationReport report) = await Migrate(code, other: "class Assert { public static void True(bool b) {} }\nclass SpanByte {}\n");

        Assert.AreEqual(code, result);
        Assert.AreEqual(2, report.Entries.Count(e => e.Code == "NM0703"));
    }

    [TestMethod]
    public async Task AssertsOutsideOfTestProjectsAreLeftAlone()
    {
        string code = Body("Assert.True(true);");

        (string result, _) = await Migrate(code, test: false);

        Assert.AreEqual(code, result);
    }

    [TestMethod]
    public async Task IndexChecksAreReported()
    {
        (_, MigrationReport report) = await Migrate(Body("try { SpanByte s = b; } catch (ArgumentOutOfRangeException) {}"), test: false);

        Assert.IsTrue(report.Entries.Any(e => e.Code == "NM0702"));
    }

    [TestMethod]
    public async Task EncodingAndLineEndingsStay()
    {
        using TestFolder folder = Project("class C {}\n");
        byte[] before = Encoding.Latin1.GetBytes("// München\r\nclass C {\r\n  System.SpanByte F => default;\r\n}");
        File.WriteAllBytes(folder["App/A.cs"], before);

        await folder.MigrateAsync();

        CollectionAssert.AreEqual(
            Encoding.Latin1.GetBytes("// München\r\nclass C {\r\n  System.Span<byte> F => default;\r\n}"),
            File.ReadAllBytes(folder["App/A.cs"]));
    }

    /// <summary>A member with the same name as the class, which only the meaning of the code tells apart.</summary>
    [TestMethod]
    public async Task MeaningIsReadFromTheOldPackages()
    {
        const string code = "using Other;\nclass C { void M() { Assert.True(true); GC.Run(true); } }\n";
        using TestFolder folder = Project(code);
        folder.Project("App/App.nfproj", "<Compile Include=\"A.cs\" />", packages: [_core, _framework, "Old.Only/1.0.0"]);
        FakePackageSource source = FakePackageSource.Standard();
        source.AddAssembly("Old.Only", "1.0.0", new PackageAssembly("Other.dll", Compile("Other", """
            namespace Other
            {
                public static class Assert { public static void True(bool value) {} }
                public static class GC { public static void Run(bool value) {} }
            }
            """)));

        await folder.MigrateAsync(source);

        Assert.AreEqual(code, folder.Read("App/A.cs"));
    }

    private static byte[] Compile(
        string name,
        string code)
    {
        var compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(code)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var image = new MemoryStream();
        Assert.IsTrue(compilation.Emit(image).Success);

        return image.ToArray();
    }
}
