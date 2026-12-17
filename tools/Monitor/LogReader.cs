using System;
using System.IO;
using System.Text;

internal sealed class LogReader
{
    long offset;
    string partial = "";
    public static string Accept(string line)
    {
        int end = line.IndexOf(']');
        if (!line.StartsWith("[") || end < 1) return null;
        string header = line.Substring(0, end).TrimEnd();
        string source = header.EndsWith("CUNeural Navigator") ? "Navigator" :
                        header.EndsWith("CUNeural Assist") ? "Assist" : null;
        if (source == null) return null;
        string msg = line.Substring(end + 1).Trim();
        foreach (string prefix in new[] { "focus=", "input ", "navigation end=", "targeting=", "pick ",
            "safety ", "runtime=", "virtual input installed", "Installed scoped", "Unsupported game",
            "could not install", "navigation error" })
            if (msg.StartsWith(prefix, StringComparison.Ordinal)) return source + " | " + msg;
        return null;
    }

    public void Poll(string path, Action<string> emit)
    {
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (stream.Length < offset) { offset = 0; partial = ""; }
            stream.Position = offset;
            if (offset == stream.Length) return;
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var lines = (partial + reader.ReadToEnd()).Split('\n');
                offset = stream.Position;
                partial = lines[lines.Length - 1];
                for (int i = 0; i + 1 < lines.Length; i++)
                {
                    var msg = Accept(lines[i]);
                    if (msg != null) emit(msg);
                }
            }
        }
    }
}
