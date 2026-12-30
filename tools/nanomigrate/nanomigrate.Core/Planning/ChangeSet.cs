// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using nanoFramework.Tools.NanoMigrate.IO;

namespace nanoFramework.Tools.NanoMigrate.Planning;

/// <summary>
/// The files that the migration creates, changes and deletes. Nothing is on disk until it's applied.
/// </summary>
public sealed class ChangeSet
{
    private readonly Dictionary<string, byte[]> _writes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _deletes = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, byte[]> Writes => _writes;

    public IReadOnlyCollection<string> Deletes => _deletes;

    public void Write(
        string path,
        byte[] content)
    {
        path = Path.GetFullPath(path);
        _deletes.Remove(path);
        _writes[path] = content;
    }

    public void Delete(string path)
    {
        path = Path.GetFullPath(path);
        _writes.Remove(path);
        _deletes.Add(path);
    }

    public bool IsDeleted(string path) => _deletes.Contains(Path.GetFullPath(path));

    /// <summary>The file as it will be: with the pending changes.</summary>
    public TextFile Read(string path)
    {
        path = Path.GetFullPath(path);

        return _writes.TryGetValue(path, out byte[]? content) ? TextFile.Decode(path, content) : TextFile.Read(path);
    }

    public void Add(ChangeSet other)
    {
        foreach ((string path, byte[] content) in other._writes)
        {
            Write(path, content);
        }

        foreach (string path in other._deletes)
        {
            Delete(path);
        }
    }
}
