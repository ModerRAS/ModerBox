using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ModerBox.Comtrade.WaveformViewer;

namespace ModerBox.Views.Dialogs;

public partial class WaveformChannelSettingsWindow : Window {
    private sealed class TraceEntry {
        public required WaveformGroup Group { get; init; }
        public required WaveformTrace Trace { get; init; }
        public int GroupIndex { get; init; }
        public int TraceIndex { get; init; }
        public override string ToString() => $"{(Trace.Channel.IsAnalog ? "∿" : "▦")}  {Trace.DisplayName}   {Trace.Color.Hex}";
    }
    private sealed class ColorOption {
        public required string Name { get; init; }
        public required WaveformColor Color { get; init; }
        public override string ToString() => $"{Name}  {Color.Hex}";
    }
    private sealed record TraceState(string Name, string Unit, string Phase, WaveformColor Color, double Scale, double Zoom, bool Visible);
    private sealed record GroupState(WaveformGroup Group, WaveformTrace[] Traces, List<TraceState> States);

    private readonly WaveformWorkspace _workspace;
    private readonly WaveformPage _page;
    private readonly List<TraceState> _initialStates = new();
    private readonly List<GroupState> _groupsSnapshot = new();
    private List<TraceEntry> _entries = new();
    private List<ColorOption> _colors = new();
    private bool _loading = true;
    private TraceEntry? _current;
    private int _currentIndex = -1;

    public WaveformChannelSettingsWindow() : this(new WaveformWorkspace()) { }

    public WaveformChannelSettingsWindow(WaveformWorkspace workspace) {
        _workspace = workspace;
        _page = workspace.ActivePage ?? new WaveformPage { Name = "基础页面" };
        InitializeComponent();
        Snapshot();
        BuildColorOptions();
        ColorBox.ItemsSource = _colors;
        RebuildEntries(0);
        _loading = false;
        if (_entries.Count > 0) TraceList.SelectedIndex = 0;
    }

    private void Snapshot() {
        foreach (var group in _page.Groups) {
            var states = new List<TraceState>();
            foreach (var trace in group.Traces) {
                var state = new TraceState(trace.Channel.Name, trace.Channel.Unit, trace.Channel.Phase, trace.Color, trace.Scale, trace.Zoom, trace.Visible);
                states.Add(state); _initialStates.Add(state);
            }
            _groupsSnapshot.Add(new GroupState(group, group.Traces.ToArray(), states));
        }
    }

    private void BuildColorOptions() {
        _colors.Add(new ColorOption { Name = "A 相 · 黄", Color = WaveformColor.PhaseA });
        _colors.Add(new ColorOption { Name = "B 相 · 绿", Color = WaveformColor.PhaseB });
        _colors.Add(new ColorOption { Name = "C 相 · 红", Color = WaveformColor.PhaseC });
        _colors.Add(new ColorOption { Name = "N 相 · 蓝", Color = WaveformColor.PhaseN });
        _colors.Add(new ColorOption { Name = "白色（高对比）", Color = new WaveformColor(230, 230, 230) });
        for (int i = 0; i < WaveformColor.Palette.Count; i++) {
            var c = WaveformColor.Palette[i];
            if (_colors.All(x => x.Color != c)) _colors.Add(new ColorOption { Name = $"参考调色板 {i + 1}", Color = c });
        }
    }

    private void RebuildEntries(int selectIndex) {
        _entries = new List<TraceEntry>();
        for (int g = 0; g < _page.Groups.Count; g++) {
            var group = _page.Groups[g];
            for (int t = 0; t < group.Traces.Count; t++) _entries.Add(new TraceEntry { Group = group, Trace = group.Traces[t], GroupIndex = g, TraceIndex = t });
        }
        bool old = _loading; _loading = true;
        TraceList.ItemsSource = _entries;
        TraceList.SelectedIndex = _entries.Count == 0 ? -1 : Math.Clamp(selectIndex, 0, _entries.Count - 1);
        _loading = old;
        if (_entries.Count > 0) LoadEntry(TraceList.SelectedIndex);
        else ClearFields();
    }

    private void OnTraceSelectionChanged(object? sender, SelectionChangedEventArgs e) {
        if (_loading) return;
        LoadEntry(TraceList.SelectedIndex);
    }

    private void LoadEntry(int index) {
        if (index < 0 || index >= _entries.Count) { _current = null; _currentIndex = -1; ClearFields(); return; }
        _current = _entries[index];
        _currentIndex = index;
        _loading = true;
        var trace = _current.Trace;
        NameBox.Text = trace.Channel.Name;
        UnitBox.Text = trace.Channel.Unit;
        PhaseBox.Text = trace.Channel.Phase;
        ScaleBox.Text = trace.Scale.ToString("0.####", CultureInfo.InvariantCulture);
        ZoomBox.Text = trace.Zoom.ToString("0.####", CultureInfo.InvariantCulture);
        VisibleBox.IsChecked = trace.Visible;
        int colorIndex = _colors.FindIndex(c => c.Color == trace.Color);
        if (colorIndex < 0) { _colors.Add(new ColorOption { Name = $"自定义 {trace.Color.Hex}", Color = trace.Color }); ColorBox.ItemsSource = null; ColorBox.ItemsSource = _colors; colorIndex = _colors.Count - 1; }
        ColorBox.SelectedIndex = colorIndex;
        bool analog = trace.Channel.IsAnalog;
        UnitBox.IsEnabled = analog; PhaseBox.IsEnabled = analog; ScaleBox.IsEnabled = analog; ZoomBox.IsEnabled = analog;
        UpButton.IsEnabled = DownButton.IsEnabled = _entries.Count > 1;
        DeleteButton.IsEnabled = true;
        _loading = false;
    }

    private void ClearFields() {
        _loading = true;
        NameBox.Text = ""; UnitBox.Text = ""; PhaseBox.Text = ""; ScaleBox.Text = ""; ZoomBox.Text = ""; ColorBox.SelectedIndex = -1; VisibleBox.IsChecked = false;
        NameBox.IsEnabled = UnitBox.IsEnabled = PhaseBox.IsEnabled = ScaleBox.IsEnabled = ZoomBox.IsEnabled = ColorBox.IsEnabled = VisibleBox.IsEnabled = false;
        UpButton.IsEnabled = DownButton.IsEnabled = DeleteButton.IsEnabled = false;
        _loading = false;
    }

    private void OnNameChanged(object? sender, TextChangedEventArgs e) {
        if (_loading || _current == null) return;
        string value = NameBox.Text?.Trim() ?? "";
        if (value.Length == 0) return;
        _current.Trace.Channel.Name = value;
        RefreshEntryText();
    }

    private void OnColorChanged(object? sender, SelectionChangedEventArgs e) {
        if (_loading || _current == null) return;
        int idx = ColorBox.SelectedIndex;
        if (idx < 0 || idx >= _colors.Count) return;
        _current.Trace.Color = _colors[idx].Color;
        RefreshEntryText();
    }

    private void OnUnitChanged(object? sender, TextChangedEventArgs e) {
        if (_loading || _current == null) return;
        _current.Trace.Channel.Unit = UnitBox.Text?.Trim() ?? "";
        _workspace.NotifyChanged();
    }

    private void OnPhaseChanged(object? sender, TextChangedEventArgs e) {
        if (_loading || _current == null) return;
        _current.Trace.Channel.Phase = PhaseBox.Text?.Trim() ?? "";
        _workspace.NotifyChanged();
    }

    private void OnScaleChanged(object? sender, TextChangedEventArgs e) {
        if (_loading || _current == null) return;
        if (double.TryParse(ScaleBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value > 0 && double.IsFinite(value)) {
            _current.Trace.Scale = Math.Clamp(value, 1e-9, 1e12);
            _workspace.NotifyChanged();
        }
    }

    private void OnZoomChanged(object? sender, TextChangedEventArgs e) {
        if (_loading || _current == null) return;
        if (double.TryParse(ZoomBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value > 0 && double.IsFinite(value)) {
            _current.Trace.Zoom = Math.Clamp(value, 0.01, 10000);
            _workspace.NotifyChanged();
        }
    }

    private void OnVisibleClick(object? sender, RoutedEventArgs e) {
        if (_loading || _current == null) return;
        _current.Trace.Visible = VisibleBox.IsChecked == true;
        RefreshEntryText();
    }

    private void RefreshEntryText() {
        if (_current == null) return;
        int index = _currentIndex;
        bool old = _loading; _loading = true;
        TraceList.ItemsSource = null; TraceList.ItemsSource = _entries; TraceList.SelectedIndex = index;
        _loading = old;
        _workspace.NotifyChanged();
    }

    private void OnMoveUpClick(object? sender, RoutedEventArgs e) => Move(-1);
    private void OnMoveDownClick(object? sender, RoutedEventArgs e) => Move(1);
    private void Move(int delta) {
        if (_current == null) return;
        int index = _currentIndex;
        bool moved = _current.Group.IsAnalog
            ? _workspace.MoveGroup(_workspace.ActivePageIndex, _current.GroupIndex, delta)
            : _workspace.MoveTraceWithinGroup(_workspace.ActivePageIndex, _current.GroupIndex, _current.TraceIndex, delta);
        if (!moved) return;
        RebuildEntries(index + delta);
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e) {
        if (_current == null) return;
        int index = _currentIndex;
        if (!_workspace.RemoveTrace(_workspace.ActivePageIndex, _current.GroupIndex, _current.TraceIndex)) return;
        RebuildEntries(Math.Min(index, _entries.Count - 1));
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) {
        // 先恢复原属性，再恢复分组与顺序。
        _page.Groups.Clear();
        foreach (var gs in _groupsSnapshot) {
            for (int t = 0; t < gs.Traces.Length; t++) {
                var state = gs.States[t];
                var trace = gs.Traces[t];
                trace.Channel.Name = state.Name; trace.Channel.Unit = state.Unit; trace.Channel.Phase = state.Phase;
                trace.Color = state.Color; trace.Scale = state.Scale; trace.Zoom = state.Zoom; trace.Visible = state.Visible;
            }
            gs.Group.Traces.Clear(); gs.Group.Traces.AddRange(gs.Traces);
            _page.Groups.Add(gs.Group);
        }
        _workspace.NotifyChanged();
        Close(false);
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => Close(true);
}