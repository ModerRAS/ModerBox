namespace ModerBox.Comtrade.WaveformViewer;

/// <summary>复用项目现有切换波形算法支持的事件检测类型。</summary>
public enum WaveformEventKind {
    /// <summary>合闸电阻投入时间：电流起始到电阻退出。</summary>
    ClosingResistor,
    /// <summary>选相合闸：参考电压过零点到对应相电流起始。</summary>
    SelectedPhaseClosing,
}

/// <summary>单相自动检测结果；Detected 为 true 时 FirstSample/SecondSample 可直接用于对齐双游标。</summary>
public sealed class WaveformPhaseEvent {
    public string Phase { get; init; } = "";
    public bool Detected { get; init; }
    public string CurrentChannelName { get; init; } = "";
    public string ReferenceChannelName { get; init; } = "";
    public string ReferenceLabel { get; init; } = "";
    public int FirstSample { get; init; }
    public int SecondSample { get; init; }
    public double IntervalMs { get; init; }
    public double Confidence { get; init; }
    public string Reason { get; init; } = "";
    public string PhaseLabel => Phase + " 相";
}

/// <summary>三相自动检测报告。Best 始终按 A、B、C 的稳定顺序选择首个检出相。</summary>
public sealed class WaveformEventDetectionReport {
    public WaveformEventKind Kind { get; init; }
    public string Title { get; init; } = "";
    public string Summary { get; init; } = "";
    public string MethodText { get; init; } = "";
    public string FirstMarkerLabel { get; init; } = "";
    public string SecondMarkerLabel { get; init; } = "";
    public IReadOnlyList<WaveformPhaseEvent> Phases { get; init; } = Array.Empty<WaveformPhaseEvent>();
    public WaveformPhaseEvent? Best => Phases.FirstOrDefault(p => p.Detected);
    public bool HasDetection => Best != null;
}

/// <summary>单个模拟量通道的在一次/二次显示口径下的各次谐波有效值。</summary>
public sealed class WaveformHarmonicOrder {
    public int Order { get; init; }
    public double RawRms { get; init; }
    public double Rms { get; init; }
}

public sealed class WaveformHarmonicChannel {
    public WaveformChannel Channel { get; init; } = null!;
    public string ChannelName { get; init; } = "";
    public string Unit { get; init; } = "";
    public double ScaleFactor { get; init; } = 1;
    public IReadOnlyList<WaveformHarmonicOrder> Orders { get; init; } = Array.Empty<WaveformHarmonicOrder>();
}

public sealed class WaveformHarmonicReport {
    public string FileName { get; init; } = "";
    public bool UsesPrimaryValues { get; init; }
    public IReadOnlyList<WaveformHarmonicChannel> Channels { get; init; } = Array.Empty<WaveformHarmonicChannel>();
}
