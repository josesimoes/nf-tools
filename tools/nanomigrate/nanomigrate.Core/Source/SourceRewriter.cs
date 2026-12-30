// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace nanoFramework.Tools.NanoMigrate.Source;

/// <summary>Names that the code declares itself, as types or aliases.</summary>
internal sealed class DeclaredNames : HashSet<string>
{
    public DeclaredNames()
        : base(StringComparer.Ordinal)
    {
    }

    public void AddFrom(SyntaxNode root)
    {
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            switch (node)
            {
                case BaseTypeDeclarationSyntax type:
                    Add(type.Identifier.Text);
                    break;

                case DelegateDeclarationSyntax type:
                    Add(type.Identifier.Text);
                    break;

                case UsingDirectiveSyntax { Alias: { } alias } directive
                    when LastName(directive.NamespaceOrType) != alias.Name.Identifier.Text:
                    Add(alias.Name.Identifier.Text);
                    break;
            }
        }
    }

    private static string LastName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax q => q.Right.Identifier.Text,
        AliasQualifiedNameSyntax a => a.Name.Identifier.Text,
        SimpleNameSyntax s => s.Identifier.Text,
        _ => "",
    };
}

/// <summary>What came out of one file.</summary>
internal sealed class RewriteResult
{
    public List<TextChange> Changes { get; } = [];

    /// <summary>Number of replacements of each kind.</summary>
    public SortedDictionary<string, int> Done { get; } = new(StringComparer.Ordinal);

    /// <summary>What was recognised and left, with the report code and the line.</summary>
    public List<(string Code, int Line, string Message)> Left { get; } = [];

    /// <summary>True when the file uses spans and catches the exception that they no longer throw.</summary>
    public bool ChecksIndexes { get; set; }
}

/// <summary>
/// Replaces the old APIs that have a new one that does the same, in one file.
/// </summary>
internal sealed partial class SourceRewriter
{
    private const string _testFramework = "nanoFramework.TestFramework";
    private const string _oldGc = "nanoFramework.Runtime.Native";

    private static readonly Dictionary<string, string> s_renames = new(StringComparer.Ordinal)
    {
        ["DoesNotContains"] = "DoesNotContain",
        ["IsInstanceOfType"] = "IsExactInstanceOfType",
        ["IsNotInstanceOfType"] = "IsNotExactInstanceOfType",
        ["Equal"] = "AreEqual",
        ["NotEqual"] = "AreNotEqual",
        ["True"] = "IsTrue",
        ["False"] = "IsFalse",
        ["Null"] = "IsNull",
        ["NotNull"] = "IsNotNull",
        ["Same"] = "AreSame",
        ["NotSame"] = "AreNotSame",
        ["Empty"] = "IsEmpty",
        ["NotEmpty"] = "IsNotEmpty",
    };

    private readonly SyntaxNode _root;
    private readonly SemanticModel _model;
    private readonly DeclaredNames _project;
    private readonly DeclaredNames _solution;
    private readonly bool _isTest;
    private readonly RewriteResult _result = new();
    private readonly HashSet<string> _reportedOwn = new(StringComparer.Ordinal);
    private bool _usesSpans;

    public SourceRewriter(
        SemanticModel model,
        DeclaredNames project,
        DeclaredNames solution,
        bool isTest)
    {
        _model = model;
        _root = model.SyntaxTree.GetRoot();
        _project = project;
        _solution = solution;
        _isTest = isTest;
    }

    public RewriteResult Run()
    {
        foreach (IdentifierNameSyntax name in _root.DescendantNodes(descendIntoTrivia: true).OfType<IdentifierNameSyntax>())
        {
            if (name.Identifier.ValueText == "SpanByte")
            {
                SpanByte(name);
            }
        }

        foreach (MemberAccessExpressionSyntax access in _root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (access.Name.Identifier.ValueText is "Run" or "EnableGCMessages")
            {
                GarbageCollector(access);
            }
        }

        foreach (UsingDirectiveSyntax directive in _root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias is not null))
        {
            GarbageCollectorAlias(directive);
        }

        if (_isTest)
        {
            foreach (InvocationExpressionSyntax invocation in _root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                Assert(invocation);
            }
        }

        InactiveCode();

        _result.ChecksIndexes = _usesSpans && CatchesArgumentOutOfRange();

        return _result;
    }

    private void Replace(
        TextSpan span,
        string text) => _result.Changes.Add(new TextChange(span, text));

    private void Count(string kind) => _result.Done[kind] = _result.Done.GetValueOrDefault(kind) + 1;

    private void Leave(
        SyntaxNode node,
        string message,
        string code = "NM0703") =>
        _result.Left.Add((code, node.SyntaxTree.GetLineSpan(node.Span).StartLinePosition.Line + 1, message));

    /// <summary>True when the project declares this name itself. It's reported once for each file.</summary>
    private bool IsOwn(
        SyntaxNode node,
        string name)
    {
        if (!_project.Contains(name))
        {
            return false;
        }

        if (_reportedOwn.Add(name))
        {
            Leave(node, $"The project has its own `{name}`, so this name was left alone.");
        }

        return true;
    }

    private ISymbol? Symbol(SyntaxNode node)
    {
        SymbolInfo info = _model.GetSymbolInfo(node);
        ISymbol? symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();

        return symbol is null or IErrorTypeSymbol ? null : symbol;
    }

    private bool Imports(string space) =>
        _root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Alias is null && u.Name?.ToString() == space);

    private void SpanByte(IdentifierNameSyntax name)
    {
        CrefSyntax? cref = name.FirstAncestorOrSelf<CrefSyntax>();

        // the declaration of an alias
        if (name.Parent is NameEqualsSyntax)
        {
            return;
        }

        if (IsOwn(name, "SpanByte"))
        {
            return;
        }

        bool qualified = (name.Parent is QualifiedNameSyntax q && q.Right == name)
            || (name.Parent is MemberAccessExpressionSyntax m && m.Name == name)
            || (name.Parent is AliasQualifiedNameSyntax a && a.Name == name);

        ISymbol? symbol = Symbol(name);

        if (symbol is not null)
        {
            INamedTypeSymbol? type = symbol as INamedTypeSymbol ?? (symbol as IMethodSymbol)?.ContainingType;

            if (type is not { Name: "SpanByte" } || type.ContainingNamespace?.ToDisplayString() != "System")
            {
                return;
            }
        }
        else
        {
            // by name: only System.SpanByte, and only when nothing else has the name
            string left = name.Parent switch
            {
                QualifiedNameSyntax right when right.Right == name => right.Left.ToString(),
                MemberAccessExpressionSyntax right when right.Name == name => right.Expression.ToString(),
                _ => "System",
            };

            if (left is not ("System" or "global::System") || (!qualified && _solution.Contains("SpanByte")))
            {
                return;
            }
        }

        if (name.Ancestors().OfType<InvocationExpressionSyntax>().FirstOrDefault(i => i.Expression.ToString() == "nameof") is { } nameOf)
        {
            SyntaxNode argument = nameOf.ArgumentList.Arguments[0].Expression;

            // the text of nameof is its last name
            if (argument.Span.End == name.Span.End)
            {
                Leave(name, "`nameof(SpanByte)` would give another text.");
                return;
            }
        }

        string text = cref is null ? "Span<byte>"
            : name.FirstAncestorOrSelf<CrefParameterSyntax>() is not null ? "Span{byte}"
            : "Span{T}";

        Replace(name.Identifier.Span, text);
        Count("SpanByte");
        _usesSpans = true;
    }

    private bool IsOldGc(ExpressionSyntax expression)
    {
        ISymbol? symbol = Symbol(expression);

        if (symbol is IAliasSymbol alias)
        {
            symbol = alias.Target;
        }

        if (symbol is not null)
        {
            return symbol is INamedTypeSymbol { Name: "GC" } type && type.ContainingNamespace?.ToDisplayString() == _oldGc;
        }

        string text = expression.ToString().Replace("global::", "", StringComparison.Ordinal);

        if (text is "nanoFramework.Runtime.Native.GC" or "Runtime.Native.GC")
        {
            return true;
        }

        bool alias2 = _root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Any(u => u.Alias?.Name.Identifier.ValueText == text && u.NamespaceOrType.ToString().EndsWith($"{_oldGc}.GC", StringComparison.Ordinal));

        return alias2 || (text == "GC" && Imports(_oldGc) && !_solution.Contains("GC"));
    }

    private void GarbageCollectorAlias(UsingDirectiveSyntax directive)
    {
        if (directive.NamespaceOrType.ToString().Replace("global::", "", StringComparison.Ordinal) == $"{_oldGc}.GC")
        {
            Replace(directive.NamespaceOrType.Span, "System.GC");
            Count("GC alias");
        }
    }

    private void GarbageCollector(MemberAccessExpressionSyntax access)
    {
        if (!IsOldGc(access.Expression))
        {
            return;
        }

        string method = access.Name.Identifier.ValueText;

        if (access.Parent is not InvocationExpressionSyntax invocation || invocation.ArgumentList.Arguments.Count != 1)
        {
            Leave(access, $"`GC.{method}` isn't called directly.");
            return;
        }

        ArgumentSyntax argument = invocation.ArgumentList.Arguments[0];

        if (method == "EnableGCMessages")
        {
            Replace(access.Span, "System.GC.EnableGCMessages");
            Count("GC.EnableGCMessages");
            return;
        }

        if (argument.NameColon is not null)
        {
            Leave(access, "`GC.Run` has a named argument.");
            return;
        }

        bool statement = invocation.Parent is ExpressionStatementSyntax;

        if (statement && argument.Expression.IsKind(SyntaxKind.TrueLiteralExpression))
        {
            Replace(invocation.Span, "System.GC.Collect()");
        }
        else if (statement)
        {
            Replace(access.Span, "System.GC.GetTotalMemory");
        }
        else if (invocation.Parent is MemberAccessExpressionSyntax or ElementAccessExpressionSyntax)
        {
            Replace(TextSpan.FromBounds(invocation.SpanStart, invocation.SpanStart), "((uint)");
            Replace(access.Span, "System.GC.GetTotalMemory");
            Replace(TextSpan.FromBounds(invocation.Span.End, invocation.Span.End), ")");
        }
        else
        {
            Replace(access.Span, "(uint)System.GC.GetTotalMemory");
        }

        Count("GC.Run");
    }

    /// <summary>The name of the old assert class that a call uses, and the node that has it.</summary>
    private (string Class, SimpleNameSyntax? Receiver, SimpleNameSyntax Method)? OldAssertCall(InvocationExpressionSyntax invocation)
    {
        if (invocation.Expression is MemberAccessExpressionSyntax access)
        {
            SimpleNameSyntax? receiver = access.Expression switch
            {
                SimpleNameSyntax simple => simple,
                MemberAccessExpressionSyntax member => member.Name,
                AliasQualifiedNameSyntax alias => alias.Name,
                _ => null,
            };

            string name = receiver?.Identifier.ValueText ?? "";

            if (name is not ("Assert" or "CollectionAssert") || IsOwn(invocation, name))
            {
                return null;
            }

            ISymbol? symbol = Symbol(access.Expression);

            bool framework = symbol is null
                ? Imports(_testFramework) || access.Expression.ToString().Contains(_testFramework, StringComparison.Ordinal) || !_solution.Contains(name)
                : symbol is INamedTypeSymbol type && type.ContainingAssembly?.Name == _testFramework;

            return framework ? (name, receiver, access.Name) : null;
        }

        // using static
        if (invocation.Expression is SimpleNameSyntax bare
            && Symbol(bare) is IMethodSymbol { ContainingType: { Name: "Assert" or "CollectionAssert" } owner }
            && owner.ContainingAssembly?.Name == _testFramework)
        {
            return (owner.Name, null, bare);
        }

        return null;
    }

    private void Assert(InvocationExpressionSyntax invocation)
    {
        if (OldAssertCall(invocation) is not var (type, receiver, method) || method is GenericNameSyntax)
        {
            return;
        }

        string name = method.Identifier.ValueText;
        bool throws = type == "Assert" && name is "ThrowsException" or "Throws";
        bool isType = type == "Assert" && name is "IsType" or "IsNotType";
        bool renamed = type == "Assert" ? s_renames.ContainsKey(name) : name is "Empty" or "NotEmpty";

        if (!throws && !isType && !renamed)
        {
            return;
        }

        string call = $"{type}.{name}";
        SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;

        if (arguments.Any(a => a.NameColon is not null && a.NameColon.Name.Identifier.ValueText != "message"))
        {
            Leave(invocation, $"`{call}` has named arguments.", "NM0501");
            return;
        }

        if (receiver is null && (type == "CollectionAssert" || name is "Empty" or "NotEmpty"))
        {
            Leave(invocation, $"`{call}` is used with `using static`.", "NM0501");
            return;
        }

        if (throws)
        {
            if (arguments.Count < 2 || arguments[0].Expression is not TypeOfExpressionSyntax typeOf || arguments[0].NameColon is not null)
            {
                Leave(invocation, $"`{call}` with a type that isn't known when compiling.", "NM0501");
                return;
            }

            Replace(method.Span, $"ThrowsExactly<{typeOf.Type}>");
            Replace(TextSpan.FromBounds(arguments[0].SpanStart, arguments[1].SpanStart), "");
        }
        else if (isType)
        {
            if (arguments.Count < 2 || arguments[0].Expression is not TypeOfExpressionSyntax || arguments[0].NameColon is not null)
            {
                Leave(invocation, $"`{call}` without `typeof`.", "NM0501");
                return;
            }

            Replace(method.Span, name == "IsType" ? "IsExactInstanceOfType" : "IsNotExactInstanceOfType");
            Replace(arguments[0].Span, arguments[1].ToString());
            Replace(arguments[1].Span, arguments[0].ToString());
        }
        else
        {
            if (name == "DoesNotContains" && arguments.Take(2).Any(a => a.Expression.IsKind(SyntaxKind.NullLiteralExpression)))
            {
                Leave(invocation, $"`{call}` with `null`: the new call would be ambiguous.", "NM0501");
                return;
            }

            Replace(method.Span, s_renames[name]);

            if (type == "CollectionAssert")
            {
                Replace(receiver!.Span, "Assert");
            }
        }

        Count(call);
    }

    private void InactiveCode()
    {
        foreach (SyntaxTrivia trivia in _root.DescendantTrivia(descendIntoTrivia: true)
            .Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia)))
        {
            string text = trivia.ToString();
            Match match = OldApi().Match(text);

            if (match.Success)
            {
                int line = trivia.SyntaxTree!.GetLineSpan(trivia.Span).StartLinePosition.Line + 1
                    + text[..match.Index].Count(c => c == '\n');
                _result.Left.Add(("NM0703", line, $"`{match.Value}` is in code that an `#if` leaves out."));
            }
        }
    }

    private bool CatchesArgumentOutOfRange() =>
        _root.DescendantNodes().OfType<CatchDeclarationSyntax>()
            .Any(c => c.Type.ToString().EndsWith("ArgumentOutOfRangeException", StringComparison.Ordinal))
        || _root.DescendantNodes().OfType<TypeOfExpressionSyntax>()
            .Any(t => t.Type.ToString().EndsWith("ArgumentOutOfRangeException", StringComparison.Ordinal));

    [GeneratedRegex(@"\bSpanByte\b|\bGC\.(Run|EnableGCMessages)\b|\bAssert\.(ThrowsException|Throws|IsInstanceOfType|IsNotInstanceOfType|IsType|IsNotType|DoesNotContains)\b")]
    private static partial Regex OldApi();
}
