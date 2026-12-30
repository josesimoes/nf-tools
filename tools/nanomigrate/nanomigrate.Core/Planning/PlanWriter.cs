// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace nanoFramework.Tools.NanoMigrate.Planning;

/// <summary>Writing failed halfway.</summary>
public sealed class PlanWriteException(
    string message,
    IReadOnlyList<string> written,
    IReadOnlyList<string> deleted,
    Exception inner)
    : Exception(message, inner)
{
    public IReadOnlyList<string> Written { get; } = written;

    public IReadOnlyList<string> Deleted { get; } = deleted;
}

/// <summary>The disk, so that a test can make it fail.</summary>
public interface IFileSystem
{
    void Write(
        string path,
        byte[] content);

    void Delete(string path);
}

/// <summary>The real disk.</summary>
public sealed class DiskFileSystem : IFileSystem
{
    public void Write(
        string path,
        byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    public void Delete(string path) => File.Delete(path);
}

/// <summary>
/// Puts a plan on disk. The old files are deleted only after all the new ones are written.
/// </summary>
public static class PlanWriter
{
    public static void Apply(
        ChangeSet changes,
        IFileSystem? files = null)
    {
        files ??= new DiskFileSystem();
        var written = new List<string>();
        var deleted = new List<string>();

        try
        {
            foreach ((string path, byte[] content) in changes.Writes.OrderBy(w => w.Key, StringComparer.Ordinal))
            {
                files.Write(path, content);
                written.Add(path);
            }

            foreach (string path in changes.Deletes.Order(StringComparer.Ordinal))
            {
                files.Delete(path);
                deleted.Add(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PlanWriteException(ex.Message, written, deleted, ex);
        }
    }
}
