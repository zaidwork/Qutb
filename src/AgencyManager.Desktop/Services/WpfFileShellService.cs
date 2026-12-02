using System.Diagnostics;
using System.IO;
using AgencyManager.Core.Interfaces;

namespace AgencyManager.Desktop.Services;

/// <summary>
/// تنفيذ سطح المكتب (WPF) لفتح المستندات المؤرشفة ومجلداتها بأمان عبر مستكشف ويندوز.
/// </summary>
public sealed class WpfFileShellService : IFileShellService
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf",
        ".html"
    };

    public bool IsNativeShellSupported => true;

    private static bool IsUnsafeShellPath(string rawPath) =>
        string.IsNullOrWhiteSpace(rawPath) ||
        rawPath.StartsWith(@"\\", StringComparison.Ordinal) ||
        rawPath.StartsWith("//", StringComparison.Ordinal) ||
        rawPath.Any(c => char.IsControl(c) || c == '"');

    public bool OpenFile(string fullPath)
    {
        if (IsUnsafeShellPath(fullPath)) return false;
        var resolved = Path.GetFullPath(fullPath);
        if (resolved.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(resolved)) return false;
        var ext = Path.GetExtension(resolved);
        if (!AllowedExtensions.Contains(ext)) return false;

        try
        {
            Process.Start(new ProcessStartInfo(resolved) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool RevealInFolder(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        var resolved = Path.GetFullPath(fullPath);
        if (!File.Exists(resolved) || resolved.Contains('"')) return false;

        try
        {
            var psi = new ProcessStartInfo("explorer.exe")
            {
                Arguments = $"/select,\"{resolved}\"",
                UseShellExecute = false
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool OpenFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return false;
        var resolved = Path.GetFullPath(folderPath);
        try
        {
            if (!Directory.Exists(resolved))
            {
                Directory.CreateDirectory(resolved);
            }
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(resolved);
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
