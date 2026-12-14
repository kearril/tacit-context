using System.Text;

namespace TacitContext.Core.Injection;

internal static class TextFile
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static readonly char[] LineBreaks = ['\r', '\n', '\u2028', '\u2029', '\u0085'];

    public static (string Text, bool HasBom)? Read(string path) =>
        File.Exists(path) ? Decode(ReadSharedBytes(path)) : ("", false);

    public static (string Text, bool HasBom)? Decode(byte[] bytes)
    {
        var hasBom = bytes.AsSpan().StartsWith(Bom);
        try
        {
            return (StrictUtf8.GetString(hasBom ? bytes.AsSpan(3) : bytes), hasBom);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    // Open with FileShare.ReadWrite | Delete so background scans do not block external editors.
    public static byte[] ReadSharedBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public static void Write(string path, string text, bool hasBom)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = StrictUtf8.GetBytes(text);
        var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tacit-tmp";
        try
        {
            File.WriteAllBytes(temporary, hasBom ? [.. Bom, .. bytes] : bytes);
            Replace(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    // Retry with short backoff on Windows where another process (editor, indexer, AV) briefly locks the target.
    private static void Replace(string temporary, string path)
    {
        const int attempts = 6;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && attempt < attempts)
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(50 * attempt));
            }
        }
    }

    public static string NewlineOf(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
}
