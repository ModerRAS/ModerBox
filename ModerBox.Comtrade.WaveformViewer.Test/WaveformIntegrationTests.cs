using System.Text.Json;
using ModerBox.Comtrade.WaveformViewer;

namespace ModerBox.Comtrade.WaveformViewer.Test;

[TestClass]
public sealed class WaveformIntegrationTests {
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "TestData", "ArcReignition_Early_A.cfg");

    [TestMethod]
    public async Task LoadAsync_RealComtradeFixture_LoadsChannelsColorsAndTimestamps() {
        Assert.IsTrue(File.Exists(FixturePath), "测试录波文件未复制到输出目录：" + FixturePath);
        WaveformDocument doc = await WaveformDocument.LoadAsync(FixturePath);
        Assert.AreEqual(6, doc.AnalogCount);
        Assert.AreEqual(6, doc.DigitalCount);
        Assert.AreEqual(12, doc.Channels.Count);
        Assert.IsTrue(doc.SampleCount > 1000);
        Assert.AreEqual(3, doc.AnalogChannels.Count(c => c.Unit == "V"));
        Assert.AreEqual(3, doc.AnalogChannels.Count(c => c.Unit == "A"));
        Assert.AreEqual(WaveformColor.PhaseA, doc.AnalogChannels[0].DefaultColor);
        Assert.AreEqual(WaveformColor.PhaseB, doc.AnalogChannels[1].DefaultColor);
        Assert.AreEqual(WaveformColor.PhaseC, doc.AnalogChannels[2].DefaultColor);
        Assert.AreEqual(0, doc.TimeMs[0], 1e-9);
        Assert.IsTrue(doc.TimeMs[^1] > 0, "解析器应读取样本时间戳");
        for (int i = 1; i < doc.TimeMs.Length; i++) Assert.IsTrue(doc.TimeMs[i] >= doc.TimeMs[i - 1]);
        Assert.IsTrue(doc.AnalogChannels[0].AnalogData.Any(v => Math.Abs(v) > 1e-9));
        Assert.IsTrue(doc.DigitalChannels[0].DigitalData.Any(v => v == 1));
        Assert.AreNotEqual(default, doc.StartTime);
    }

    [TestMethod]
    public async Task ConfigRoundTrip_RestoresPagesStylesViewportAndCursors() {
        string tempDir = Path.Combine(Path.GetTempPath(), "moderbox-waveview-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string configPath = Path.Combine(tempDir, "viewer.waveview.json");
        try {
            WaveformDocument doc = await WaveformDocument.LoadAsync(FixturePath);
            var ws = new WaveformWorkspace();
            ws.AddDocument(doc);
            ws.SetPageYZoom(3);
            ws.SelectPage(2);
            Assert.AreEqual(AddChannelResult.Added, ws.AddChannelToActivePage(doc.AnalogChannels[3]));
            Assert.AreEqual(AddChannelResult.Added, ws.AddChannelToActivePage(doc.DigitalChannels[2]));
            ws.SelectedTrace!.Color = WaveformColor.PhaseC;
            ws.SelectedTrace.Scale = 42.5;
            ws.SelectedTrace.Zoom = 1.5;
            ws.Pages[2].Groups[0].Traces[0].Visible = false;
            ws.SetBackground(12, 34, 56);
            ws.SetColorMode(false);
            ws.SetValueDisplay(WaveformValueDisplay.EffectiveValue);
            ws.SetTimeUnit("s");
            ws.SetValueDecimals(3);
            ws.SetTimeRelativeToCursor0(true);
            ws.SetViewport(100, 500);
            ws.SetCursor0(180);
            ws.SetCursor1(360);
            await WaveformConfigStore.SaveAsync(ws, configPath);

            string json = await File.ReadAllTextAsync(configPath);
            using (JsonDocument parsed = JsonDocument.Parse(json)) {
                Assert.AreEqual(1, parsed.RootElement.GetProperty("Version").GetInt32());
                Assert.IsTrue(parsed.RootElement.TryGetProperty("Pages", out _));
                Assert.IsFalse(json.Contains("\"AnalogData\"", StringComparison.Ordinal));
            }

            var restored = new WaveformWorkspace();
            WaveformConfigLoadResult result = await WaveformConfigStore.LoadIntoAsync(restored, configPath);
            Assert.AreEqual(1, result.LoadedDocuments);
            Assert.AreEqual(0, result.Warnings.Count);
            Assert.AreEqual(1, restored.Documents.Count);
            Assert.AreEqual(2, restored.ActivePageIndex);
            Assert.AreEqual(3, restored.Pages[0].YZoom);
            Assert.AreEqual("页面2", restored.Pages[2].Name);
            Assert.AreEqual(2, restored.Pages[2].Groups.Count);
            var a = restored.Pages[2].Groups[0].Traces[0];
            Assert.AreEqual(doc.AnalogChannels[3].Name, a.Channel.Name);
            Assert.IsFalse(a.Visible);
            var d = restored.Pages[2].Groups[1].Traces[0];
            Assert.AreEqual(doc.DigitalChannels[2].Index, d.Channel.Index);
            Assert.AreEqual(WaveformColor.PhaseC, d.Color);
            Assert.AreEqual(42.5, d.Scale, 1e-9);
            Assert.AreEqual(1.5, d.Zoom, 1e-9);
            Assert.AreEqual(12, (int)Math.Round(restored.BackgroundR));
            Assert.AreEqual(34, (int)Math.Round(restored.BackgroundG));
            Assert.AreEqual(56, (int)Math.Round(restored.BackgroundB));
            Assert.IsFalse(restored.ColorMode);
            Assert.AreEqual(WaveformValueDisplay.EffectiveValue, restored.ValueDisplay);
            Assert.AreEqual("s", restored.TimeUnit);
            Assert.AreEqual(3, (int)Math.Round(restored.ValueDecimals));
            Assert.IsTrue(restored.TimeRelativeToCursor0);
            Assert.AreEqual(100, restored.ViewStart);
            Assert.AreEqual(500, restored.ViewEnd);
            Assert.AreEqual(180, restored.Cursor0);
            Assert.AreEqual(360, restored.Cursor1);
        } finally {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadInto_MissingDocument_AddsWarningAndKeepsEmptyPages() {
        string tempDir = Path.Combine(Path.GetTempPath(), "moderbox-waveview-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string configPath = Path.Combine(tempDir, "missing.json");
        try {
            var ws = new WaveformWorkspace();
            await WaveformConfigStore.SaveAsync(ws, configPath);
            string json = await File.ReadAllTextAsync(configPath);
            json = json.Replace("\"Documents\": []", "\"Documents\": [\"Z:/does-not-exist/gone.cfg\"]");
            await File.WriteAllTextAsync(configPath, json);
            WaveformConfigLoadResult result = await WaveformConfigStore.LoadIntoAsync(new WaveformWorkspace(), configPath);
            Assert.AreEqual(0, result.LoadedDocuments);
            Assert.AreEqual(1, result.Warnings.Count);
            Assert.IsTrue(result.Warnings[0].Contains("gone.cfg"));
        } finally {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}