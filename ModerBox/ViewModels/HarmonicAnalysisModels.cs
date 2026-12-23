using System.Globalization;
using ModerBox.Comtrade.WaveformViewer;

namespace ModerBox.ViewModels;

/// <summary>谐波结果窗口的单行展示模型。</summary>
public sealed class HarmonicOrderRow {
    public int Order { get; init; }
    public string Title => Order switch {
        0 => "0 次 · 直流分量",
        1 => "1 次 · 基波",
        _ => $"{Order} 次谐波",
    };
    public double Rms { get; init; }
    public double FundamentalRms { get; init; }
    public string Unit { get; init; } = "";
    public string RmsText => $"{FormatNumber(Rms)} {Unit}".TrimEnd();
    public string PercentText {
        get {
            if (Order == 0) return "—";
            if (Order == 1) return "100%";
            if (FundamentalRms <= 1e-12) return "—";
            return (Rms / FundamentalRms * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        }
    }

    public static string FormatNumber(double value) {
        if (!double.IsFinite(value)) return "0";
        return value.ToString("G6", CultureInfo.InvariantCulture);
    }
}

public sealed class HarmonicChannelItem {
    public WaveformHarmonicChannel Result { get; }
    public HarmonicChannelItem(WaveformHarmonicChannel result) => Result = result;
    public override string ToString() => Result.ChannelName;
}
