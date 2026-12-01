using System.Text;

namespace AgencyManager.Infrastructure.Services;

/// <summary>
/// كتابة ملفات ذرية مقاومة لانقطاع الكهرباء (Write-Temp + WriteThrough FlushToDisk + Atomic Rename).
/// </summary>
public static class AtomicFileWriter
{
    public static void WriteAllTextAtomic(string path, string content, Encoding? encoding = null, bool restrictiveUnixMode = false)
    {
        var enc = encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        WriteAllBytesAtomic(path, enc.GetBytes(content ?? string.Empty), restrictiveUnixMode);
    }

    public static void WriteAllBytesAtomic(string path, byte[] bytes, bool restrictiveUnixMode = false)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Target path cannot be empty.", nameof(path));
        ArgumentNullException.ThrowIfNull(bytes);

        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(
                tmpPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            if (restrictiveUnixMode && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tmpPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    File.Move(tmpPath, fullPath, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 2)
                {
                    Thread.Sleep(35 * (attempt + 1));
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
            catch { }
        }
    }
}
