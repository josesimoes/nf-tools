// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace nanoFramework.Tools.NanoMigrate.Projects;

/// <summary>An InternalsVisibleTo attribute.</summary>
public sealed record FriendAssembly(
    string Name,
    string? PublicKey);

/// <summary>
/// The assembly attributes of an AssemblyInfo.cs file.
/// </summary>
public sealed class AssemblyInfoFile
{
    /// <summary>Attribute name to the property that replaces it.</summary>
    public static readonly IReadOnlyDictionary<string, string> Properties = new Dictionary<string, string>
    {
        ["AssemblyTitle"] = "AssemblyTitle",
        ["AssemblyProduct"] = "Product",
        ["AssemblyCopyright"] = "Copyright",
        ["AssemblyTrademark"] = "Trademark",
        ["AssemblyDescription"] = "Description",
        ["AssemblyCompany"] = "Company",
        ["AssemblyVersion"] = "AssemblyVersion",
        ["AssemblyFileVersion"] = "FileVersion",
        ["AssemblyInformationalVersion"] = "InformationalVersion",
    };

    private static readonly HashSet<string> s_removed = ["ComVisible", "Guid", "AssemblyConfiguration", "AssemblyNativeVersion"];

    private readonly string _text;
    private readonly CompilationUnitSyntax _root;

    private AssemblyInfoFile(string text)
    {
        _text = text;
        _root = (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(text).GetRoot();
        Read();
    }

    /// <summary>Values that move to properties, without the empty ones.</summary>
    public Dictionary<string, string> Values { get; } = [];

    public List<FriendAssembly> Friends { get; } = [];

    public string? NativeVersion { get; private set; }

    /// <summary>Set when an attribute that would move can't be moved, so the whole file has to stay.</summary>
    public bool CantMove { get; private set; }

    public static AssemblyInfoFile Parse(string text) => new(text);

    private void Read()
    {
        CantMove = _root.DescendantTrivia(descendIntoTrivia: true).Any(t => t.IsKind(SyntaxKind.IfDirectiveTrivia));

        foreach (AttributeSyntax attribute in AssemblyAttributes())
        {
            string name = NameOf(attribute);

            if (name == "InternalsVisibleTo")
            {
                if (PlainText(attribute) is { } friend)
                {
                    string[] parts = friend.Split(',', 2);
                    string? key = parts.Length == 2 && parts[1].Trim().StartsWith("PublicKey=", StringComparison.OrdinalIgnoreCase)
                        ? parts[1].Trim()["PublicKey=".Length..].Trim()
                        : null;

                    Friends.Add(new FriendAssembly(parts[0].Trim(), key));
                }
                else
                {
                    CantMove = true;
                }
            }
            else if (name == "AssemblyNativeVersion")
            {
                NativeVersion = PlainText(attribute) ?? attribute.ArgumentList?.Arguments.ToString() ?? "";
            }
            else if (Properties.ContainsKey(name))
            {
                if (PlainText(attribute) is not { } value)
                {
                    CantMove = true;
                }
                else if (value.Length > 0)
                {
                    Values[name] = value;
                }
            }
        }
    }

    private IEnumerable<AttributeSyntax> AssemblyAttributes() =>
        _root.AttributeLists
            .Where(l => l.Target?.Identifier.IsKind(SyntaxKind.AssemblyKeyword) == true)
            .SelectMany(l => l.Attributes);

    private static string NameOf(AttributeSyntax attribute)
    {
        NameSyntax name = attribute.Name;
        string text = name switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            SimpleNameSyntax simple => simple.Identifier.Text,
            _ => name.ToString(),
        };

        return text.EndsWith("Attribute", StringComparison.Ordinal) ? text[..^"Attribute".Length] : text;
    }

    /// <summary>The only argument, when it's text written in the file.</summary>
    private static string? PlainText(AttributeSyntax attribute) =>
        attribute.ArgumentList is { Arguments: [{ NameEquals: null } argument] } ? Constant(argument.Expression) : null;

    private static string? Constant(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => literal.Token.ValueText,
        BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression)
            && Constant(binary.Left) is { } left && Constant(binary.Right) is { } right => left + right,
        ParenthesizedExpressionSyntax parenthesized => Constant(parenthesized.Expression),
        _ => null,
    };

    private static bool Goes(
        AttributeSyntax attribute,
        bool keepFriends)
    {
        string name = NameOf(attribute);

        return Properties.ContainsKey(name) || s_removed.Contains(name) || (name == "InternalsVisibleTo" && !keepFriends);
    }

    /// <summary>
    /// The file without the attributes that moved or aren't needed, or null when nothing is left.
    /// </summary>
    /// <param name="keepFriends">Set for test projects, where InternalsVisibleTo stays in the file.</param>
    public string? Remaining(bool keepFriends)
    {
        var changes = new List<TextChange>();
        bool left = _root.Members.Count > 0 || _root.Externs.Count > 0;

        foreach (AttributeListSyntax list in _root.AttributeLists)
        {
            if (list.Target?.Identifier.IsKind(SyntaxKind.AssemblyKeyword) != true)
            {
                left = true;
                continue;
            }

            var kept = list.Attributes.Where(a => !Goes(a, keepFriends)).ToList();

            if (kept.Count == list.Attributes.Count)
            {
                left = true;
            }
            else if (kept.Count > 0)
            {
                left = true;
                changes.Add(new TextChange(list.Span, "[assembly: " + string.Join(", ", kept.Select(a => a.ToString())) + "]"));
            }
            else
            {
                changes.Add(new TextChange(WholeLines(list.Span), ""));
            }
        }

        if (!left)
        {
            return null;
        }

        return SourceText.From(_text, Encoding.UTF8).WithChanges(changes).ToString();
    }

    private TextSpan WholeLines(TextSpan span)
    {
        int start = span.Start;
        int end = span.End;

        while (start > 0 && _text[start - 1] is ' ' or '\t')
        {
            start--;
        }

        while (end < _text.Length && _text[end] is ' ' or '\t' or '\r')
        {
            end++;
        }

        if (end < _text.Length && _text[end] == '\n')
        {
            end++;
        }

        return TextSpan.FromBounds(start, end);
    }
}
