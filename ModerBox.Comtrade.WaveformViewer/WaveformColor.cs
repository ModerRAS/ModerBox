namespace ModerBox.Comtrade.WaveformViewer;

/// <summary>与显示框架无关的 RGB 颜色。</summary>
public readonly record struct WaveformColor(byte R, byte G, byte B) {
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public static WaveformColor FromHex(string? value, WaveformColor fallback) {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        string hex = value.Trim().TrimStart('#');
        if (hex.Length == 8) hex = hex[2..];
        if (hex.Length != 6 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint rgb))
            return fallback;
        return new WaveformColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    // RSA ACgraph 的相别色（黄/绿/红/蓝）。
    public static readonly WaveformColor PhaseA = new(255, 255, 0);
    public static readonly WaveformColor PhaseB = new(0, 255, 0);
    public static readonly WaveformColor PhaseC = new(255, 0, 0);
    public static readonly WaveformColor PhaseN = new(0, 0, 255);
    public static readonly WaveformColor Grid = new(100, 100, 100);
    public static readonly WaveformColor White = new(255, 255, 255);
    public static readonly WaveformColor Cursor0 = new(0, 255, 255);
    public static readonly WaveformColor Cursor1 = new(255, 0, 255);
    public static readonly WaveformColor RangeMark = new(255, 60, 60);

    /// <summary>参考应用 ACgraph.PageInfo.ChannelColor 的 15 色循环调色板。</summary>
    public static readonly IReadOnlyList<WaveformColor> Palette = new WaveformColor[] {
        new(128, 0, 0), new(0, 128, 0), new(0, 0, 128), new(128, 128, 0), new(0, 128, 128),
        new(128, 0, 128), new(128, 255, 0), new(0, 128, 255), new(255, 0, 128), new(225, 128, 0),
        new(0, 225, 128), new(128, 0, 225), new(128, 128, 255), new(255, 128, 128), new(128, 255, 128)
    };
}