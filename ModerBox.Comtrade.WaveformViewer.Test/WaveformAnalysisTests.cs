using ModerBox.Comtrade;
using ModerBox.Comtrade.FilterWaveform;
using ModerBox.Comtrade.WaveformViewer;

namespace ModerBox.Comtrade.WaveformViewer.Test;

[TestClass]
public sealed class WaveformAnalysisTests {
    static WaveformAnalysisTests() {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    private static WaveformDocument MakeScaledDocument(bool secondaryStored = true, double primary = 100, double secondary = 5) {
        const int sampleCount = 2000;
        var info = new ComtradeInfo("/virtual/scaled.cfg") {
            EndSamp = sampleCount,
            Hz = 50,
            Samp = 10000,
            Samps = new[] { 10000.0 },
            EndSamps = new[] { sampleCount },
            dt0 = new DateTime(2025, 1, 2, 3, 4, 5),
            dt1 = new DateTime(2025, 1, 2, 3, 4, 6),
        };
        double[] samples = new double[sampleCount];
        for (int i = 0; i < samples.Length; i++) samples[i] = 10.0 * Math.Sin(2 * Math.PI * 50 * i / 10000.0);
        info.AData.Add(new AnalogInfo {
            Name = "2TV-A",
            ABCN = "A",
            Unit = "V",
            Primary = primary,
            Secondary = secondary,
            Ps = secondaryStored,
            Data = samples,
        });
        return WaveformDocument.FromComtrade(info, info.FileName);
    }

    [TestMethod]
    public void PrimaryDisplay_UsesComtradePrimarySecondaryRatioOnlyForSecondaryData() {
        var secondary = MakeScaledDocument(secondaryStored: true, primary: 100, secondary: 5);
        var channel = secondary.AnalogChannels[0];
        Assert.IsTrue(channel.IsSecondaryValue);
        Assert.AreEqual(20.0, channel.PrimaryDisplayFactor, 1e-12);
        Assert.IsTrue(channel.HasPrimaryDisplayConversion);

        var ws = new WaveformWorkspace();
        ws.AddDocument(secondary);
        int changes = 0;
        ws.Changed += (_, _) => changes++;
        Assert.AreEqual(10.0 * Math.Sin(2 * Math.PI * 50 * 25 / 10000.0), ws.GetAnalogDisplayValue(channel, 25), 1e-12);
        ws.SetShowPrimaryValues(true);
        Assert.IsTrue(ws.ShowPrimaryValues);
        Assert.AreEqual(20.0, ws.GetAnalogDisplayFactor(channel), 1e-12);
        Assert.AreEqual(20 * channel.GetAnalogValue(25), ws.GetAnalogDisplayValue(channel, 25), 1e-12);
        Assert.AreEqual(1, changes);
        ws.SetShowPrimaryValues(true);
        Assert.AreEqual(1, changes);
        ws.SetShowPrimaryValues(false);
        Assert.AreEqual(1.0, ws.GetAnalogDisplayFactor(channel), 1e-12);
        Assert.AreEqual(2, changes);

        var alreadyPrimary = MakeScaledDocument(secondaryStored: false, primary: 100, secondary: 5);
        Assert.AreEqual(1.0, alreadyPrimary.AnalogChannels[0].PrimaryDisplayFactor, 1e-12);
        Assert.IsFalse(alreadyPrimary.AnalogChannels[0].HasPrimaryDisplayConversion);
        var invalidRatio = MakeScaledDocument(secondaryStored: true, primary: 100, secondary: 0);
        Assert.AreEqual(1.0, invalidRatio.AnalogChannels[0].PrimaryDisplayFactor, 1e-12);
    }

    [TestMethod]
    public void AlignCursorsToEvent_RaisesOnceAndRevealsBothMarkers() {
        var doc = MakeScaledDocument();
        var ws = new WaveformWorkspace();
        ws.AddDocument(doc);
        int changes = 0;
        ws.Changed += (_, _) => changes++;
        ws.AlignCursorsToEvent(620, 380);
        Assert.AreEqual(380, ws.Cursor0);
        Assert.AreEqual(620, ws.Cursor1);
        Assert.IsTrue(ws.ViewStart <= ws.Cursor0 && ws.ViewEnd >= ws.Cursor1);
        Assert.IsTrue(ws.ViewEnd - ws.ViewStart >= 240);
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public void AnalyzeHarmonics_ReusesWholeRecordMaxRmsAndAppliesDisplayScale() {
        var doc = MakeScaledDocument();
        var raw = WaveformAnalysisService.AnalyzeHarmonics(doc, usePrimaryValues: false);
        var scaled = WaveformAnalysisService.AnalyzeHarmonics(doc, usePrimaryValues: true);
        Assert.AreEqual(1, raw.Channels.Count);
        Assert.AreEqual(11, raw.Channels[0].Orders.Count);
        Assert.AreEqual(11, scaled.Channels[0].Orders.Count);
        double fundamental = raw.Channels[0].Orders.Single(o => o.Order == 1).Rms;
        Assert.AreEqual(10 / Math.Sqrt(2), fundamental, 0.08);
        Assert.AreEqual(fundamental * 20, scaled.Channels[0].Orders.Single(o => o.Order == 1).Rms, 0.08 * 20);
        Assert.AreEqual(raw.Channels[0].Orders[1].RawRms, scaled.Channels[0].Orders[1].RawRms, 1e-12);
        // 回归原有 Parallel.ForEach/Add 的线程安全问题：每次必须完整返回 通道数 × 11。
        for (int run = 0; run < 8; run++) {
            var repeat = WaveformAnalysisService.AnalyzeHarmonics(doc);
            Assert.AreEqual(11, repeat.Channels[0].Orders.Count);
            Assert.AreEqual(fundamental, repeat.Channels[0].Orders[1].Rms, 0.08);
        }
    }

    [TestMethod]
    public async Task ClosingResistorDetection_AutomaticallyMatchesPhasesAndIndicesAreAlignable() {
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TestData", "滤波器合闸波形.cfg");
        var doc = await WaveformDocument.LoadAsync(path);
        var report = WaveformAnalysisService.AnalyzeSwitchEvents(doc, WaveformEventKind.ClosingResistor);
        Assert.AreEqual("合闸电阻自动检测", report.Title);
        Assert.IsTrue(report.HasDetection, report.Summary);
        Assert.AreEqual(3, report.Phases.Count);
        Assert.IsTrue(report.Phases.All(p => p.Detected), string.Join("；", report.Phases.Select(p => p.Reason)));
        var a = report.Phases.Single(p => p.Phase == "A");
        var b = report.Phases.Single(p => p.Phase == "B");
        var c = report.Phases.Single(p => p.Phase == "C");
        Assert.IsTrue(a.IntervalMs is >= 14.5 and <= 16.5, $"A={a.IntervalMs}");
        Assert.IsTrue(b.IntervalMs is >= 9.5 and <= 11.5, $"B={b.IntervalMs}");
        Assert.IsTrue(c.IntervalMs is >= 13 and <= 15, $"C={c.IntervalMs}");
        foreach (var p in report.Phases) {
            Assert.IsTrue(p.FirstSample < p.SecondSample);
            Assert.IsTrue(p.CurrentChannelName.Contains($"{p.Phase}相电流", StringComparison.Ordinal));
            Assert.AreEqual(doc.TimeAt(p.SecondSample) - doc.TimeAt(p.FirstSample), p.IntervalMs, 1e-6);
        }
        Assert.AreEqual(a.Phase, report.Best!.Phase);
        var ws = new WaveformWorkspace();
        ws.AddDocument(doc);
        ws.AlignCursorsToEvent(a.FirstSample, a.SecondSample);
        Assert.AreEqual(a.FirstSample, ws.Cursor0);
        Assert.AreEqual(a.SecondSample, ws.Cursor1);
        Assert.IsTrue(ws.ViewStart <= ws.Cursor0 && ws.ViewEnd >= ws.Cursor1);
        Assert.IsTrue(ws.TimeDifferenceText().Contains($"{a.IntervalMs:0.###}", StringComparison.Ordinal) || ws.TimeDifferenceText().Contains((a.IntervalMs / 2).ToString("0.###"), StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SelectedPhaseClosingDetection_ReusesVoltageZeroToCurrentStartBounds() {
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TestData", "滤波器合闸波形-选相合闸测试1.cfg");
        var doc = await WaveformDocument.LoadAsync(path);
        var report = WaveformAnalysisService.AnalyzeSwitchEvents(doc, WaveformEventKind.SelectedPhaseClosing);
        Assert.AreEqual("选相合闸自动检测", report.Title);
        Assert.IsTrue(report.HasDetection, report.Summary);
        Assert.AreEqual(3, report.Phases.Count);
        int[] expected = { 28, 38, 18 };
        for (int i = 0; i < report.Phases.Count; i++) {
            var p = report.Phases[i];
            Assert.IsTrue(p.Detected, p.Reason);
            int actual = p.SecondSample - p.FirstSample;
            Assert.IsTrue(Math.Abs(actual - expected[i]) <= 3, $"{p.Phase} 相差值 {actual}，期望接近 {expected[i]}");
            Assert.AreEqual(doc.Info.VoltageZeroCrossToCurrentStartInterval(p.ReferenceChannelName, p.CurrentChannelName), actual);
            Assert.IsTrue(p.CurrentChannelName.Contains("电流", StringComparison.Ordinal));
            Assert.IsTrue(p.ReferenceChannelName.Contains("电压", StringComparison.Ordinal));
            Assert.AreEqual(doc.TimeAt(p.SecondSample) - doc.TimeAt(p.FirstSample), p.IntervalMs, 1e-6);
        }
        var best = report.Best!;
        Assert.AreEqual("A", best.Phase);
        var ws = new WaveformWorkspace();
        ws.AddDocument(doc);
        ws.AlignCursorsToEvent(best.FirstSample, best.SecondSample);
        Assert.AreEqual(best.FirstSample, ws.Cursor0);
        Assert.AreEqual(best.SecondSample, ws.Cursor1);
        Assert.IsTrue(ws.ViewStart <= ws.Cursor0 && ws.ViewEnd >= ws.Cursor1);
    }

    [TestMethod]
    public void Detection_WithoutMatchingChannels_ReportsReasonAndDoesNotPretendToAlign() {
        var info = new ComtradeInfo("/virtual/empty.cfg") { EndSamp = 10, Samps = new[] { 1000.0 }, EndSamps = new[] { 10 } };
        var doc = WaveformDocument.FromComtrade(info, info.FileName);
        foreach (var kind in new[] { WaveformEventKind.ClosingResistor, WaveformEventKind.SelectedPhaseClosing }) {
            var report = WaveformAnalysisService.AnalyzeSwitchEvents(doc, kind);
            Assert.IsFalse(report.HasDetection);
            Assert.IsNull(report.Best);
            Assert.AreEqual(3, report.Phases.Count);
            Assert.IsTrue(report.Phases.All(p => !p.Detected && !string.IsNullOrWhiteSpace(p.Reason)));
            StringAssert.Contains(report.Summary, "未检出");
        }
    }
}
