using System.Globalization;
using ModerBox.Comtrade;
using ModerBox.Comtrade.WaveformViewer;

namespace ModerBox.Comtrade.WaveformViewer.Test;

[TestClass]
public sealed class WaveformWorkspaceTests {
    private static WaveformDocument MakeDocument(string name = "sample", int analogCount = 2, int digitalCount = 2, int sampleCount = 1000, double hz = 50) {
        var info = new ComtradeInfo("/virtual/" + name + ".cfg") {
            EndSamp = sampleCount, Hz = (int)Math.Round(hz), dt0 = new DateTime(2024, 1, 2, 3, 4, 5), dt1 = new DateTime(2024, 1, 2, 3, 4, 6),
            Samps = new[] { 10000.0, 0.0 }, EndSamps = new[] { sampleCount, sampleCount },
        };
        for (int a = 0; a < analogCount; a++) {
            double[] data = new double[sampleCount];
            double amplitude = 12.3 * (a + 1);
            for (int s = 0; s < sampleCount; s++) data[s] = amplitude * Math.Sin(2 * Math.PI * hz * s / 10000.0 + a);
            info.AData.Add(new AnalogInfo { Name = "CH" + (a + 1), Unit = a == 0 ? "V" : "A", ABCN = a == 0 ? "A" : "B", Data = data });
        }
        for (int d = 0; d < digitalCount; d++) {
            int[] data = new int[sampleCount];
            for (int s = 0; s < sampleCount; s++) data[s] = ((s / (100 + d * 30)) % 2 == 0) ? 1 : 0;
            info.DData.Add(new DigitalInfo { Name = "DI" + (d + 1), Data = data });
        }
        return WaveformDocument.FromComtrade(info, Path.Combine(Path.GetTempPath(), name + ".cfg"));
    }

    [TestMethod]
    public void DefaultPages_MatchReferenceLayout() {
        var ws = new WaveformWorkspace();
        CollectionAssert.AreEqual(new[] { "基础页面", "页面1", "页面2", "页面3", "页面4", "页面5", "页面6", "页面7", "页面8", "页面9", "临时页面" }, ws.Pages.Select(p => p.Name).ToArray());
        Assert.AreEqual(0, ws.ActivePageIndex);
        Assert.IsFalse(ws.HasData);
    }

    [TestMethod]
    public void AddDocument_AutoPopulatesBasePageInAnalogThenDigitalGroups() {
        var ws = new WaveformWorkspace();
        Assert.IsTrue(ws.AddDocument(MakeDocument(analogCount: 2, digitalCount: 2)));
        Assert.AreEqual(1, ws.Documents.Count);
        var groups = ws.Pages[0].Groups;
        Assert.AreEqual(3, groups.Count);
        Assert.IsTrue(groups[0].IsAnalog && groups[0].Traces.Count == 1);
        Assert.IsTrue(groups[1].IsAnalog && groups[1].Traces.Count == 1);
        Assert.IsFalse(groups[2].IsAnalog);
        Assert.AreEqual(2, groups[2].Traces.Count);
        Assert.AreEqual(WaveformColor.PhaseA, groups[0].Traces[0].Color);
        Assert.AreEqual(WaveformColor.PhaseB, groups[1].Traces[0].Color);
        Assert.AreEqual(0, ws.ViewStart);
        Assert.AreEqual(999, ws.ViewEnd);
        Assert.AreEqual(200, ws.Cursor1); // 50 Hz, 10 kHz => 200 点/周波
    }

    [TestMethod]
    public void AddChannel_GroupsAndRejectsDuplicates() {
        var ws = new WaveformWorkspace();
        var doc = MakeDocument(analogCount: 3, digitalCount: 3);
        ws.AddDocument(doc, populateBasePage: false);
        ws.SelectPage(1);
        Assert.AreEqual(AddChannelResult.Added, ws.AddChannelToActivePage(doc.AnalogChannels[0]));
        Assert.AreEqual(AddChannelResult.Added, ws.AddChannelToActivePage(doc.AnalogChannels[1]));
        Assert.AreEqual(2, ws.Pages[1].Groups.Count);
        Assert.AreEqual(AddChannelResult.Duplicate, ws.AddChannelToActivePage(doc.AnalogChannels[1]));
        Assert.AreEqual(AddChannelResult.Added, ws.AddChannelToActivePage(doc.DigitalChannels[0]));
        Assert.AreEqual(3, ws.Pages[1].Groups.Count);
        Assert.IsFalse(ws.Pages[1].Groups[2].IsAnalog);
        Assert.AreEqual(AddChannelResult.Added, ws.AddChannelToActivePage(doc.DigitalChannels[1]));
        Assert.AreEqual(3, ws.Pages[1].Groups.Count);
        Assert.AreEqual(2, ws.Pages[1].Groups[2].Traces.Count);
        Assert.AreEqual(ws.Pages[1].Groups[2].Traces.Count - 1, ws.SelectedTraceIndex);
    }

    [TestMethod]
    public void AutoScale_ComputesCeilingPerNonEmptyUnit() {
        var ws = new WaveformWorkspace();
        ws.AddDocument(MakeDocument(analogCount: 2, digitalCount: 0));
        ws.AutoScaleAll();
        var analog = ws.Pages[0].Groups.Where(g => g.IsAnalog).Select(g => g.Traces[0]).ToList();
        Assert.AreEqual(20.0, analog[0].Scale, 1e-9);
        Assert.AreEqual(30.0, analog[1].Scale, 1e-9);
        Assert.AreEqual(1.0, analog[0].Zoom, 1e-9);
        Assert.AreEqual(20.0, WaveformWorkspace.SmartScale(12.3), 1e-9);
        Assert.AreEqual(0.6, WaveformWorkspace.SmartScale(0.55), 1e-9);
        Assert.AreEqual(0.01, WaveformWorkspace.SmartScale(0), 1e-9);
    }

    [TestMethod]
    public void AmplitudeAdjustments_ResetAndZoomPerUnitAndSelected() {
        var ws = new WaveformWorkspace();
        ws.AddDocument(MakeDocument(analogCount: 2, digitalCount: 0));
        ws.AdjustAnalogScales(t => t.Channel.IsAnalog && t.Channel.Unit.Contains("V"), 1.25);
        Assert.AreEqual(1.25, ws.Pages[0].Groups[0].Traces[0].Zoom, 1e-9);
        Assert.AreEqual(1.0, ws.Pages[0].Groups[1].Traces[0].Zoom, 1e-9);
        ws.SelectTrace(1, 0);
        ws.AdjustSelectedAmplitude(2.0);
        Assert.AreEqual(2.0, ws.Pages[0].Groups[1].Traces[0].Zoom, 1e-9);
        ws.AutoScaleSelected();
        Assert.AreEqual(30.0, ws.Pages[0].Groups[1].Traces[0].Scale, 1e-9);
        Assert.AreEqual(1.0, ws.Pages[0].Groups[1].Traces[0].Zoom, 1e-9);
    }

    [TestMethod]
    public void Layout_MatchesReferenceStretchAndScrollRules() {
        var page = new WaveformPage { Name = "p", YZoom = 1 };
        page.Groups.Add(new WaveformGroup { IsAnalog = true }); page.Groups[0].Traces.Add(new WaveformTrace { Channel = MakeDocument(analogCount: 1, digitalCount: 0).AnalogChannels[0] });
        page.Groups.Add(new WaveformGroup { IsAnalog = true }); page.Groups[1].Traces.Add(new WaveformTrace { Channel = MakeDocument(analogCount: 1, digitalCount: 0).AnalogChannels[0] });
        var digital = new WaveformGroup { IsAnalog = false };
        var doc = MakeDocument(analogCount: 0, digitalCount: 2); digital.Traces.Add(new WaveformTrace { Channel = doc.DigitalChannels[0] }); digital.Traces.Add(new WaveformTrace { Channel = doc.DigitalChannels[1] });
        page.Groups.Add(digital);

        var layout = WaveformLayout.Calculate(page, 900, 500, 120);
        Assert.AreEqual(210.0, layout.Height, 1e-9);
        Assert.AreEqual(10.0, layout.Groups[0].Rect.Y, 1e-9);
        Assert.AreEqual(220.0, layout.Groups[1].Rect.Y, 1e-9);
        Assert.AreEqual(430.0, layout.Groups[2].Rect.Y, 1e-9);
        Assert.AreEqual(45.0, layout.Groups[2].Rect.Height, 1e-9);
        Assert.AreEqual(500.0, layout.ContentHeight, 1e-9);
        Assert.AreEqual(700.0, layout.Width, 1e-9);
        Assert.AreEqual(70.0, layout.GridWidth, 1e-9);

        page.YZoom = 10;
        var scrolled = WaveformLayout.Calculate(page, 900, 500, 120);
        Assert.AreEqual(300.0, scrolled.Groups[0].Rect.Height, 1e-9);
        Assert.AreEqual(680.0, scrolled.ContentHeight, 1e-9);
        var clamped = WaveformLayout.Calculate(page, 500, 500, 350);
        Assert.AreEqual(225.0, clamped.Left, 1e-9); // 左标签宽度限制为页面的 45%
    }

    [TestMethod]
    public void Decimator_PreservesExtremaAndAllPointsWhenZoomedIn() {
        double[] data = new double[10000];
        data[5000] = -77;
        data[7000] = 99;
        for (int i = 0; i < data.Length; i++) if (data[i] == 0) data[i] = 0.01 * (i % 7);
        var compressed = WaveformDecimator.Build(data, 0, 9999, 100);
        Assert.AreEqual(100, compressed.Count);
        Assert.AreEqual(-77, compressed.Min(b => b.Min), 1e-12);
        Assert.AreEqual(99, compressed.Max(b => b.Max), 1e-12);
        Assert.AreEqual(0, compressed[0].SampleIndex);

        var detail = WaveformDecimator.Build(data, 4998, 5002, 1000);
        Assert.AreEqual(5, detail.Count);
        Assert.AreEqual(4998, detail[0].SampleIndex);
        Assert.AreEqual(-77, detail[2].Max, 1e-12);
        Assert.AreEqual(1.0, detail[^1].XFraction, 1e-12);
    }

    [TestMethod]
    public void Viewport_ZoomPanAndPixelMapping_StayClamped() {
        var ws = new WaveformWorkspace();
        ws.AddDocument(MakeDocument(analogCount: 1, digitalCount: 0));
        ws.SetViewport(200, 400);
        ws.SetCursor1(300);
        Assert.AreEqual(300, ws.SampleAtPixel(100 + (300.0 - 200.0) / 200.0 * 500, 100, 500), 1);
        Assert.AreEqual(350.0, ws.PixelAtSample(300, 100, 500), 1e-9);
        ws.ZoomX(2.0, 300);
        Assert.AreEqual(250, ws.ViewStart);
        Assert.AreEqual(350, ws.ViewEnd);
        ws.PanXBySamples(25);
        Assert.AreEqual(275, ws.ViewStart);
        Assert.AreEqual(375, ws.ViewEnd);
        ws.PanXByPixels(-50, 500); // 左拖 50px = 向右移动约 10 点
        Assert.AreEqual(285, ws.ViewStart);
        Assert.AreEqual(385, ws.ViewEnd);
        ws.FitAll();
        Assert.AreEqual(0, ws.ViewStart); Assert.AreEqual(999, ws.ViewEnd);
        ws.ZoomToRange(120, 80);
        Assert.AreEqual(80, ws.ViewStart); Assert.AreEqual(120, ws.ViewEnd);
    }

    [TestMethod]
    public void CursorKeyboardMove_DragAndExpandCycle_Work() {
        var ws = new WaveformWorkspace();
        ws.AddDocument(MakeDocument(analogCount: 1, digitalCount: 0, sampleCount: 5000));
        ws.SetViewport(1000, 2000);
        ws.SetCursor0(1200);
        ws.SetCursor1(1500);
        ws.BeginCursorDrag();
        Assert.IsTrue(ws.IsCursorDragging);
        ws.DragCursor1(1600);
        Assert.AreEqual(1600, ws.Cursor1);
        Assert.IsTrue(ws.BuildMovingDeltaText().Contains("Δt"));
        ws.EndCursorDrag();
        Assert.IsFalse(ws.IsCursorDragging);
        Assert.AreEqual(ws.Cursor1, ws.LastMovedCursorSample);
        ws.MoveCursor1By(1_000_000);
        Assert.AreEqual(ws.ViewEnd, ws.Cursor1);
        ws.EndCursorDrag();
        ws.SetCursor1(1500);
        ws.ZoomToExpandedCycle();
        Assert.AreEqual(201, ws.ViewEnd - ws.ViewStart + 1);
        Assert.IsTrue(ws.Cursor1 >= ws.ViewStart && ws.Cursor1 <= ws.ViewEnd);
        Assert.IsTrue(ws.TimeDifferenceText().StartsWith("Δt:"));
        Assert.IsTrue(ws.BuildSampleText().StartsWith("采样点:"));
    }

    [TestMethod]
    public void RemoveMoveClear_UpdateSelectionAndGroups() {
        var ws = new WaveformWorkspace();
        var doc = MakeDocument(analogCount: 1, digitalCount: 3);
        ws.AddDocument(doc);
        var digitalGroup = ws.Pages[0].Groups[1];
        ws.SelectTrace(1, 0);
        Assert.IsTrue(ws.MoveTraceWithinGroup(0, 1, 0, 1));
        Assert.AreEqual(1, ws.SelectedTraceIndex);
        Assert.AreEqual(doc.DigitalChannels[0], digitalGroup.Traces[1].Channel);
        Assert.IsFalse(ws.MoveTraceWithinGroup(0, 1, 2, 1));
        Assert.IsTrue(ws.RemoveSelectedTrace());
        Assert.AreEqual(2, ws.Pages[0].Groups[1].Traces.Count);
        ws.RemoveTrace(0, 1, 1); ws.RemoveTrace(0, 1, 0);
        Assert.AreEqual(1, ws.Pages[0].Groups.Count);
        ws.ClearActivePage();
        Assert.IsTrue(ws.ActivePage!.IsEmpty);
        Assert.AreEqual(-1, ws.SelectedGroupIndex);
    }

    [TestMethod]
    public void MoveGroup_ReordersAnalogStripsAndUpdatesSelection() {
        var ws = new WaveformWorkspace();
        ws.AddDocument(MakeDocument(analogCount: 2, digitalCount: 1));
        var originalA = ws.Pages[0].Groups[0];
        var originalB = ws.Pages[0].Groups[1];
        ws.SelectTrace(0, 0);
        Assert.IsTrue(ws.MoveGroup(0, 0, 1));
        Assert.AreSame(originalB, ws.Pages[0].Groups[0]);
        Assert.AreSame(originalA, ws.Pages[0].Groups[1]);
        Assert.AreEqual(1, ws.SelectedGroupIndex);
        Assert.IsFalse(ws.MoveGroup(0, 1, 2));
        Assert.IsTrue(ws.MoveGroup(0, 2, -1)); // 数字量组可以移到模拟量组之前
        Assert.AreEqual(2, ws.Pages[0].Groups[1].Traces.Count > 0 ? ws.Pages[0].Groups.IndexOf(ws.SelectedGroup!) : -1);
    }

    [TestMethod]
    public void RmsMeasurement_UsesOneCycleAroundCursor() {
        var info = new ComtradeInfo("/virtual/const.cfg") { EndSamp = 400, Hz = 50, Samps = new[] { 10000.0, 0.0 }, EndSamps = new[] { 400, 400 } };
        info.AData.Add(new AnalogInfo { Name = "DC", Unit = "V", Data = Enumerable.Repeat(2.0, 400).ToArray() });
        var doc = WaveformDocument.FromComtrade(info, "/virtual/const.cfg");
        var ws = new WaveformWorkspace(); ws.AddDocument(doc);
        Assert.AreEqual(2.0, ws.CalculateRms(ws.Pages[0].Groups[0].Traces[0], 200), 1e-9);
        Assert.AreEqual(20.0, ws.TimeAt(200), 1e-9);
    }

    [DataTestMethod]
    [DataRow(0.0, "0 ms")]
    [DataRow(0.5, "500 µs")]
    [DataRow(12.5, "12.5 ms")]
    [DataRow(1500.0, "1.5 s")]
    public void FormatTimeDelta_UsesReferenceFriendlyUnits(double ms, string expected) {
        Assert.AreEqual(expected, WaveformWorkspace.FormatTimeDelta(ms));
    }

    [TestMethod]
    public void FindDocumentPath_RealFixtureInfoFallback_IsValid() {
        // 文档时间标准化：解析出的时间戳不递增或长度不符时按采样率生成。
        var info = new ComtradeInfo("x.cfg") { EndSamp = 5, Hz = 50, Samps = new[] { 1000.0, 0.0 }, EndSamps = new[] { 5, 5 } };
        info.AData.Add(new AnalogInfo { Name = "a", Data = new double[5] });
        info.TimeMs = new double[] { 100, 102, 102, 90, 110 };
        var doc = WaveformDocument.FromComtrade(info, "x.cfg");
        CollectionAssert.AreEqual(new double[] { 0, 2, 2, 2, 10 }, doc.TimeMs);
        Assert.IsTrue(doc.StartTime == default || doc.StartTime.Year > 1);
    }
}