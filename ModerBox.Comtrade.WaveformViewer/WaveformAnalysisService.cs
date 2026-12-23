using System.Globalization;
using System.Text.RegularExpressions;
using ModerBox.Comtrade.FilterWaveform;
using HarmonicCalculator = ModerBox.Comtrade.Harmonic.Harmonic;

namespace ModerBox.Comtrade.WaveformViewer;

/// <summary>
/// 波形查看器的分析适配层。谐波有效值、合闸电阻检测、电压过零/电流起始检测均
/// 直接调用本仓库 <c>ModerBox.Comtrade.Harmonic</c> 与 <c>ModerBox.Comtrade.FilterWaveform</c>
/// 的现有实现，这里只负责从当前录波选通道、转换显示口径并生成可对齐的采样点。
/// </summary>
public static class WaveformAnalysisService {
    private static readonly string[] Phases = { "A", "B", "C" };
    private static readonly Regex VoltageNameRegex = new(@"(?:^|[^A-Z])(?:[0-9]*(?:TV|PT|VT))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CurrentNameRegex = new(@"(?:^|[^A-Z])(?:[0-9]*(?:TA|CT|IT))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PhaseInNameRegex = new(@"(?<![A-Z])([ABC])\s*相|(?:^|[-_\s])([ABC])(?=$|[-_\s])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private enum AnalogQuantity { Unknown, Voltage, Current }

    public static Task<WaveformHarmonicReport> AnalyzeHarmonicsAsync(WaveformDocument document, bool usePrimaryValues = false) {
        ArgumentNullException.ThrowIfNull(document);
        return Task.Run(() => AnalyzeHarmonics(document, usePrimaryValues));
    }

    /// <summary>直接调用现有 Harmonic.Calculate(false) 的全录波逐通道、逐次数最大 RMS。</summary>
    public static WaveformHarmonicReport AnalyzeHarmonics(WaveformDocument document, bool usePrimaryValues = false) {
        ArgumentNullException.ThrowIfNull(document);
        var calculator = new HarmonicCalculator { comtradeInfo = document.Info };
        var raw = calculator.Calculate(HighPrecision: false);
        var channels = new List<WaveformHarmonicChannel>(document.AnalogChannels.Count);
        for (int i = 0; i < document.AnalogChannels.Count; i++) {
            var channel = document.AnalogChannels[i];
            double factor = usePrimaryValues ? channel.PrimaryDisplayFactor : 1;
            var orders = new List<WaveformHarmonicOrder>(11);
            for (int order = 0; order <= 10; order++) {
                int index = i * 11 + order;
                double rawRms = index >= 0 && index < raw.Count ? raw[index].HarmonicRms : 0;
                if (!double.IsFinite(rawRms)) rawRms = 0;
                orders.Add(new WaveformHarmonicOrder {
                    Order = order,
                    RawRms = rawRms,
                    Rms = rawRms * factor,
                });
            }
            channels.Add(new WaveformHarmonicChannel {
                Channel = channel,
                ChannelName = channel.Name,
                Unit = channel.Unit,
                ScaleFactor = factor,
                Orders = orders,
            });
        }
        return new WaveformHarmonicReport {
            FileName = document.FileName,
            UsesPrimaryValues = usePrimaryValues,
            Channels = channels,
        };
    }

    /// <summary>自动匹配 A/B/C 相通道并复用项目现有算法检测事件；不会修改游标或视口。</summary>
    public static WaveformEventDetectionReport AnalyzeSwitchEvents(WaveformDocument document, WaveformEventKind kind) {
        ArgumentNullException.ThrowIfNull(document);
        return kind == WaveformEventKind.ClosingResistor
            ? AnalyzeClosingResistor(document)
            : AnalyzeSelectedPhaseClosing(document);
    }

    private static WaveformEventDetectionReport AnalyzeClosingResistor(WaveformDocument document) {
        double samplingRate = ResolveSamplingRate(document);
        var detector = new ClosingResistorExitDetector(samplingRate);
        var phases = new List<WaveformPhaseEvent>(3);
        foreach (string phase in Phases) {
            var current = PickChannel(document, phase, AnalogQuantity.Current);
            if (current == null) {
                phases.Add(NotDetected(phase, $"未找到 {phase} 相电流通道"));
                continue;
            }
            var detected = detector.DetectClosingResistorDuration(current.AnalogData);
            if (detected == null
                || detected.CurrentStartIndex < 0 || detected.ResistorExitIndex <= detected.CurrentStartIndex
                || detected.CurrentStartIndex >= document.SampleCount || detected.ResistorExitIndex >= document.SampleCount) {
                phases.Add(NotDetected(phase, $"未检出有效的合闸电阻投入区间（{current.Name}）", current.Name));
                continue;
            }
            double intervalMs = Math.Max(0, document.TimeAt(detected.ResistorExitIndex) - document.TimeAt(detected.CurrentStartIndex));
            phases.Add(new WaveformPhaseEvent {
                Phase = phase,
                Detected = true,
                CurrentChannelName = current.Name,
                ReferenceChannelName = current.Name,
                ReferenceLabel = "电流起始（电阻投入）",
                FirstSample = detected.CurrentStartIndex,
                SecondSample = detected.ResistorExitIndex,
                IntervalMs = intervalMs,
                Confidence = detected.Confidence,
            });
        }
        return BuildEventReport(
            WaveformEventKind.ClosingResistor,
            "合闸电阻自动检测",
            "电流起始（电阻投入）",
            "电阻退出",
            "复用项目现有合闸电阻检测：X0 对齐电流起始（电阻投入），X1 对齐电阻退出；Δt 即电阻投入时间。",
            phases);
    }

    private static WaveformEventDetectionReport AnalyzeSelectedPhaseClosing(WaveformDocument document) {
        var phases = new List<WaveformPhaseEvent>(3);
        foreach (string phase in Phases) {
            var voltage = PickChannel(document, phase, AnalogQuantity.Voltage);
            var current = PickChannel(document, phase, AnalogQuantity.Current);
            if (voltage == null || current == null) {
                string missing = voltage == null && current == null ? "电压和电流" : voltage == null ? "电压" : "电流";
                phases.Add(NotDetected(phase, $"未找到 {phase} 相{missing}通道"));
                continue;
            }
            int intervalSamples = document.Info.VoltageZeroCrossToCurrentStartInterval(voltage.OriginalName, current.OriginalName);
            int currentStart = ResolveCurrentStart(document, current.OriginalName);
            int zeroIndex = currentStart - intervalSamples;
            if (intervalSamples <= 0 || currentStart <= 0 || zeroIndex < 0 || currentStart >= document.SampleCount) {
                phases.Add(NotDetected(phase, $"未检出有效的电压过零点与电流起始关联（{voltage.Name} / {current.Name}）", current.Name, voltage.Name));
                continue;
            }
            double intervalMs = Math.Max(0, document.TimeAt(currentStart) - document.TimeAt(zeroIndex));
            phases.Add(new WaveformPhaseEvent {
                Phase = phase,
                Detected = true,
                CurrentChannelName = current.Name,
                ReferenceChannelName = voltage.Name,
                ReferenceLabel = "电压过零点",
                FirstSample = zeroIndex,
                SecondSample = currentStart,
                IntervalMs = intervalMs,
                Confidence = 1.0,
            });
        }
        return BuildEventReport(
            WaveformEventKind.SelectedPhaseClosing,
            "选相合闸自动检测",
            "电压过零点",
            "电流起始",
            "复用项目现有选相合闸检测：X0 对齐对应相电压过零点，X1 对齐电流起始；Δt 即合闸时间。",
            phases);
    }

    private static int ResolveCurrentStart(WaveformDocument document, string originalName) {
        int start = document.Info.DetectCurrentStartIndexWithSlidingWindow(originalName);
        if (start <= 0) {
            var analog = document.Info.AData.GetACFilterAnalog(originalName);
            start = analog?.DetectCurrentStartIndex() ?? 0;
        }
        return start;
    }

    private static WaveformEventDetectionReport BuildEventReport(
        WaveformEventKind kind, string title, string firstLabel, string secondLabel, string method, List<WaveformPhaseEvent> phases) {
        var best = phases.FirstOrDefault(p => p.Detected);
        string summary = best == null
            ? "未检出可对齐的事件，请检查通道与波形条件。"
            : string.Format(CultureInfo.InvariantCulture, "已定位 {0} 相 · {1:0.00} ms（{2} → {3}），X0 / X1 已对齐。", best.Phase, best.IntervalMs, firstLabel, secondLabel);
        return new WaveformEventDetectionReport {
            Kind = kind,
            Title = title,
            Summary = summary,
            MethodText = method,
            FirstMarkerLabel = firstLabel,
            SecondMarkerLabel = secondLabel,
            Phases = phases,
        };
    }

    private static WaveformPhaseEvent NotDetected(string phase, string reason, string currentName = "", string referenceName = "") => new() {
        Phase = phase,
        Detected = false,
        Reason = reason,
        CurrentChannelName = currentName,
        ReferenceChannelName = referenceName,
    };

    private static double ResolveSamplingRate(WaveformDocument document) {
        if (document.Info.Samp > 0) return document.Info.Samp;
        if (document.SampleCount > 1) {
            double interval = document.SampleIntervalMsAt(0);
            if (interval > 0) return 1000.0 / interval;
        }
        return 10000.0;
    }

    private static WaveformChannel? PickChannel(WaveformDocument document, string phase, AnalogQuantity quantity) {
        return document.AnalogChannels
            .Where(channel => GetPhase(channel) == phase && GetQuantity(channel) == quantity)
            .OrderByDescending(channel => PreferenceScore(channel, quantity))
            .ThenBy(channel => channel.Index)
            .FirstOrDefault();
    }

    private static int PreferenceScore(WaveformChannel channel, AnalogQuantity quantity) {
        int score = 0;
        string unit = (channel.Unit ?? "").Trim().ToLowerInvariant().Replace(" ", "");
        if (quantity == AnalogQuantity.Voltage && IsVoltageUnit(unit)) score += 16;
        if (quantity == AnalogQuantity.Current && IsCurrentUnit(unit)) score += 16;
        string name = channel.OriginalName;
        if (name.Contains("滤波器", StringComparison.Ordinal)) score += 8;
        if (quantity == AnalogQuantity.Current && name.Contains("电流", StringComparison.Ordinal)) score += 4;
        if (quantity == AnalogQuantity.Voltage && name.Contains("电压", StringComparison.Ordinal)) score += 4;
        return score;
    }

    private static AnalogQuantity GetQuantity(WaveformChannel channel) {
        string unit = (channel.Unit ?? "").Trim().ToLowerInvariant().Replace(" ", "");
        if (IsVoltageUnit(unit)) return AnalogQuantity.Voltage;
        if (IsCurrentUnit(unit)) return AnalogQuantity.Current;
        string name = channel.OriginalName ?? "";
        if (name.Contains("电压", StringComparison.Ordinal) || name.Contains("voltage", StringComparison.OrdinalIgnoreCase)) return AnalogQuantity.Voltage;
        if (name.Contains("电流", StringComparison.Ordinal) || name.Contains("current", StringComparison.OrdinalIgnoreCase)) return AnalogQuantity.Current;
        if (VoltageNameRegex.IsMatch(name)) return AnalogQuantity.Voltage;
        if (CurrentNameRegex.IsMatch(name)) return AnalogQuantity.Current;
        string normalized = name.Trim().ToUpperInvariant();
        if (normalized.StartsWith('U')) return AnalogQuantity.Voltage;
        if (normalized.StartsWith('I')) return AnalogQuantity.Current;
        return AnalogQuantity.Unknown;
    }

    private static bool IsVoltageUnit(string unit) => unit is "v" or "kv" or "mv" or "伏" or "千伏";
    private static bool IsCurrentUnit(string unit) => unit is "a" or "ka" or "ma" or "安" or "千安";

    private static string? GetPhase(WaveformChannel channel) {
        string declared = (channel.Phase ?? "").Trim().ToUpperInvariant().Replace("相", "").Trim();
        if (declared.Length == 1 && declared[0] is 'A' or 'B' or 'C') return declared;
        string name = channel.OriginalName ?? "";
        var match = PhaseInNameRegex.Match(name);
        if (match.Success) {
            string value = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            return value.ToUpperInvariant();
        }
        match = Regex.Match(name, @"(?<![A-Z])(?:U|I|UX|IX|UA|IA)([ABC])(?=$|[^A-Z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }
}
