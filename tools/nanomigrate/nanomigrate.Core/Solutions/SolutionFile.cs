// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.VisualStudio.SolutionPersistence;
using Microsoft.VisualStudio.SolutionPersistence.Model;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;
using nanoFramework.Tools.NanoMigrate.IO;

namespace nanoFramework.Tools.NanoMigrate.Solutions;

/// <summary>
/// Reads solutions and writes them as .slnx.
/// </summary>
public static class SolutionFile
{
    public static Task<SolutionModel> LoadAsync(string path)
    {
        ISolutionSerializer serializer = SolutionSerializers.GetSerializerByMoniker(path)
            ?? throw new InvalidDataException($"{path} isn't a solution");

        return serializer.OpenAsync(path, CancellationToken.None);
    }

    /// <summary>
    /// The solution with the new project files and without the deleted items, as .slnx.
    /// </summary>
    public static async Task<byte[]> ConvertAsync(
        string path,
        Func<string, bool> isDeleted)
    {
        // read again, because the model is changed
        SolutionModel model = await LoadAsync(path);
        string folder = Path.GetDirectoryName(path)!;

        foreach (SolutionProjectModel project in model.SolutionProjects)
        {
            if (project.FilePath.EndsWith(".nfproj", StringComparison.OrdinalIgnoreCase))
            {
                project.FilePath = project.FilePath[..^".nfproj".Length] + ".csproj";

                // the type follows from the extension now
                project.Type = string.Empty;
            }
        }

        foreach (SolutionFolderModel solutionFolder in model.SolutionFolders)
        {
            foreach (string file in (solutionFolder.Files ?? []).Where(f => isDeleted(Paths.Resolve(folder, f))).ToList())
            {
                solutionFolder.RemoveFile(file);
            }
        }

        string temporary = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".slnx");

        try
        {
            await SolutionSerializers.SlnXml.SaveAsync(temporary, model, CancellationToken.None);
            TextFile saved = TextFile.Read(temporary);
            string newLine = TextFile.Read(path).NewLine;
            string text = saved.Text.ReplaceLineEndings(newLine);

            return saved.Encode(text);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
