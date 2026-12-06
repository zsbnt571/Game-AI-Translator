using System.Text;

namespace ScreenshotTranslationUiTester;

internal static class AppLog
{
    private static readonly object Gate = new();
    private const int MaxBytes = 2 * 1024 * 1024;
    private const int Generations = 5;
    public static string Root => AppDataPaths.LogsRoot;
    public static string LastError { get; private set; } = "";

    public static void Write(string category, string message, Exception? error = null)
    {
        try
        {
            var safe = SafeDiagnosticOutput.Compose(message, error);
            if (error is not null) LastError = SafeDiagnosticOutput.ExceptionSummary(error);
            string line = $"{DateTimeOffset.Now:O} {safe}{Environment.NewLine}";
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            lock (Gate)
            {
                Directory.CreateDirectory(Root);
                string path = Path.Combine(Root, $"{category}.log");
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int count = Math.Min(bytes.Length - offset, MaxBytes - Encoding.UTF8.Preamble.Length);
                    // A very large diagnostic continues in the next generation at a UTF-8 character boundary.
                    while (offset + count < bytes.Length && (bytes[offset + count] & 0xC0) == 0x80) count--;
                    var file = new FileInfo(path);
                    if (file.Exists && file.Length + count > MaxBytes) Rotate(path);
                    using var output = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                    if (output.Length == 0) output.Write(Encoding.UTF8.Preamble);
                    output.Write(bytes, offset, count);
                    offset += count;
                }
            }
        }
        catch { /* Diagnostics must never block screenshot/OCR/translation on an I/O error. */ }
    }

    private static void Rotate(string path)
    {
        for (int to = Generations; to > 1; to--)
        {
            string from = path + "." + (to - 1);
            if (File.Exists(from)) File.Move(from, path + "." + to, true);
        }
        File.Move(path, path + ".1", true);
    }
}
