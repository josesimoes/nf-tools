// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace nanoFramework.Tools.NanoMigrate.IO;

/// <summary>
/// Path helpers. Old projects use '\' and don't always match the case on disk.
/// </summary>
public static class Paths
{
    private static readonly string[] s_skippedFolders = ["bin", "obj", "packages", "node_modules"];

    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static bool Equal(
        string a,
        string b) => Comparer.Equals(Path.GetFullPath(a), Path.GetFullPath(b));

    /// <summary>
    /// Full path of a path written in a project file, with the case found on disk.
    /// </summary>
    public static string Resolve(
        string baseFolder,
        string relative)
    {
        string native = relative.Trim().Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(native, Path.GetFullPath(baseFolder));

        return File.Exists(full) || Directory.Exists(full) ? full : FixCase(full);
    }

    /// <summary>The path with the case that the files have on disk. Windows finds them with any case.</summary>
    public static string DiskCase(string full)
    {
        string root = Path.GetPathRoot(full) ?? "";
        string current = root;

        foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string? found = Directory.Exists(current)
                ? Directory.EnumerateFileSystemEntries(current, part).FirstOrDefault()
                : null;
            current = found ?? Path.Combine(current, part);
        }

        return current;
    }

    private static string FixCase(string full)
    {
        string root = Path.GetPathRoot(full) ?? "";
        string current = root;

        foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string next = Path.Combine(current, part);

            if (!File.Exists(next) && !Directory.Exists(next) && Directory.Exists(current))
            {
                next = Directory.EnumerateFileSystemEntries(current).FirstOrDefault(e => Comparer.Equals(Path.GetFileName(e), part)) ?? next;
            }

            current = next;
        }

        return current;
    }

    public static bool IsInside(
        string folder,
        string path)
    {
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;

        return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Relative path with '/', for the report.</summary>
    public static string Display(
        string baseFolder,
        string path) => Path.GetRelativePath(baseFolder, path).Replace('\\', '/');

    /// <summary>Relative path with '\', as written in project files.</summary>
    public static string ForProject(
        string baseFolder,
        string path) => Path.GetRelativePath(baseFolder, path).Replace('/', '\\');

    /// <summary>
    /// All files under a folder that match a pattern, without build output, packages and folders that start with a dot.
    /// </summary>
    public static IEnumerable<string> Find(
        string folder,
        string pattern,
        Func<string, bool>? skipFolder = null)
    {
        if (!Directory.Exists(folder))
        {
            yield break;
        }

        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, AttributesToSkip = 0 };

        foreach (string file in Directory.EnumerateFiles(folder, pattern, options).Order(StringComparer.Ordinal))
        {
            yield return file;
        }

        foreach (string child in Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(child);

            if (name.StartsWith('.') || s_skippedFolders.Contains(name, Comparer) || skipFolder?.Invoke(child) == true)
            {
                continue;
            }

            foreach (string file in Find(child, pattern, skipFolder))
            {
                yield return file;
            }
        }
    }

    /// <summary>Files that match an MSBuild wildcard.</summary>
    public static IEnumerable<string> Expand(
        string baseFolder,
        string include)
    {
        string normalized = include.Replace('\\', '/');

        if (!normalized.Contains('*') && !normalized.Contains('?'))
        {
            yield return Resolve(baseFolder, include);
            yield break;
        }

        int wildcard = normalized.IndexOfAny(['*', '?']);
        int slash = normalized.LastIndexOf('/', wildcard);
        string root = Resolve(baseFolder, slash < 0 ? "." : normalized[..slash]);
        string rest = normalized[(slash + 1)..];

        string regex = "^" + Regex.Escape(rest)
            .Replace(@"\*\*/", "(.*/)?")
            .Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*")
            .Replace(@"\?", "[^/]") + "$";

        if (!Directory.Exists(root))
        {
            yield break;
        }

        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (Regex.IsMatch(Path.GetRelativePath(root, file).Replace('\\', '/'), regex, RegexOptions.IgnoreCase))
            {
                yield return file;
            }
        }
    }
}
