using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ModerBox.Comtrade.WaveformViewer;
using ModerBox.ViewModels;
using ModerBox.Views.Dialogs;

namespace ModerBox.Views.UserControls;

public partial class WaveformViewer : UserControl {
    private WaveformViewerViewModel? _vm;
    private WaveformWorkspace? _attachedWorkspace;
    private string? _configPath;
    private bool _harmonicBusy;
    private WaveformEventDetectionReport? _detectionReport;
    private WaveformDocument? _detectionDocument;
    private string? _alignedPhase;

    public WaveformViewer() {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel(DataContext as WaveformViewerViewModel);
        Loaded += OnLoaded;
        Unloaded += (_, _) => DetachViewModel();
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Bubble);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e) {
        AttachViewModel(DataContext as WaveformViewerViewModel);
        SyncAll();
        Plot.Focus();
    }

    private void AttachViewModel(WaveformViewerViewModel? vm) {
        if (ReferenceEquals(_vm, vm) && ReferenceEquals(_attachedWorkspace, vm?.Workspace)) return;
        DetachViewModel();
        _vm = vm;
        if (_vm != null) {
            _attachedWorkspace = _vm.Workspace;
            Plot.Workspace = _vm.Workspace;
            Overview.Workspace = _vm.Workspace;
            _vm.Workspace.Changed += OnWorkspaceChanged;
            HideDetectionPanel();
            SyncAll();
        }
    }

    private void DetachViewModel() {
        if (_attachedWorkspace != null) _attachedWorkspace.Changed -= OnWorkspaceChanged;
        _attachedWorkspace = null;
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e) {
        var workspace = _vm?.Workspace;
        if (_detectionReport != null && workspace != null) {
            if (!ReferenceEquals(workspace.PrimaryDocument, _detectionDocument)) {
                HideDetectionPanel();
            } else if (_alignedPhase != null) {
                var aligned = _detectionReport.Phases.FirstOrDefault(p => p.Detected && p.Phase == _alignedPhase);
                if (aligned == null || workspace.Cursor0 != aligned.FirstSample || workspace.Cursor1 != aligned.SecondSample) {
                    _alignedPhase = null;
                    RebuildDetectionPanel(_detectionReport);
                }
            }
        }
        SyncAll();
    }

    private void SyncAll() {
        SyncPageButtons();
        SyncPrimaryValuesButton();
    }

    private void SyncPrimaryValuesButton() {
        bool active = _vm?.Workspace.ShowPrimaryValues == true;
        PrimaryValuesButton.Classes.Set("active", active);
    }

    private void SyncPageButtons() {
        var vm = _vm;
        if (vm == null) return;
        foreach (var button in PageButtonsPanel.Children.OfType<Button>()) {
            if (button.Tag is string tag && int.TryParse(tag, out int pageIndex)) button.Classes.Set("active", pageIndex == vm.Workspace.ActivePageIndex);
        }
        RangeModeButton.Classes.Set("active", vm.Workspace.RangeSelectMode);
    }

    private void OnPrimaryValuesClick(object? sender, RoutedEventArgs e) {
        var vm = _vm;
        if (vm == null) return;
        if (!vm.Workspace.HasData) {
            vm.ShowStatus("请先打开录波文件，再切换一次值显示");
            return;
        }
        bool next = !vm.Workspace.ShowPrimaryValues;
        vm.Workspace.SetShowPrimaryValues(next);
        SyncPrimaryValuesButton();
        if (!next) {
            vm.ShowStatus("已恢复二次值显示（原始采样口径）");
        } else {
            int converted = vm.Workspace.Documents.SelectMany(d => d.AnalogChannels).Count(c => c.HasPrimaryDisplayConversion);
            vm.ShowStatus(converted > 0
                ? $"已切换为一次值显示：{converted} 个模拟量通道按 primary / secondary 变比换算"
                : "已切换为一次值显示：本录波模拟量均为原始一次值或变比为 1");
        }
        Plot.Focus();
    }

    private async void OnHarmonicAnalysisClick(object? sender, RoutedEventArgs e) => await ShowHarmonicAnalysisAsync();

    private async Task ShowHarmonicAnalysisAsync() {
        var vm = _vm;
        if (vm == null) return;
        var document = vm.Workspace.PrimaryDocument;
        if (document == null || !vm.Workspace.HasData) {
            vm.ShowStatus("请先打开录波文件，再进行谐波分析");
            return;
        }
        if (_harmonicBusy) return;
        _harmonicBusy = true;
        HarmonicAnalysisButton.IsEnabled = false;
        vm.ShowStatus("正在计算谐波有效值，请稍候…");
        try {
            bool primaryValues = vm.Workspace.ShowPrimaryValues;
            var report = await Task.Run(() => WaveformAnalysisService.AnalyzeHarmonics(document, primaryValues));
            if (!ReferenceEquals(vm, _vm)) return;
            if (report.Channels.Count == 0) {
                vm.ShowStatus("当前录波没有可分析的模拟量通道");
                return;
            }
            vm.ShowStatus($"谐波分析完成：{report.Channels.Count} 个模拟量通道、0–10 次谐波");
            var dialog = new WaveformHarmonicWindow(report);
            if (TopLevel.GetTopLevel(this) is Window owner) await dialog.ShowDialog(owner);
            else dialog.Show();
        } catch (Exception ex) {
            vm.ShowStatus($"谐波分析失败：{ex.Message}");
        } finally {
            _harmonicBusy = false;
            HarmonicAnalysisButton.IsEnabled = true;
            Plot.Focus();
        }
    }

    private void OnClosingResistorDetectClick(object? sender, RoutedEventArgs e) =>
        RunAutomaticDetection(WaveformEventKind.ClosingResistor);

    private void OnPhaseSelectionDetectClick(object? sender, RoutedEventArgs e) =>
        RunAutomaticDetection(WaveformEventKind.SelectedPhaseClosing);

    private void RunAutomaticDetection(WaveformEventKind kind) {
        var vm = _vm;
        if (vm == null) return;
        var workspace = vm.Workspace;
        var document = workspace.PrimaryDocument;
        if (document == null || !workspace.HasData) {
            vm.ShowStatus("请先打开录波文件，再使用自动检测");
            return;
        }
        WaveformEventDetectionReport report;
        try {
            report = WaveformAnalysisService.AnalyzeSwitchEvents(document, kind);
        } catch (Exception ex) {
            vm.ShowStatus($"自动检测失败：{ex.Message}");
            return;
        }
        _detectionReport = report;
        _detectionDocument = document;
        _alignedPhase = report.Best?.Phase;
        if (report.Best is { } best) {
            workspace.AlignCursorsToEvent(best.FirstSample, best.SecondSample);
            vm.ShowStatus(BuildAlignedMessage(report, best), autoClear: false);
        } else {
            vm.ShowStatus("自动检测未检出可对齐的有效事件，请检查通道与波形条件。", autoClear: false);
        }
        RebuildDetectionPanel(report);
        DetectionPanel.IsVisible = true;
        Plot.Focus();
    }

    private void OnAlignDetectedPhaseClick(object? sender, RoutedEventArgs e) {
        if (sender is not Button { Tag: string phase } || _detectionReport == null || _vm == null) return;
        var report = _detectionReport;
        var phaseEvent = report.Phases.FirstOrDefault(p => p.Detected && p.Phase == phase);
        if (phaseEvent == null) return;
        _alignedPhase = phase;
        _vm.Workspace.AlignCursorsToEvent(phaseEvent.FirstSample, phaseEvent.SecondSample);
        _vm.ShowStatus(BuildAlignedMessage(report, phaseEvent), autoClear: false);
        RebuildDetectionPanel(report);
        Plot.Focus();
    }

    private void OnCloseDetectionPanelClick(object? sender, RoutedEventArgs e) => HideDetectionPanel();

    private static string BuildAlignedMessage(WaveformEventDetectionReport report, WaveformPhaseEvent phase) =>
        $"已定位 {phase.PhaseLabel}：{report.FirstMarkerLabel} → {report.SecondMarkerLabel}，{phase.IntervalMs.ToString("0.00", CultureInfo.InvariantCulture)} ms；X0 / X1 已对齐。";

    private void HideDetectionPanel() {
        _detectionReport = null;
        _detectionDocument = null;
        _alignedPhase = null;
        if (DetectionPanel == null) return;
        DetectionPanel.IsVisible = false;
        DetectionRowsPanel.Children.Clear();
    }

    private void RebuildDetectionPanel(WaveformEventDetectionReport report) {
        DetectionTitle.Text = report.Title;
        var active = report.Phases.FirstOrDefault(p => p.Detected && p.Phase == _alignedPhase);
        DetectionSubtitle.Text = active != null
            ? BuildAlignedMessage(report, active)
            : report.HasDetection
                ? "检测到可对齐事件；选择对应相行的“对齐”，自动定位 X0 / X1。"
                : "未检出可对齐的事件，请检查通道与波形条件。";
        DetectionFootnote.Text = report.MethodText + " 手动拖拽游标后“已对齐”标记会自动解除。";
        DetectionRowsPanel.Children.Clear();
        foreach (var phase in report.Phases) DetectionRowsPanel.Children.Add(BuildDetectionRow(report, phase));
    }

    private Control BuildDetectionRow(WaveformEventDetectionReport report, WaveformPhaseEvent phase) {
        var row = new Border();
        row.Classes.Add("detectionRow");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var content = new StackPanel { Spacing = 2 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        header.Children.Add(new TextBlock { Text = phase.PhaseLabel, FontSize = 13, FontWeight = FontWeight.SemiBold });
        if (phase.Detected) {
            header.Children.Add(new TextBlock {
                Text = phase.IntervalMs.ToString("0.00", CultureInfo.InvariantCulture) + " ms",
                FontSize = 13,
                FontWeight = FontWeight.Medium,
            });
            if (_alignedPhase == phase.Phase) {
                var pill = new Border();
                pill.Classes.Add("alignedPill");
                var pillText = new TextBlock { Text = "已对齐" };
                pillText.Classes.Add("alignedPillText");
                pill.Child = pillText;
                header.Children.Add(pill);
            }
        } else {
            var status = new TextBlock { Text = "未检出" };
            status.Classes.Add("detectionSecondary");
            header.Children.Add(status);
        }
        content.Children.Add(header);
        string detail = phase.Detected
            ? report.Kind == WaveformEventKind.ClosingResistor
                ? $"电流通道：{phase.CurrentChannelName}"
                : $"{phase.ReferenceChannelName} → {phase.CurrentChannelName}"
            : phase.Reason;
        var detailText = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap };
        detailText.Classes.Add("detectionSecondary");
        content.Children.Add(detailText);
        grid.Children.Add(content);
        if (phase.Detected && _alignedPhase != phase.Phase) {
            var alignButton = new Button {
                Content = "对齐",
                Tag = phase.Phase,
                Height = 28,
                MinHeight = 28,
                MinWidth = 0,
                Padding = new Thickness(10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            alignButton.Classes.Add("tool");
            alignButton.Classes.Add("analysis");
            alignButton.Click += OnAlignDetectedPhaseClick;
            Grid.SetColumn(alignButton, 1);
            grid.Children.Add(alignButton);
        }
        row.Child = grid;
        return row;
    }

    private static string? LocalPath(IStorageItem? item) {
        if (item == null) return null;
        string? path = item.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) return path;
        try { return item.Path.LocalPath; } catch { return null; }
    }

    private async void OnOpenMenuClick(object? sender, RoutedEventArgs e) => await OpenPickerAsync();

    private async Task OpenPickerAsync() {
        var vm = _vm;
        if (vm == null) return;
        IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null) { vm.ShowStatus("当前窗口不支持文件选择"); return; }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "打开录波文件（COMTRADE .cfg）", AllowMultiple = true,
            FileTypeFilter = new[] {
                new FilePickerFileType("COMTRADE 录波配置文件 (*.cfg)") { Patterns = new[] { "*.cfg", "*.CFG" } },
                new FilePickerFileType("所有文件 (*.*)") { Patterns = new[] { "*" } },
            },
        });
        List<string> paths = files.Select(LocalPath).Where(p => p != null).Cast<string>().ToList();
        await vm.OpenFilesAsync(paths);
        Plot.Focus();
    }

    private void OnDragOver(object? sender, DragEventArgs e) {
        if (e.Data.Contains(DataFormats.Files)) { e.DragEffects = DragDropEffects.Copy; e.Handled = true; }
        else e.DragEffects = DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e) {
        var vm = _vm;
        if (vm == null) return;
        var files = e.Data.GetFiles();
        if (files == null) return;
        var paths = files.Select(LocalPath).Where(p => p != null).Cast<string>().ToList();
        e.Handled = true;
        if (paths.Count == 0) { vm.ShowStatus("拖入的内容不是可读取的本地录波文件"); return; }
        await vm.OpenFilesAsync(paths);
        Plot.Focus();
    }

    private void OnPageButtonClick(object? sender, RoutedEventArgs e) {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int pageIndex)) _vm?.SelectPage(pageIndex);
        Plot.Focus();
    }

    private void OnViewerCommandClick(object? sender, RoutedEventArgs e) {
        if (_vm == null) return;
        if (sender is Button { CommandParameter: string buttonCommand }) _vm.ExecuteViewerCommand(buttonCommand);
        else if (sender is MenuItem { CommandParameter: string menuCommand }) _vm.ExecuteViewerCommand(menuCommand);
        Plot.Focus();
    }

    private void OnRangeModeClick(object? sender, RoutedEventArgs e) {
        _vm?.ToggleRangeMode();
        Plot.Focus();
    }

    private void OnFilesTreeDoubleTapped(object? sender, TappedEventArgs e) {
        if (sender is TreeView { SelectedItem: WaveformTreeNode node } && node.Channel != null) {
            _vm?.AddChannelFromNode(node);
            e.Handled = true;
        }
    }

    private void OnFilesTreeKeyDown(object? sender, KeyEventArgs e) {
        if (e.Key == Key.Enter && sender is TreeView { SelectedItem: WaveformTreeNode node } && node.Channel != null) {
            _vm?.AddChannelFromNode(node);
            e.Handled = true;
        }
    }

    private void OnPagesTreeDoubleTapped(object? sender, TappedEventArgs e) {
        if (sender is not TreeView { SelectedItem: WaveformTreeNode node } || _vm == null) return;
        if (node.IsTraceReference) _vm.SelectTraceFromPageNode(node);
        else if (node.PageIndex >= 0) _vm.SelectPage(node.PageIndex);
        e.Handled = true;
    }

    private void OnPagesTreeKeyDown(object? sender, KeyEventArgs e) {
        if (e.Key != Key.Enter || sender is not TreeView { SelectedItem: WaveformTreeNode node } || _vm == null) return;
        if (node.IsTraceReference) _vm.SelectTraceFromPageNode(node);
        else if (node.PageIndex >= 0) _vm.SelectPage(node.PageIndex);
        e.Handled = true;
    }

    private async void OnPageSettingsClick(object? sender, RoutedEventArgs e) {
        var vm = _vm;
        if (vm == null) return;
        Window? owner = TopLevel.GetTopLevel(this) as Window;
        var dialog = new WaveformPageSettingsWindow(vm.Workspace);
        bool ok = owner != null ? await dialog.ShowDialog<bool>(owner) : await dialog.ShowDialog<bool>(new Window());
        if (ok && dialog.Result is { } result) {
            var ws = vm.Workspace;
            ws.SetBackground(result.Background.R, result.Background.G, result.Background.B);
            ws.SetColorMode(result.ColorMode);
            ws.SetValueDisplay(result.ValueDisplay);
            ws.SetTimeUnit(result.TimeUnit);
            ws.SetValueDecimals(result.Decimals);
            ws.SetTimeRelativeToCursor0(result.RelativeToCursor0);
            vm.ShowStatus("页面设置已应用");
        }
        Plot.Focus();
    }

    private async void OnChannelSettingsClick(object? sender, RoutedEventArgs e) {
        var vm = _vm;
        if (vm == null) return;
        if (!vm.Workspace.HasData) { vm.ShowStatus("请先打开录波文件"); return; }
        Window? owner = TopLevel.GetTopLevel(this) as Window;
        var dialog = new WaveformChannelSettingsWindow(vm.Workspace);
        bool ok = owner != null ? await dialog.ShowDialog<bool>(owner) : await dialog.ShowDialog<bool>(new Window());
        vm.RefreshAll();
        vm.ShowStatus(ok ? "通道设置已更新" : "已取消通道设置修改");
        Plot.Focus();
    }

    private async void OnSaveConfigClick(object? sender, RoutedEventArgs e) {
        var vm = _vm;
        if (vm == null) return;
        string? path = _configPath;
        if (string.IsNullOrWhiteSpace(path)) { await SaveConfigAsAsync(); return; }
        await vm.SaveConfigAsync(path);
    }

    private async void OnSaveConfigAsClick(object? sender, RoutedEventArgs e) => await SaveConfigAsAsync();

    private async Task SaveConfigAsAsync() {
        var vm = _vm;
        if (vm == null) return;
        IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null) { vm.ShowStatus("当前窗口不支持文件保存"); return; }
        string suggested = BaseName() + ".waveview.json";
        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = "保存波形查看器配置", SuggestedFileName = suggested, DefaultExtension = "json", ShowOverwritePrompt = true,
            FileTypeChoices = new[] { new FilePickerFileType("波形查看器配置 (*.json)") { Patterns = new[] { "*.json", "*.waveview.json" } } },
        });
        string? path = LocalPath(file);
        if (path == null) return;
        if (await vm.SaveConfigAsync(path)) _configPath = path;
    }

    private async void OnLoadConfigClick(object? sender, RoutedEventArgs e) {
        var vm = _vm;
        if (vm == null) return;
        IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null) { vm.ShowStatus("当前窗口不支持文件选择"); return; }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "打开波形查看器配置", AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("波形查看器配置 (*.json)") { Patterns = new[] { "*.json" } } },
        });
        string? path = files.Select(LocalPath).FirstOrDefault(p => p != null);
        if (path == null) return;
        if (await vm.LoadConfigAsync(path)) _configPath = path;
        Plot.Focus();
    }

    private async void OnSaveImageClick(object? sender, RoutedEventArgs e) {
        var vm = _vm;
        if (vm == null) return;
        if (!vm.Workspace.HasData) { vm.ShowStatus("请先打开录波文件再保存图片"); return; }
        IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null) { vm.ShowStatus("当前窗口不支持文件保存"); return; }
        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = "保存波形图片", SuggestedFileName = BaseName() + ".png", DefaultExtension = "png", ShowOverwritePrompt = true,
            FileTypeChoices = new[] { new FilePickerFileType("PNG 图片 (*.png)") { Patterns = new[] { "*.png" } } },
        });
        string? path = LocalPath(file);
        if (path == null) return;
        try { await Plot.SavePngAsync(path); vm.ShowStatus("图片已保存：" + path); }
        catch (Exception ex) { vm.ShowStatus("保存图片失败：" + ex.Message); }
    }

    private async void OnCopyImageClick(object? sender, RoutedEventArgs e) {
        var vm = _vm;
        if (vm == null) return;
        if (!vm.Workspace.HasData) { vm.ShowStatus("请先打开录波文件再复制图片"); return; }
        try {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard == null) { vm.ShowStatus("当前平台不支持剪贴板"); return; }
            byte[] png = Plot.CapturePng();
            using var stream = new MemoryStream(png);
            using var bitmap = new Bitmap(stream);
            await clipboard.SetBitmapAsync(bitmap);
            vm.ShowStatus("波形图片已复制到剪贴板");
        } catch (Exception ex) { vm.ShowStatus("复制图片失败：" + ex.Message); }
    }

    private string BaseName() {
        WaveformDocument? doc = _vm?.Workspace.PrimaryDocument;
        return doc == null ? "waveform" : Path.GetFileNameWithoutExtension(doc.FileName);
    }

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e) {
        var vm = _vm;
        if (vm == null || e.Handled) return;
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (ctrl && e.Key == Key.O) { e.Handled = true; _ = OpenPickerAsync(); return; }
        if (ctrl && e.Key == Key.D) { vm.ExecuteViewerCommand("Y+"); e.Handled = true; return; }
        if (ctrl && e.Key == Key.S) { vm.ExecuteViewerCommand("Y-"); e.Handled = true; return; }
        if (ctrl && e.Key == Key.A) { vm.ExecuteViewerCommand("Y0"); e.Handled = true; return; }
        switch (e.Key) {
            case Key.Home: vm.ExecuteViewerCommand("XFit"); e.Handled = true; break;
            case Key.End: vm.ExecuteViewerCommand("XExpand"); e.Handled = true; break;
            case Key.PageUp: vm.ExecuteViewerCommand("X-"); e.Handled = true; break;
            case Key.PageDown: vm.ExecuteViewerCommand("X+"); e.Handled = true; break;
            case Key.F2: vm.Workspace.SetCursor0(vm.Workspace.Cursor1); e.Handled = true; break;
            case Key.Delete: if (!FilesTree.IsFocused && !PagesTree.IsFocused && !CalculationTree.IsFocused) { vm.ExecuteViewerCommand("DeleteSelected"); e.Handled = true; } break;
        }
    }
}
