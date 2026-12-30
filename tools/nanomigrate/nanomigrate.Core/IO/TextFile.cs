// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;

namespace nanoFramework.Tools.NanoMigrate.IO;

/// <summary>
/// A text file that is written back with the encoding and line endings it had.
/// </summary>
public sealed class TextFile
{
    private TextFile(
        string path,
        string text,
        Encoding encoding,
        byte[] preamble)
    {
        Path = path;
        Text = text;
        Encoding = encoding;
        Preamble = preamble;
    }

    public string Path { get; }

    public string Text { get; }

    public Encoding Encoding { get; }

    private byte[] Preamble { get; }

    public string NewLine => Text.Contains("\r\n") || !Text.Contains('\n') ? "\r\n" : "\n";

    public static TextFile Read(string path) => Decode(path, File.ReadAllBytes(path));

    public static TextFile Decode(
        string path,
        byte[] bytes)
    {
        foreach (Encoding candidate in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            byte[] preamble = candidate.GetPreamble();

            if (bytes.AsSpan().StartsWith(preamble))
            {
                return new TextFile(path, candidate.GetString(bytes, preamble.Length, bytes.Length - preamble.Length), candidate, preamble);
            }
        }

        try
        {
            var utf8 = new UTF8Encoding(false, true);
            return new TextFile(path, utf8.GetString(bytes), utf8, []);
        }
        catch (DecoderFallbackException)
        {
            // Latin1 maps every byte to a char and back, so an unknown code page survives the edit
            return new TextFile(path, Encoding.Latin1.GetString(bytes), Encoding.Latin1, []);
        }
    }

    /// <summary>The bytes of new content for this file.</summary>
    public byte[] Encode(string text) => [.. Preamble, .. Encoding.GetBytes(text)];
}
