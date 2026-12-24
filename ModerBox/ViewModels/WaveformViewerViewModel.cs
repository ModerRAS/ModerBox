using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using ModerBox.Comtrade.WaveformViewer;
using ReactiveUI;

namespace ModerBox.ViewModels;

public sealed class WaveformTreeNode : ViewModelBase {
    public ObservableCollection<WaveformTreeNode> Children { get; } = new();
    public WaveformChannel? Channel { get; init; }
    public bool IsFileNode { get; init; }
    public bool IsChannelNode { get; init; }
    public bool IsTraceReference { get; init; }
    public bool IsPlaceholder { get; init; }
    public int PageIndex { get; init; } = -1;
    public int GroupIndex { get; init; } = -1;
    public int TraceIndex { get; init; } = -1;
    public IBrush IconBrush { get; init; } = new SolidColorBrush(Color.FromRgb(70, 70, 70));
    public string ToolTipText { get; init; } = "";
}

/// <summary>波形查看页面的视图模型：负责文件加载、通道树、页面树与状态栏。</summary>
public sealed class WaveformViewerViewModel : ViewModelBase {
    private int _statusVersion;
    private bool _isMovingStatus;
    private string _structureSignature = "";
    private string _statusMessage = "";
    private string _timeDeltaText = "Δt: --";
    private string _sampleText = "采样点: --";
    private string _absoluteTimeText = "当前绝对时间: --";
    private string _recordingStartText = "录波时刻: --";
    private bool _isBusy;

    public WaveformWorkspace Workspace { get; }
    public ObservableCollection<WaveformTreeNode> FileTreeItems { get; } = new();
    public ObservableCollection<WaveformTreeNode> CalculationTreeItems { get; } = new();
    public ObservableCollection<WaveformTreeNode> PageTreeItems { get; } = new();

    public string StatusMessage { get => _statusMessage; set => this.RaiseAndSetIfChanged(ref _statusMessage, value); }
    public string TimeDeltaText { get => _timeDeltaText; set => this.RaiseAndSetIfChanged(ref _timeDeltaText, value); }
    public string SampleText { get => _sampleText; set => this.RaiseAndSetIfChanged(ref _sampleText, value); }
    public string AbsoluteTimeText { get => _absoluteTimeText; set => this.RaiseAndSetIfChanged(ref _absoluteTimeText, value); }
    public string RecordingStartText { get => _recordingStartText; set => this.RaiseAndSetIfChanged(ref _recordingStartText, value); }
    public bool IsBusy { get => _isBusy; set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    public WaveformViewerViewModel() {
        Title = "波形查看";
        Icon = "Wave";
        Workspace = new WaveformWorkspace();
        Workspace.Changed += OnWorkspaceChanged;
        CalculationTreeItems.Add(new WaveformTreeNode { Title = "暂无计算通道", Icon = "ℹ", IsPlaceholder = true, ToolTipText = "当前页面用于查看原始录波；RSA 的继电保护计算模块不在本次波形查看功能范围内" });
        RefreshAll();
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e) {
        UpdateStatusTexts();
        string signature = BuildStructureSignature();
        if (signature != _structureSignature) {
            _structureSignature = signature;
            RebuildTrees();
        }
        if (Workspace.IsCursorDragging) {
            _isMovingStatus = true;
            StatusMessage = Workspace.BuildMovingDeltaText();
        } else if (_isMovingStatus) {
            _isMovingStatus = false;
            StatusMessage = "";
        }
    }

    public void RefreshAll() {
        UpdateStatusTexts();
        _structureSignature = BuildStructureSignature();
        RebuildTrees();
    }

    private void UpdateStatusTexts() {
        TimeDeltaText = Workspace.TimeDifferenceText();
        SampleText = Workspace.BuildSampleText();
        AbsoluteTimeText = Workspace.BuildAbsoluteTimeText();
        RecordingStartText = Workspace.BuildRecordingStartText();
    }

    public void ShowStatus(string text, bool autoClear = true) {
        _isMovingStatus = false;
        int version = ++_statusVersion;
        StatusMessage = text;
        if (autoClear) _ = ClearStatusLaterAsync(version);
    }

    private async Task ClearStatusLaterAsync(int version) {
        try { await Task.Delay(5000).ConfigureAwait(false); } catch { return; }
        Dispatcher.UIThread.Post(() => { if (version == _statusVersion && !_isMovingStatus) StatusMessage = ""; });
    }

    public async Task OpenFilesAsync(System.Collections.Generic.IEnumerable<string> paths) {
        if (IsBusy) return;
        string[] normalized = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(NormalizeCfgPath).Where(p => p != null).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (normalized.Length == 0) { ShowStatus("未选择有效的 COMTRADE 配置文件（.cfg）"); return; }
        IsBusy = true;
        int loaded = 0; string lastError = "";
        try {
            foreach (string path in normalized) {
                if (Workspace.Documents.Any(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase))) continue;
                ShowStatus($"正在加载 {System.IO.Path.GetFileName(path)} …", autoClear: false);
                try {
                    WaveformDocument document = await WaveformDocument.LoadAsync(path);
                    if (Workspace.AddDocument(document)) { loaded++; await Task.Yield(); }
                } catch (Exception ex) {
                    lastError = ex.Message;
                }
            }
        } finally { IsBusy = false; }
        if (loaded > 0) ShowStatus(lastError.Length == 0 ? $"已加载 {loaded} 个录波文件" : $"已加载 {loaded} 个文件；部分失败：{lastError}");
        else ShowStatus("打开失败：" + (lastError.Length > 0 ? lastError : "文件已加载或没有可读取的数据"));
        RefreshAll();
    }

    private static string? NormalizeCfgPath(string? path) {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try {
            string full = System.IO.Path.GetFullPath(path.Trim().Trim('"'));
            string extension = System.IO.Path.GetExtension(full);
            if (extension.Equals(".dat", StringComparison.OrdinalIgnoreCase)) full = System.IO.Path.ChangeExtension(full, ".cfg");
            else if (!extension.Equals(".cfg", StringComparison.OrdinalIgnoreCase)) return null;
            return System.IO.File.Exists(full) ? full : null;
        } catch { return null; }
    }

    public void AddChannelFromNode(WaveformTreeNode? node) {
        if (node?.Channel is not { } channel) return;
        AddChannelResult result = Workspace.AddChannelToActivePage(channel);
        ShowStatus(result switch {
            AddChannelResult.Added => $"通道添加成功：{channel.Name}",
            AddChannelResult.Duplicate => "页面不能重复放置通道",
            _ => "请先打开对应的录波文件",
        });
    }

    public void SelectPage(int pageIndex) {
        if (pageIndex < 0 || pageIndex >= Workspace.Pages.Count) return;
        Workspace.SelectPage(pageIndex);
    }

    public void SelectTraceFromPageNode(WaveformTreeNode? node) {
        if (node is not { IsTraceReference: true }) return;
        if (node.PageIndex != Workspace.ActivePageIndex) Workspace.SelectPage(node.PageIndex);
        Workspace.SelectTrace(node.GroupIndex, node.TraceIndex);
    }

    public void ExecuteViewerCommand(string command) {
        switch (command) {
            case "Y+": Workspace.AdjustPageYZoom(1); ShowStatus($"Y方向放大：{Workspace.ActivePage?.YZoom ?? 1} 级"); break;
            case "Y-": Workspace.AdjustPageYZoom(-1); ShowStatus($"Y方向缩小：{Workspace.ActivePage?.YZoom ?? 1} 级"); break;
            case "Y0": Workspace.ResetPageYZoom(); ShowStatus("Y方向已复位"); break;
            case "X+": Workspace.ZoomIn(); ShowStatus($"X方向放大，压缩比 {CompressionRatioText()}"); break;
            case "X-": Workspace.ZoomOut(); ShowStatus($"X方向缩小，压缩比 {CompressionRatioText()}"); break;
            case "XFit": Workspace.FitAll(); ShowStatus($"X全压缩，压缩比 {CompressionRatioText()}"); break;
            case "XExpand": Workspace.ZoomToExpandedCycle(); ShowStatus($"X全展开，压缩比 {CompressionRatioText()}"); break;
            case "XRange": ToggleRangeMode(); break;
            case "AutoAll": Workspace.AutoScaleAll(); ShowStatus("全部自动调整"); break;
            case "AutoVoltage": Workspace.AdjustAnalogScales(t => t.Channel.IsAnalog && t.Channel.Unit.Contains("V", StringComparison.OrdinalIgnoreCase), 1, resetToAuto: true); ShowStatus("电压通道自动调整"); break;
            case "Voltage+": Workspace.AdjustAnalogScales(t => t.Channel.IsAnalog && t.Channel.Unit.Contains("V", StringComparison.OrdinalIgnoreCase), 1.25); ShowStatus("电压通道放大"); break;
            case "Voltage-": Workspace.AdjustAnalogScales(t => t.Channel.IsAnalog && t.Channel.Unit.Contains("V", StringComparison.OrdinalIgnoreCase), 0.8); ShowStatus("电压通道缩小"); break;
            case "AutoCurrent": Workspace.AdjustAnalogScales(t => t.Channel.IsAnalog && t.Channel.Unit.Contains("A", StringComparison.OrdinalIgnoreCase), 1, resetToAuto: true); ShowStatus("电流通道自动调整"); break;
            case "Current+": Workspace.AdjustAnalogScales(t => t.Channel.IsAnalog && t.Channel.Unit.Contains("A", StringComparison.OrdinalIgnoreCase), 1.25); ShowStatus("电流通道放大"); break;
            case "Current-": Workspace.AdjustAnalogScales(t => t.Channel.IsAnalog && t.Channel.Unit.Contains("A", StringComparison.OrdinalIgnoreCase), 0.8); ShowStatus("电流通道缩小"); break;
            case "AutoSelected": if (Workspace.SelectedAnalogTrace == null) { ShowStatus("请先在波形区选择一条模拟量通道"); break; } Workspace.AutoScaleSelected(); ShowStatus("当前通道自动调整"); break;
            case "Selected+": if (Workspace.SelectedAnalogTrace == null) { ShowStatus("请先在波形区选择一条模拟量通道"); break; } Workspace.AdjustSelectedAmplitude(1.25); ShowStatus("当前通道放大"); break;
            case "Selected-": if (Workspace.SelectedAnalogTrace == null) { ShowStatus("请先在波形区选择一条模拟量通道"); break; } Workspace.AdjustSelectedAmplitude(0.8); ShowStatus("当前通道缩小"); break;
            case "DeleteSelected": if (Workspace.RemoveSelectedTrace()) ShowStatus("已删除选中通道"); else ShowStatus("当前没有可删除的通道"); break;
            case "ClearPage": Workspace.ClearActivePage(); ShowStatus("当前页面已清空"); break;
        }
    }

    public void ToggleRangeMode() {
        if (!Workspace.HasData) { ShowStatus("请先打开录波文件"); return; }
        Workspace.SetRangeSelectMode(!Workspace.RangeSelectMode);
        ShowStatus(Workspace.RangeSelectMode ? "X区间选择：在波形区按住左键拖出要放大的区间（或随时按住 Ctrl 拖动）" : "已退出 X区间选择");
    }

    private string CompressionRatioText() {
        if (!Workspace.HasData) return "--";
        return $"{(Workspace.ViewEnd - Workspace.ViewStart) / 10.0:0.###} 点/格";
    }

    public async Task<bool> SaveConfigAsync(string path) {
        try { await WaveformConfigStore.SaveAsync(Workspace, path); ShowStatus($"配置已保存：{path}"); return true; }
        catch (Exception ex) { ShowStatus("配置保存失败：" + ex.Message); return false; }
    }

    public async Task<bool> LoadConfigAsync(string path) {
        IsBusy = true;
        try {
            WaveformConfigLoadResult result = await WaveformConfigStore.LoadIntoAsync(Workspace, path);
            string message = $"配置已打开：恢复 {result.RestoredTraces} 个通道" + (result.Warnings.Count > 0 ? $"；{result.Warnings.Count} 项被跳过" : "");
            RefreshAll();
            UpdateStatusTexts();
            ShowStatus(message);
            return true;
        } catch (Exception ex) { ShowStatus("配置打开失败：" + ex.Message); return false; }
        finally { IsBusy = false; }
    }

    private string BuildStructureSignature() {
        var sb = new StringBuilder();
        foreach (var doc in Workspace.Documents) {
            sb.Append("D:").Append(doc.FilePath).Append("|");
            foreach (var ch in doc.Channels) sb.Append(ch.Index).Append(ch.IsAnalog ? "a" : "d").Append(ch.Name).Append("|");
        }
        sb.Append("P:").Append(Workspace.ActivePageIndex).Append("|");
        for (int p = 0; p < Workspace.Pages.Count; p++) {
            var page = Workspace.Pages[p];
            sb.Append("p").Append(p).Append(":").Append(page.YZoom).Append("[");
            foreach (var group in page.Groups) {
                sb.Append(group.IsAnalog ? "A" : "D").Append("{");
                foreach (var trace in group.Traces) {
                    sb.Append(trace.Channel.DocumentPath).Append("#").Append(trace.Channel.Index).Append(":").Append(trace.DisplayName).Append(":").Append(trace.Channel.Unit).Append(":").Append(trace.Color.Hex).Append(":").Append(trace.Scale.ToString("R")).Append(":").Append(trace.Zoom.ToString("R")).Append(":").Append(trace.Visible ? "1" : "0").Append(";");
                }
                sb.Append("}");
            }
            sb.Append("]");
        }
        return sb.ToString();
    }

    private void RebuildTrees() {
        RebuildFileTree();
        RebuildPageTree();
    }

    private void RebuildFileTree() {
        FileTreeItems.Clear();
        if (Workspace.Documents.Count == 0) {
            FileTreeItems.Add(new WaveformTreeNode { Title = "尚未打开录波文件", Icon = "＋", IsPlaceholder = true, ToolTipText = "点击上方“打开…”或把 .cfg 文件拖入窗口" });
            return;
        }
        foreach (var doc in Workspace.Documents) {
            var fileNode = new WaveformTreeNode { Title = doc.FileName, Icon = "▣", IsFileNode = true, ToolTipText = doc.FilePath };
            var analogNode = new WaveformTreeNode { Title = $"模拟量 ({doc.AnalogCount})", Icon = "∿", ToolTipText = "双击通道将其添加到当前页面" };
            foreach (var channel in doc.AnalogChannels) analogNode.Children.Add(CreateChannelNode(channel));
            var digitalNode = new WaveformTreeNode { Title = $"状态量 ({doc.DigitalCount})", Icon = "▦", ToolTipText = "双击通道将其添加到当前页面" };
            foreach (var channel in doc.DigitalChannels) digitalNode.Children.Add(CreateChannelNode(channel));
            fileNode.Children.Add(analogNode);
            fileNode.Children.Add(digitalNode);
            FileTreeItems.Add(fileNode);
        }
    }

    private static WaveformTreeNode CreateChannelNode(WaveformChannel channel) {
        var color = channel.IsAnalog ? channel.DefaultColor : WaveformColor.Palette[channel.Index % WaveformColor.Palette.Count];
        return new WaveformTreeNode {
            Title = channel.Name,
            Icon = channel.IsAnalog ? "●" : "■",
            IconBrush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
            IsChannelNode = true,
            Channel = channel,
            ToolTipText = $"{(channel.IsAnalog ? "模拟量" : "状态量")} #{channel.Index + 1}" + (string.IsNullOrWhiteSpace(channel.Unit) ? "" : $" · {channel.Unit}") + (string.IsNullOrWhiteSpace(channel.Phase) ? "" : $" · {channel.Phase} 相") + "\n双击添加到当前页面",
        };
    }

    private void RebuildPageTree() {
        PageTreeItems.Clear();
        int p = Workspace.ActivePageIndex;
        if (p < 0 || p >= Workspace.Pages.Count) return;
        var page = Workspace.Pages[p];
        int traces = page.Groups.Sum(g => g.Traces.Count);
        var pageNode = new WaveformTreeNode {
            Title = $"{page.Name}  ({traces})", Icon = "▶", PageIndex = p,
            ToolTipText = "当前页面；顶部工具栏可切换“基础页面 / 页面1…9 / 临时页面”",
        };
        for (int g = 0; g < page.Groups.Count; g++) {
            var group = page.Groups[g];
            var groupNode = new WaveformTreeNode { Title = group.IsAnalog ? $"模拟量组 {g + 1}" : $"状态量组 {g + 1}", Icon = group.IsAnalog ? "∿" : "▦", PageIndex = p, GroupIndex = g };
            for (int t = 0; t < group.Traces.Count; t++) {
                var trace = group.Traces[t];
                groupNode.Children.Add(new WaveformTreeNode {
                    Title = trace.DisplayName, Icon = group.IsAnalog ? "●" : "■", IconBrush = new SolidColorBrush(Color.FromRgb(trace.Color.R, trace.Color.G, trace.Color.B)),
                    PageIndex = p, GroupIndex = g, TraceIndex = t, IsTraceReference = true,
                    ToolTipText = $"通道参数：量程 {trace.DisplayScaleText()}，显示范围 ±{trace.DisplayRange:0.####}，缩放 ×{trace.Zoom:0.###}" + (trace.Visible ? "" : "（已隐藏）"),
                });
            }
            pageNode.Children.Add(groupNode);
        }
        PageTreeItems.Add(pageNode);
    }
}

public static class WaveformTraceUiExtensions {
    public static string DisplayScaleText(this WaveformTrace trace) => trace.Channel.IsAnalog ? $"{trace.Scale:0.####}" : "数字状态";
}