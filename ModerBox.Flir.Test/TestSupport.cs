namespace ModerBox.Flir.Test;

internal sealed class TempDirectory : IDisposable {
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ModerBox.Flir.Test", Guid.NewGuid().ToString("N"));

    public TempDirectory() { Directory.CreateDirectory(Path); }

    public void Dispose() {
        try { Directory.Delete(Path, true); } catch { /* 测试清理尽力而为 */ }
    }
}
