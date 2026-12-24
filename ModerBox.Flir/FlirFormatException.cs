namespace ModerBox.Flir;

/// <summary>不是受支持的 FLIR 辐射 JPEG，或其中的元数据不完整。</summary>
public sealed class FlirFormatException : Exception {
    public FlirFormatException(string message) : base(message) { }
    public FlirFormatException(string message, Exception innerException) : base(message, innerException) { }
}
