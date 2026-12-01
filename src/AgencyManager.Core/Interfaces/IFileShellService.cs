namespace AgencyManager.Core.Interfaces;

/// <summary>
/// واجهة تجريدية لفتح الملفات والمجلدات عبر نظام التشغيل (مفعّلة في Desktop ومعطّلة بأمان في Web).
/// </summary>
public interface IFileShellService
{
    bool IsNativeShellSupported { get; }
    bool OpenFile(string fullPath);
    bool RevealInFolder(string fullPath);
    bool OpenFolder(string folderPath);
}

public sealed class NoopFileShellService : IFileShellService
{
    public bool IsNativeShellSupported => false;
    public bool OpenFile(string fullPath) => false;
    public bool RevealInFolder(string fullPath) => false;
    public bool OpenFolder(string folderPath) => false;
}
