using System.Globalization;

namespace ModerBox.Comtrade.WaveformViewer;

public enum AddChannelResult { Added, Duplicate, NoDocument }

/// <summary>波形查看工作区。包含加载的文档、页面组态、游标、视口和缩放状态，不依赖 Avalonia。</summary>
public sealed class WaveformWorkspace {
    public static readonly IReadOnlyList<string> DefaultPageNames = new[] { "基础页面", "页面1", "页面2", "页面3", "页面4", "页面5", "页面6", "页面7", "页面8", "页面9", "临时页面" };

    private readonly List<WaveformDocument> _documents = new();
    private readonly List<WaveformPage> _pages = new();

    public WaveformWorkspace(bool createDefaultPages = true) {
        if (createDefaultPages) {
            foreach (string name in DefaultPageNames) _pages.Add(new WaveformPage { Name = name });
        }
    }

    public event EventHandler? Changed;
    public IReadOnlyList<WaveformDocument> Documents => _documents;
    public IReadOnlyList<WaveformPage> Pages => _pages;
    public WaveformPage? ActivePage => ActivePageIndex >= 0 && ActivePageIndex < _pages.Count ? _pages[ActivePageIndex] : null;
    public int ActivePageIndex { get; private set; }
    public int SelectedGroupIndex { get; private set; } = -1;
    public int SelectedTraceIndex { get; private set; } = -1;
    public WaveformGroup? SelectedGroup => ActivePage is { } p && SelectedGroupIndex >= 0 && SelectedGroupIndex < p.Groups.Count ? p.Groups[SelectedGroupIndex] : null;
    public WaveformTrace? SelectedTrace => SelectedGroup is { } g && SelectedTraceIndex >= 0 && SelectedTraceIndex < g.Traces.Count ? g.Traces[SelectedTraceIndex] : null;
    public WaveformTrace? SelectedAnalogTrace => SelectedTrace is { Channel.IsAnalog: true } t ? t : null;

    public int SampleCount => _documents.Count == 0 ? 0 : _documents.Max(d => d.SampleCount);
    public int LastSampleIndex => Math.Max(0, SampleCount - 1);
    public bool HasData => _documents.Count > 0 && SampleCount > 0;
    public WaveformDocument? PrimaryDocument => _documents.Count > 0 ? _documents[0] : null;

    public int ViewStart { get; private set; }
    public int ViewEnd { get; private set; }
    public int Cursor0 { get; private set; }
    public int Cursor1 { get; private set; }
    public int LastMovedCursorSample { get; private set; }
    public double GroupTop { get; private set; }
    public bool RangeSelectMode { get; set; }
    public bool IsCursorDragging { get; private set; }
    public bool ColorMode { get; private set; } = true;
    public WaveformValueDisplay ValueDisplay { get; private set; } = WaveformValueDisplay.RangePerDivision;
    /// <summary>是否按一次值显示模拟量。只影响读数和量程标签，不改变原始采样数组、页面或导出配置。</summary>
    public bool ShowPrimaryValues { get; private set; }
    public double BackgroundR { get; private set; }
    public double BackgroundG { get; private set; }
    public double BackgroundB { get; private set; }
    public string TimeUnit { get; private set; } = "ms";
    public bool TimeRelativeToCursor0 { get; private set; }
    public double TimeZoom { get; private set; } = 1;
    public double ValueDecimals { get; private set; } = 2;

    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public void SetShowPrimaryValues(bool value) {
        if (ShowPrimaryValues == value) return;
        ShowPrimaryValues = value;
        NotifyChanged();
    }

    /// <summary>取通道当前显示的模拟量换算系数：开启一次值且文件以二次值存储时乘 primary / secondary。</summary>
    public double GetAnalogDisplayFactor(WaveformChannel channel) => ShowPrimaryValues ? channel.PrimaryDisplayFactor : 1;

    public double GetAnalogDisplayValue(WaveformChannel channel, int sample) => channel.GetAnalogValue(sample) * GetAnalogDisplayFactor(channel);

    /// <summary>把两个游标原子地对齐到检测到的事件采样点，并围绕事件展开视口，保证两条线都可见。</summary>
    public void AlignCursorsToEvent(int firstSample, int secondSample) {
        if (!HasData) return;
        int first = Math.Clamp(firstSample, 0, LastSampleIndex);
        int second = Math.Clamp(secondSample, 0, LastSampleIndex);
        int left = Math.Min(first, second);
        int right = Math.Max(first, second);
        int eventSpan = right - left;
        int cycle = Math.Max(1, PrimaryDocument?.SamplesPerCycle(left) ?? 1);
        int margin = Math.Max(cycle, eventSpan * 2);
        int start = Math.Max(0, left - margin);
        int end = Math.Min(LastSampleIndex, right + margin);
        if (end - start < 2) end = Math.Min(LastSampleIndex, start + 2);
        if (end - start < 2) start = Math.Max(0, end - 2);
        ViewStart = start;
        ViewEnd = Math.Max(start, end);
        Cursor0 = left;
        Cursor1 = right;
        LastMovedCursorSample = right;
        IsCursorDragging = false;
        GroupTop = 0;
        NotifyChanged();
    }

    public bool AddDocument(WaveformDocument document, bool populateBasePage = true, bool notify = true) {
        ArgumentNullException.ThrowIfNull(document);
        if (_documents.Any(d => string.Equals(d.FilePath, document.FilePath, StringComparison.OrdinalIgnoreCase) && document.FilePath.Length > 0)) return false;
        bool wasEmpty = _documents.Count == 0;
        _documents.Add(document);
        if (populateBasePage && _pages.Count > 0) PopulateBasePageWith(document, notify: false);
        if (wasEmpty) {
            ViewStart = 0;
            ViewEnd = LastSampleIndex;
            Cursor0 = 0;
            Cursor1 = Math.Min(LastSampleIndex, Math.Max(1, document.SamplesPerCycle(0)));
            LastMovedCursorSample = Cursor1;
        } else {
            ClampViewAndCursors();
        }
        if (notify) NotifyChanged();
        return true;
    }

    public void RemoveDocument(WaveformDocument document) {
        if (!_documents.Remove(document)) return;
        foreach (var page in _pages) {
            foreach (var group in page.Groups) group.Traces.RemoveAll(t => t.Channel.DocumentPath == document.FilePath);
            page.Groups.RemoveAll(g => g.Traces.Count == 0);
        }
        ClampViewAndCursors();
        NotifyChanged();
    }

    private void PopulateBasePageWith(WaveformDocument document, bool notify) {
        if (_pages.Count == 0) return;
        int pageIndex = 0;
        foreach (var channel in document.AnalogChannels) AddChannelCore(channel, pageIndex);
        foreach (var channel in document.DigitalChannels) AddChannelCore(channel, pageIndex);
        AutoScaleAllCore(_pages[pageIndex]);
        SelectFirstTrace(pageIndex);
        if (notify) NotifyChanged();
    }

    public void SelectPage(int pageIndex) {
        if (pageIndex < 0 || pageIndex >= _pages.Count) return;
        ActivePageIndex = pageIndex;
        SelectFirstTrace(pageIndex);
        GroupTop = 0;
        NotifyChanged();
    }

    private void SelectFirstTrace(int pageIndex) {
        if (pageIndex < 0 || pageIndex >= _pages.Count) { SelectedGroupIndex = SelectedTraceIndex = -1; return; }
        var page = _pages[pageIndex];
        for (int g = 0; g < page.Groups.Count; g++) {
            if (page.Groups[g].Traces.Count > 0) { SelectedGroupIndex = g; SelectedTraceIndex = 0; return; }
        }
        SelectedGroupIndex = SelectedTraceIndex = -1;
    }

    public AddChannelResult AddChannelToActivePage(WaveformChannel channel) {
        if (!_documents.Any(d => d.FilePath == channel.DocumentPath)) return AddChannelResult.NoDocument;
        AddChannelResult result = AddChannelCore(channel, ActivePageIndex);
        if (result == AddChannelResult.Added) {
            if (ActivePage is { } page) AutoScaleAllCore(page);
            NotifyChanged();
        }
        return result;
    }

    private AddChannelResult AddChannelCore(WaveformChannel channel, int pageIndex) {
        if (pageIndex < 0 || pageIndex >= _pages.Count) return AddChannelResult.NoDocument;
        WaveformPage page = _pages[pageIndex];
        foreach (var existing in page.Groups.SelectMany(g => g.Traces)) {
            if (existing.Channel.IsAnalog == channel.IsAnalog && existing.Channel.DocumentPath == channel.DocumentPath && existing.Channel.Index == channel.Index)
                return AddChannelResult.Duplicate;
        }
        WaveformGroup? group = null;
        if (!channel.IsAnalog) {
            if (page.Groups.Count > 0 && !page.Groups[^1].IsAnalog) group = page.Groups[^1];
        }
        if (group == null) {
            group = new WaveformGroup { IsAnalog = channel.IsAnalog };
            page.Groups.Add(group);
        }
        WaveformColor color = ChooseColor(group, channel);
        double initialScale = channel.IsAnalog ? 100 : 1;
        group.Traces.Add(new WaveformTrace { Channel = channel, Color = color, Scale = initialScale, Zoom = 1 });
        SelectedGroupIndex = page.Groups.IndexOf(group);
        SelectedTraceIndex = group.Traces.Count - 1;
        return AddChannelResult.Added;
    }

    private static WaveformColor ChooseColor(WaveformGroup group, WaveformChannel channel) {
        if (channel.IsAnalog) {
            string p = channel.Phase.Trim().ToUpperInvariant();
            WaveformColor? phase = p switch { "A" => WaveformColor.PhaseA, "B" => WaveformColor.PhaseB, "C" => WaveformColor.PhaseC, "N" => WaveformColor.PhaseN, _ => null };
            if (phase is { } c && group.Traces.All(t => t.Color != c)) return c;
        }
        int paletteCount = WaveformColor.Palette.Count;
        for (int j = 0; j < paletteCount; j++) {
            WaveformColor candidate = WaveformColor.Palette[(j + channel.Index) % paletteCount];
            if (group.Traces.All(t => t.Color != candidate)) return candidate;
        }
        return WaveformColor.Palette[channel.Index % paletteCount];
    }

    public static double SmartScale(double absMaximum) {
        if (!double.IsFinite(absMaximum) || absMaximum <= 0) return 0.01;
        static double Up(double value, double step) => Math.Max(1, Math.Ceiling(value / step - 1e-12)) * step;
        if (absMaximum > 1000) return Up(absMaximum, 1000);
        if (absMaximum > 100) return Up(absMaximum, 100);
        if (absMaximum > 10) return Up(absMaximum, 10);
        if (absMaximum > 1) return Math.Max(1, Math.Ceiling(absMaximum - 1e-12));
        if (absMaximum > 0.1) return Up(absMaximum, 0.1);
        if (absMaximum > 0.01) return Up(absMaximum, 0.01);
        return 0.01;
    }

    public void AutoScaleAll() {
        if (ActivePage is { } page) { AutoScaleAllCore(page); NotifyChanged(); }
    }

    private static void AutoScaleAllCore(WaveformPage page) {
        var units = page.Groups.Where(g => g.IsAnalog).SelectMany(g => g.Traces).Where(t => t.Channel.IsAnalog && !string.IsNullOrWhiteSpace(t.Channel.Unit)).Select(t => t.Channel.Unit).Distinct().ToList();
        foreach (string unit in units) {
            double maximum = 0;
            foreach (var group in page.Groups.Where(g => g.IsAnalog)) {
                foreach (var trace in group.Traces.Where(t => t.Channel.Unit == unit)) {
                    if (double.IsFinite(trace.Channel.DataMax)) maximum = Math.Max(maximum, Math.Abs(trace.Channel.DataMax));
                    if (double.IsFinite(trace.Channel.DataMin)) maximum = Math.Max(maximum, Math.Abs(trace.Channel.DataMin));
                }
            }
            double scale = SmartScale(maximum);
            foreach (var group in page.Groups.Where(g => g.IsAnalog)) {
                foreach (var trace in group.Traces.Where(t => t.Channel.Unit == unit)) { trace.Scale = scale; trace.Zoom = 1; }
            }
        }
    }

    public void AutoScaleSelected() {
        if (SelectedAnalogTrace is not { } trace) return;
        double maximum = Math.Max(Math.Abs(trace.Channel.DataMin), Math.Abs(trace.Channel.DataMax));
        trace.Scale = SmartScale(maximum);
        trace.Zoom = 1;
        NotifyChanged();
    }

    public void AdjustAnalogScales(Func<WaveformTrace, bool> predicate, double factor, bool resetToAuto = false) {
        if (ActivePage is not { } page) return;
        bool changed = false;
        foreach (var trace in page.Groups.Where(g => g.IsAnalog).SelectMany(g => g.Traces)) {
            if (!predicate(trace)) continue;
            if (resetToAuto) { trace.Zoom = 1; trace.Scale = SmartScale(Math.Max(Math.Abs(trace.Channel.DataMin), Math.Abs(trace.Channel.DataMax))); }
            else { trace.Zoom = Math.Clamp(trace.Zoom * factor, 0.01, 10000); }
            changed = true;
        }
        if (changed) NotifyChanged();
    }

    public void AdjustSelectedAmplitude(double factor, bool resetToAuto = false) {
        if (SelectedAnalogTrace is not { } trace) return;
        if (resetToAuto) { trace.Scale = SmartScale(Math.Max(Math.Abs(trace.Channel.DataMin), Math.Abs(trace.Channel.DataMax))); trace.Zoom = 1; }
        else trace.Zoom = Math.Clamp(trace.Zoom * factor, 0.01, 10000);
        NotifyChanged();
    }

    public void AdjustPageYZoom(int delta) {
        if (ActivePage is not { } page) return;
        int next = Math.Clamp(page.YZoom + delta, 1, 10);
        if (next == page.YZoom) return;
        page.YZoom = next;
        NotifyChanged();
    }

    public void ResetPageYZoom() {
        if (ActivePage is not { } page || page.YZoom == 1) return;
        page.YZoom = 1;
        NotifyChanged();
    }

    public void SetPageYZoom(int value) { if (ActivePage is { } page) { page.YZoom = Math.Clamp(value, 1, 10); NotifyChanged(); } }

    public bool RemoveTrace(int pageIndex, int groupIndex, int traceIndex) {
        if (pageIndex < 0 || pageIndex >= _pages.Count) return false;
        var page = _pages[pageIndex];
        if (groupIndex < 0 || groupIndex >= page.Groups.Count) return false;
        var group = page.Groups[groupIndex];
        if (traceIndex < 0 || traceIndex >= group.Traces.Count) return false;
        group.Traces.RemoveAt(traceIndex);
        if (group.Traces.Count == 0) page.Groups.RemoveAt(groupIndex);
        if (pageIndex == ActivePageIndex) SelectFirstTrace(pageIndex);
        if (ActivePage is { } active) AutoScaleAllCore(active);
        NotifyChanged();
        return true;
    }

    public bool RemoveSelectedTrace() => SelectedGroup != null && RemoveTrace(ActivePageIndex, SelectedGroupIndex, SelectedTraceIndex);

    public void ClearPage(int pageIndex) {
        if (pageIndex < 0 || pageIndex >= _pages.Count) return;
        _pages[pageIndex].Groups.Clear();
        if (pageIndex == ActivePageIndex) SelectFirstTrace(pageIndex);
        NotifyChanged();
    }

    public void ClearActivePage() => ClearPage(ActivePageIndex);

    public bool MoveTraceWithinGroup(int pageIndex, int groupIndex, int traceIndex, int delta) {
        if (pageIndex < 0 || pageIndex >= _pages.Count) return false;
        var page = _pages[pageIndex];
        if (groupIndex < 0 || groupIndex >= page.Groups.Count) return false;
        var traces = page.Groups[groupIndex].Traces;
        int target = traceIndex + delta;
        if (traceIndex < 0 || traceIndex >= traces.Count || target < 0 || target >= traces.Count) return false;
        (traces[traceIndex], traces[target]) = (traces[target], traces[traceIndex]);
        if (pageIndex == ActivePageIndex && groupIndex == SelectedGroupIndex && traceIndex == SelectedTraceIndex) SelectedTraceIndex = target;
        NotifyChanged();
        return true;
    }

    public bool MoveGroup(int pageIndex, int groupIndex, int delta) {
        if (pageIndex < 0 || pageIndex >= _pages.Count) return false;
        var groups = _pages[pageIndex].Groups;
        int target = groupIndex + delta;
        if (groupIndex < 0 || groupIndex >= groups.Count || target < 0 || target >= groups.Count) return false;
        (groups[groupIndex], groups[target]) = (groups[target], groups[groupIndex]);
        if (pageIndex == ActivePageIndex && SelectedGroupIndex == groupIndex) SelectedGroupIndex = target;
        else if (pageIndex == ActivePageIndex && SelectedGroupIndex == target) SelectedGroupIndex = groupIndex;
        NotifyChanged();
        return true;
    }

    public void SelectTrace(int groupIndex, int traceIndex) {
        if (ActivePage is not { } page || groupIndex < 0 || groupIndex >= page.Groups.Count) return;
        var group = page.Groups[groupIndex];
        if (traceIndex < 0 || traceIndex >= group.Traces.Count) return;
        SelectedGroupIndex = groupIndex;
        SelectedTraceIndex = traceIndex;
        NotifyChanged();
    }

    public void FitAll() {
        ViewStart = 0;
        ViewEnd = LastSampleIndex;
        ClampCursorsToView();
        GroupTop = 0;
        NotifyChanged();
    }

    public void SetViewport(int start, int end) {
        if (!HasData) return;
        int last = LastSampleIndex;
        start = Math.Clamp(start, 0, last);
        end = Math.Clamp(end, 0, last);
        if (end < start) (start, end) = (end, start);
        if (end == start) { if (end < last) end++; else start = Math.Max(0, start - 1); }
        ViewStart = start;
        ViewEnd = end;
        ClampCursorsToView();
        GroupTop = Math.Clamp(GroupTop, 0, Math.Max(0, GroupTop));
        NotifyChanged();
    }

    public void ZoomX(double factor, int? anchorSample = null) {
        if (!HasData) return;
        factor = Math.Clamp(factor, 0.05, 20);
        int span = Math.Max(2, ViewEnd - ViewStart + 1);
        int newSpan = Math.Clamp((int)Math.Ceiling(span / factor), 2, SampleCount);
        if (newSpan == span) return;
        int anchor = Math.Clamp(anchorSample ?? Cursor1, ViewStart, ViewEnd);
        double ratio = (anchor - ViewStart) / (double)Math.Max(1, span - 1);
        int start = anchor - (int)Math.Round(ratio * (newSpan - 1));
        int end = start + newSpan - 1;
        if (start < 0) { end -= start; start = 0; }
        if (end > LastSampleIndex) { start -= end - LastSampleIndex; end = LastSampleIndex; }
        ViewStart = Math.Max(0, start);
        ViewEnd = Math.Min(LastSampleIndex, end);
        ClampCursorsToView();
        NotifyChanged();
    }

    public void ZoomIn() => ZoomX(1.5, Cursor1);
    public void ZoomOut() => ZoomX(1 / 1.5, Cursor1);

    public void ZoomToExpandedCycle() {
        if (!HasData) return;
        int cycles = PrimaryDocument?.SamplesPerCycle(ViewStart) ?? 1;
        int span = Math.Min(SampleCount, Math.Max(2, cycles + 1));
        if (SampleCount <= cycles + 1) { FitAll(); return; }
        int start = Cursor1 - span / 2;
        start = Math.Clamp(start, 0, LastSampleIndex - span + 1);
        SetViewport(start, start + span - 1);
    }

    public void ZoomToRange(int start, int end) => SetViewport(start, end);

    public void PanXByPixels(double pixelDelta, double plotWidth) {
        if (!HasData || plotWidth <= 0) return;
        int span = Math.Max(1, ViewEnd - ViewStart);
        int delta = (int)Math.Round(-pixelDelta * span / plotWidth);
        if (delta == 0) delta = pixelDelta < 0 ? 1 : -1;
        PanXBySamples(delta);
    }

    public void PanXBySamples(int deltaSamples) {
        if (!HasData || deltaSamples == 0) return;
        int span = ViewEnd - ViewStart;
        int maxStart = Math.Max(0, LastSampleIndex - span);
        int start = Math.Clamp(ViewStart + deltaSamples, 0, maxStart);
        if (start == ViewStart) return;
        ViewStart = start;
        ViewEnd = Math.Min(LastSampleIndex, start + span);
        if (Cursor1 < ViewStart || Cursor1 > ViewEnd) Cursor1 = Math.Clamp(Cursor1, ViewStart, ViewEnd);
        if (Cursor0 < ViewStart || Cursor0 > ViewEnd) Cursor0 = Math.Clamp(Cursor0, ViewStart, ViewEnd);
        NotifyChanged();
    }

    public void PanYByPixels(double deltaPixels, double maxScroll) {
        double next = Math.Clamp(GroupTop + deltaPixels, 0, Math.Max(0, maxScroll));
        if (Math.Abs(next - GroupTop) < 0.01) return;
        GroupTop = next;
        NotifyChanged();
    }

    public void SetGroupTop(double value, double maxScroll) {
        GroupTop = Math.Clamp(value, 0, Math.Max(0, maxScroll));
        NotifyChanged();
    }

    public int SampleAtPixel(double pixelX, double plotLeft, double plotWidth) {
        if (!HasData || plotWidth <= 0) return 0;
        double fraction = (pixelX - plotLeft) / plotWidth;
        fraction = Math.Clamp(fraction, 0, 1);
        int sample = (int)Math.Round(ViewStart + fraction * (ViewEnd - ViewStart));
        return Math.Clamp(sample, ViewStart, ViewEnd);
    }

    public double PixelAtSample(int sample, double plotLeft, double plotWidth) {
        int span = Math.Max(1, ViewEnd - ViewStart);
        return plotLeft + (sample - ViewStart) * plotWidth / span;
    }

    public void BeginCursorDrag() { LastMovedCursorSample = Cursor1; IsCursorDragging = true; }
    public void EndCursorDrag() { bool was = IsCursorDragging || LastMovedCursorSample != Cursor1; IsCursorDragging = false; LastMovedCursorSample = Cursor1; if (was) NotifyChanged(); }
    public void DragCursor1(int sample) => MoveCursor1To(Math.Clamp(sample, ViewStart, ViewEnd));

    public void SetCursor1(int sample) {
        if (!HasData) return;
        MoveCursor1To(Math.Clamp(sample, 0, LastSampleIndex));
    }

    private void MoveCursor1To(int sample) {
        if (Cursor1 == sample) return;
        Cursor1 = sample;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void MoveCursor1By(int delta) {
        if (!HasData) return;
        BeginCursorDrag();
        MoveCursor1To(Math.Clamp(Cursor1 + delta, ViewStart, ViewEnd));
    }

    public void SetCursor0(int sample) {
        if (!HasData) return;
        int next = Math.Clamp(sample, ViewStart, ViewEnd);
        if (next == Cursor0) return;
        Cursor0 = next;
        NotifyChanged();
    }

    public void MoveCursor0By(int delta) {
        SetCursor0(Cursor0 + delta);
    }

    public void SetCursor1ToCycleAwayFromCursor0(int cycles = 1) {
        int cycle = PrimaryDocument?.SamplesPerCycle(Cursor0) ?? 1;
        SetCursor1(Math.Clamp(Cursor0 + cycles * cycle, ViewStart, ViewEnd));
    }

    public void ClampViewAndCursors() {
        if (!HasData) { ViewStart = ViewEnd = Cursor0 = Cursor1 = 0; return; }
        ViewStart = Math.Clamp(ViewStart, 0, LastSampleIndex);
        ViewEnd = Math.Clamp(ViewEnd, ViewStart, LastSampleIndex);
        if (ViewEnd == ViewStart && LastSampleIndex > 0) ViewEnd = Math.Min(LastSampleIndex, ViewStart + 1);
        Cursor0 = Math.Clamp(Cursor0, ViewStart, ViewEnd);
        Cursor1 = Math.Clamp(Cursor1, ViewStart, ViewEnd);
        LastMovedCursorSample = Math.Clamp(LastMovedCursorSample, 0, LastSampleIndex);
    }

    private void ClampCursorsToView() {
        Cursor0 = Math.Clamp(Cursor0, ViewStart, ViewEnd);
        Cursor1 = Math.Clamp(Cursor1, ViewStart, ViewEnd);
        LastMovedCursorSample = Math.Clamp(LastMovedCursorSample, 0, LastSampleIndex);
    }

    public void SetRangeSelectMode(bool enabled) { RangeSelectMode = enabled; NotifyChanged(); }
    public void SetColorMode(bool enabled) { ColorMode = enabled; NotifyChanged(); }
    public void SetValueDisplay(WaveformValueDisplay display) { ValueDisplay = display; NotifyChanged(); }
    public void SetTimeUnit(string unit) { TimeUnit = unit == "s" ? "s" : "ms"; NotifyChanged(); }
    public void SetTimeRelativeToCursor0(bool value) { TimeRelativeToCursor0 = value; NotifyChanged(); }
    public void SetTimeZoom(double value) { TimeZoom = Math.Clamp(value, 0.2, 500); NotifyChanged(); }
    public void SetBackground(byte r, byte g, byte b) { BackgroundR = r; BackgroundG = g; BackgroundB = b; NotifyChanged(); }
    public void SetValueDecimals(int decimals) { ValueDecimals = Math.Clamp(decimals, 0, 4); NotifyChanged(); }
    public void SetGridX(int count) { /* 固定十等分；保留设置项用于配置兼容。 */ }

    public string TimeDifferenceText() {
        if (!HasData) return "Δt: --";
        double dt = TimeAt(Cursor1) - TimeAt(Cursor0);
        return "Δt: " + FormatTimeDelta(dt);
    }

    public double TimeAt(int sample) {
        WaveformDocument? doc = PrimaryDocument;
        return doc == null ? 0 : doc.TimeAt(sample);
    }

    public static string FormatTimeDelta(double milliseconds) {
        double abs = Math.Abs(milliseconds);
        if (abs < 1e-12) return "0 ms";
        if (abs >= 1000) return (milliseconds / 1000.0).ToString("0.######", CultureInfo.InvariantCulture) + " s";
        if (abs >= 1) return milliseconds.ToString("0.######", CultureInfo.InvariantCulture) + " ms";
        return (milliseconds * 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " µs";
    }

    public string BuildAbsoluteTimeText() {
        if (!HasData || PrimaryDocument is not { } doc) return "当前绝对时间: --";
        DateTime time = doc.AbsoluteTimeAt(Cursor1);
        return time == default ? "当前绝对时间: --" : "当前绝对时间: " + time.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
    }

    public string BuildSampleText() => HasData ? $"采样点: {Cursor1 + 1}" : "采样点: --";

    public string BuildMovingDeltaText() {
        if (!HasData) return "";
        double dt = TimeAt(Cursor1) - TimeAt(LastMovedCursorSample);
        return "移动线Δt: " + FormatTimeDelta(dt);
    }

    public string BuildRecordingStartText() {
        if (PrimaryDocument is not { } doc) return "录波时刻: --";
        DateTime t = doc.StartTime;
        return t == default ? "录波时刻: --" : "录波时刻: " + t.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
    }

    public double CalculateRms(WaveformTrace trace, int centerSample) {
        if (!trace.Channel.IsAnalog) return 0;
        double factor = GetAnalogDisplayFactor(trace.Channel);
        int cycle = PrimaryDocument?.SamplesPerCycle(centerSample) ?? 1;
        int half = Math.Max(1, cycle / 2);
        int start = Math.Clamp(centerSample - half, 0, Math.Max(0, trace.Channel.SampleCount - 1));
        int end = Math.Clamp(centerSample + half, start, Math.Max(0, trace.Channel.SampleCount - 1));
        double sum = 0; int count = 0;
        for (int i = start; i <= end; i++) { double v = trace.Channel.GetAnalogValue(i) * factor; sum += v * v; count++; }
        return count > 0 ? Math.Sqrt(sum / count) : 0;
    }

    public void ReplacePages(IReadOnlyList<WaveformPage> pages, int activePageIndex) {
        _pages.Clear();
        _pages.AddRange(pages);
        ActivePageIndex = Math.Clamp(activePageIndex, 0, Math.Max(0, _pages.Count - 1));
        if (ActivePage is { } page) {
            var units = page.Groups.Where(g => g.IsAnalog).SelectMany(g => g.Traces).ToList();
            SelectFirstTrace(ActivePageIndex);
            ClampViewAndCursors();
        }
        NotifyChanged();
    }

    public void LoadPagesForConfig(IReadOnlyList<WaveformPage> pages, int activePageIndex) => ReplacePages(pages, activePageIndex);

    public IReadOnlyList<string> GetDefaultPageNames() => DefaultPageNames;
}
