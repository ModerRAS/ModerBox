using ModerBox.Comtrade;

namespace ModerBox.Comtrade.WaveformViewer;

/// <summary>通道目录项。模拟量和状态量共用同一外观，便于左侧通道树和画布统一引用。</summary>
public sealed class WaveformChannel {
    public WaveformColor DefaultColor { get; init; } = WaveformColor.Palette[0];
    public string DocumentName { get; init; } = "";
    public string DocumentPath { get; init; } = "";
    public int DocumentOrder { get; init; }
    public int Index { get; init; }
    public bool IsAnalog { get; init; }
    public string OriginalName { get; init; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Phase { get; set; } = "";
    public double[] AnalogData { get; init; } = Array.Empty<double>();
    public int[] DigitalData { get; init; } = Array.Empty<int>();
    /// <summary>COMTRADE 一次侧额定值（原文件 primary 字段）。</summary>
    public double PrimaryRated { get; init; } = 1;
    /// <summary>COMTRADE 二次侧额定值（原文件 secondary 字段）。</summary>
    public double SecondaryRated { get; init; } = 1;
    /// <summary>原文件 PS 标识为 S：采样值按二次侧存储，可直接换算到一次侧。</summary>
    public bool IsSecondaryValue { get; init; }
    public double DataMin { get; init; }
    public double DataMax { get; init; }
    public int SampleCount { get; init; }
    public string KindName => IsAnalog ? "模拟量" : "状态量";
    public string Key => $"{DocumentName}::{KindName}::{Index}";
    /// <summary>显示一次值时使用的换算系数；原文件已经是 P 标识或额定值无效时为 1。</summary>
    public double PrimaryDisplayFactor => IsAnalog && IsSecondaryValue
        && double.IsFinite(PrimaryRated) && double.IsFinite(SecondaryRated)
        && PrimaryRated > 0 && SecondaryRated > 0
        ? PrimaryRated / SecondaryRated : 1;
    /// <summary>当前是否具备可显示的一次值换算（S 存储且变比非 1）。</summary>
    public bool HasPrimaryDisplayConversion => Math.Abs(PrimaryDisplayFactor - 1) > 1e-12;

    public double GetAnalogValue(int sample) {
        if (AnalogData.Length == 0) return 0;
        int index = Math.Clamp(sample, 0, AnalogData.Length - 1);
        double value = AnalogData[index];
        return double.IsFinite(value) ? value : 0;
    }

    public int GetDigitalValue(int sample) {
        if (DigitalData.Length == 0) return 0;
        int index = Math.Clamp(sample, 0, DigitalData.Length - 1);
        return DigitalData[index] == 0 ? 0 : 1;
    }

    public string ValueTextAt(int sample) => IsAnalog
        ? $"{GetAnalogValue(sample):0.###} {Unit}".TrimEnd()
        : GetDigitalValue(sample).ToString();
}

/// <summary>已解析的录波文档。负责把现有 ComtradeInfo 转成适合绘制和测量的数组。</summary>
public sealed class WaveformDocument {
    public Guid Id { get; } = Guid.NewGuid();
    public string FilePath { get; init; } = "";
    public string FileName { get; init; } = "";
    public ComtradeInfo Info { get; init; } = null!;
    public double[] TimeMs { get; init; } = Array.Empty<double>();
    public IReadOnlyList<WaveformChannel> AnalogChannels { get; init; } = Array.Empty<WaveformChannel>();
    public IReadOnlyList<WaveformChannel> DigitalChannels { get; init; } = Array.Empty<WaveformChannel>();
    public IReadOnlyList<WaveformChannel> Channels { get; init; } = Array.Empty<WaveformChannel>();
    public int SampleCount => TimeMs.Length;
    public int AnalogCount => AnalogChannels.Count;
    public int DigitalCount => DigitalChannels.Count;
    public string DisplayName => FileName;
    public string StationName => Info?.StationName ?? "";
    public DateTime StartTime => Info != null && Info.dt0 != default ? Info.dt0 : Info?.dt1 ?? default;
    public double DurationMs => SampleCount > 1 ? Math.Max(0, TimeMs[^1] - TimeMs[0]) : 0;
    public double Frequency => Info?.Hz > 0 ? Info.Hz : 50;

    public double TimeAt(int sample) {
        if (TimeMs.Length == 0) return 0;
        int index = Math.Clamp(sample, 0, TimeMs.Length - 1);
        return TimeMs[index];
    }

    public double SampleIntervalMsAt(int sample) {
        if (TimeMs.Length < 2) return 1;
        int i = Math.Clamp(sample, 0, TimeMs.Length - 2);
        double dt = TimeMs[i + 1] - TimeMs[i];
        return dt > 0 ? dt : 1;
    }

    public int SamplesPerCycle(int sample = 0) {
        if (TimeMs.Length < 2) return 1;
        double dt = SampleIntervalMsAt(sample);
        return Math.Max(1, (int)Math.Round(1000.0 / Math.Max(1e-6, Frequency) / dt));
    }

    public DateTime AbsoluteTimeAt(int sample) {
        DateTime start = StartTime;
        return start == default ? default : start + TimeSpan.FromMilliseconds(TimeAt(sample));
    }

    public static async Task<WaveformDocument> LoadAsync(string cfgFilePath) {
        if (string.IsNullOrWhiteSpace(cfgFilePath)) throw new ArgumentException("录波配置文件路径为空。", nameof(cfgFilePath));
        string fullPath = Path.GetFullPath(cfgFilePath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("找不到录波配置文件。", fullPath);
        ComtradeInfo info = await ModerBox.Comtrade.Comtrade.ReadComtradeAsync(fullPath, loadDat: true).ConfigureAwait(false);
        return FromComtrade(info, fullPath);
    }

    public static WaveformDocument FromComtrade(ComtradeInfo info, string? filePath = null) {
        ArgumentNullException.ThrowIfNull(info);
        string path = filePath ?? info.FileName ?? "";
        int sampleCount = Math.Max(1, info.EndSamp);
        if (info.AData.Count > 0) {
            int available = info.AData.Max(a => a.Data?.Length ?? 0);
            if (available > 0) sampleCount = Math.Min(sampleCount, available);
        }
        double[] timeMs = NormalizeTimestamps(info, sampleCount);

        var analog = new List<WaveformChannel>(info.AData.Count);
        for (int i = 0; i < info.AData.Count; i++) {
            AnalogInfo a = info.AData[i];
            double[] source = a.Data ?? Array.Empty<double>();
            double[] data = new double[sampleCount];
            Array.Copy(source, data, Math.Min(source.Length, sampleCount));
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int s = 0; s < data.Length; s++) {
                double v = double.IsFinite(data[s]) ? data[s] : 0;
                data[s] = v;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            if (min == double.PositiveInfinity) { min = 0; max = 0; }
            string phase = !string.IsNullOrWhiteSpace(a.ABCN) ? a.ABCN : a.Phase ?? "";
            analog.Add(new WaveformChannel {
                DocumentName = Path.GetFileName(path),
                DocumentPath = path,
                DocumentOrder = i,
                Index = i,
                IsAnalog = true,
                OriginalName = string.IsNullOrWhiteSpace(a.Name) ? $"模拟量{i + 1}" : a.Name,
                Name = string.IsNullOrWhiteSpace(a.Name) ? $"模拟量{i + 1}" : a.Name,
                Unit = a.Unit ?? "",
                Phase = phase.Trim(),
                AnalogData = data,
                DataMin = min,
                DataMax = max,
                SampleCount = sampleCount,
                PrimaryRated = a.Primary,
                SecondaryRated = a.Secondary,
                IsSecondaryValue = a.Ps,
            });
        }

        var digital = new List<WaveformChannel>(info.DData.Count);
        for (int i = 0; i < info.DData.Count; i++) {
            DigitalInfo d = info.DData[i];
            int[] source = d.Data ?? Array.Empty<int>();
            int[] data = new int[sampleCount];
            Array.Copy(source, data, Math.Min(source.Length, sampleCount));
            string phase = !string.IsNullOrWhiteSpace(d.Phase) ? d.Phase : "";
            digital.Add(new WaveformChannel {
                DocumentName = Path.GetFileName(path),
                DocumentPath = path,
                DocumentOrder = i,
                Index = i,
                IsAnalog = false,
                OriginalName = string.IsNullOrWhiteSpace(d.Name) ? $"状态量{i + 1}" : d.Name,
                Name = string.IsNullOrWhiteSpace(d.Name) ? $"状态量{i + 1}" : d.Name,
                Unit = "",
                Phase = phase.Trim(),
                DigitalData = data,
                SampleCount = sampleCount,
            });
        }

        for (int i = 0; i < analog.Count; i++) {
            // 默认色沿用参考应用的相别配色；非 A/B/C/N 通道在添加到分组时再分配循环色。
            string p = analog[i].Phase.ToUpperInvariant();
            WaveformColor c = p switch { "A" => WaveformColor.PhaseA, "B" => WaveformColor.PhaseB, "C" => WaveformColor.PhaseC, "N" => WaveformColor.PhaseN, _ => WaveformColor.Palette[i % WaveformColor.Palette.Count] };
            analog[i] = CopyWithColor(analog[i], c);
        }
        for (int i = 0; i < digital.Count; i++) {
            digital[i] = CopyWithColor(digital[i], WaveformColor.Palette[i % WaveformColor.Palette.Count]);
        }

        return new WaveformDocument {
            FilePath = path,
            FileName = Path.GetFileName(path),
            Info = info,
            TimeMs = timeMs,
            AnalogChannels = analog,
            DigitalChannels = digital,
            Channels = analog.Concat(digital).ToArray(),
        };
    }

    private static WaveformChannel CopyWithColor(WaveformChannel source, WaveformColor color) => new() {
        DefaultColor = color,
        DocumentName = source.DocumentName,
        DocumentPath = source.DocumentPath,
        DocumentOrder = source.DocumentOrder,
        Index = source.Index,
        IsAnalog = source.IsAnalog,
        OriginalName = source.OriginalName,
        Name = source.Name,
        Unit = source.Unit,
        Phase = source.Phase,
        AnalogData = source.AnalogData,
        DigitalData = source.DigitalData,
        PrimaryRated = source.PrimaryRated,
        SecondaryRated = source.SecondaryRated,
        IsSecondaryValue = source.IsSecondaryValue,
        DataMin = source.DataMin,
        DataMax = source.DataMax,
        SampleCount = source.SampleCount,
    };

    private static double[] NormalizeTimestamps(ComtradeInfo info, int sampleCount) {
        double[] result = new double[sampleCount];
        double[]? parsed = info.TimeMs;
        bool valid = parsed != null && parsed.Length >= sampleCount && sampleCount > 0;
        if (valid && sampleCount > 1) {
            double first = parsed![0];
            double last = parsed[sampleCount - 1];
            valid = double.IsFinite(first) && double.IsFinite(last) && last > first;
        }
        if (valid) {
            Array.Copy(parsed!, result, sampleCount);
            for (int i = 1; i < result.Length; i++) {
                if (!double.IsFinite(result[i]) || result[i] < result[i - 1]) result[i] = result[i - 1];
            }
            double offset = result[0];
            for (int i = 0; i < result.Length; i++) result[i] -= offset;
            return result;
        }

        double[] rates = info.Samps ?? Array.Empty<double>();
        int[] ends = info.EndSamps ?? Array.Empty<int>();
        double t = 0;
        int segment = 0;
        for (int i = 0; i < sampleCount; i++) {
            while (segment < rates.Length - 1 && segment < ends.Length && i >= Math.Max(1, ends[segment])) segment++;
            double rate = segment < rates.Length && rates[segment] > 0 ? rates[segment] : (info.Samp > 0 ? info.Samp : Math.Max(1, info.Hz * 80));
            result[i] = t;
            t += 1000.0 / rate;
        }
        return result;
    }
}
