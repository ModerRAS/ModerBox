using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using ModerBox.Thermal.Models;
using ModerBox.Thermal.Services;
using ReactiveUI;

namespace ModerBox.ViewModels;

public enum ThermalOperation {
    Convert,
    ConvertByDeviceName,
    RenameImages,
    Merge,
    Rebuild,
    RepatchFromExcel,
    RepatchFromStore,
    Recompute,
    Compare,
    ImportData,
}

public sealed class ThermalOperationOption {
    public ThermalOperation Value { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
}

/// <summary>“红外测温台账”页面：旧项目 ITMPC 全部工作表操作的统一入口（OCR 已换成 FLIR 元数据测温）。</summary>
public class ThermalLedgerViewModel : ViewModelBase {
    public IReadOnlyList<ThermalOperationOption> Operations { get; }

    public ReactiveCommand<Unit, Unit> SelectPrimaryExcels { get; }
    public ReactiveCommand<Unit, Unit> SelectSecondExcels { get; }
    public ReactiveCommand<Unit, Unit> SelectThirdExcels { get; }
    public ReactiveCommand<Unit, Unit> SelectSourceImages { get; }
    public ReactiveCommand<Unit, Unit> SelectFullImages { get; }
    public ReactiveCommand<Unit, Unit> SelectOutputFolder { get; }
    public ReactiveCommand<Unit, Unit> SelectOutputExcel { get; }
    public ReactiveCommand<Unit, Unit> Run { get; }

    private ThermalOperationOption _selectedOperation = null!;
    private string _primaryExcelText = string.Empty;
    private string _secondExcelText = string.Empty;
    private string _thirdExcelText = string.Empty;
    private string _sourceImageFolder = string.Empty;
    private string _fullImageFolder = string.Empty;
    private string _outputFolder = string.Empty;
    private string _outputExcelPath = string.Empty;
    private string _statusMessage = "就绪：选择操作、填写输入后点击执行。温度来自 FLIR 图片元数据（Spot 点 → Area 区域最高温 → 整幅最大温兜底），不使用 OCR。";
    private bool _isBusy;

    public ThermalLedgerViewModel() {
        Operations = new[] {
            new ThermalOperationOption { Value = ThermalOperation.Convert, DisplayName = "首次转换：Excel + 图片 → 测温台账", Description = "按自然数字顺序排列图片，与 Excel 行一一配对；复制为目标目录下 measurement_image 指定的文件名，读取 FLIR 温度回填 thermal，输出 表格数据.xlsx（写前按旧规则处理距离/发射率/温升等）。行数与图片数必须相等。" },
            new ThermalOperationOption { Value = ThermalOperation.ConvertByDeviceName, DisplayName = "二次转换：按设备名输出图片并回填台账", Description = "旧版“二次转换”的修正实现：图片按顺序复制为 sanitize(device_name)+“.jpg”，同时更新 measurement_image、回填温度并输出 表格数据.xlsx（旧版只复制、不写表的缺陷已修复）。" },
            new ThermalOperationOption { Value = ThermalOperation.RenameImages, DisplayName = "按表格重命名：复制图片 + 更新台账", Description = "把源目录中的 sanitize(measurement_image) 复制为目标目录中的 sanitize(device_name)+“.jpg”，并把新文件名写回台账，输出 表格数据.xlsx。只去掉 / \\ ? * 四个字符（旧规则）。" },
            new ThermalOperationOption { Value = ThermalOperation.Merge, DisplayName = "合并表格：按目标顺序取源数据", Description = "源 Excel 建 device_id 与 device_name 索引；遍历目标 Excel 每一行，先按 device_id 命中，找不到再按 device_name 命中，取源行（含 Process 默认值）写出。未命中的目标行只报告不输出。" },
            new ThermalOperationOption { Value = ThermalOperation.Rebuild, DisplayName = "重建表格：按设备名补字段并重算", Description = "原始 Excel 作为身份字段来源，待重建 Excel 提供 measurement_image 与测温字段，按 device_name 合并（fix_missing_field）后逐行 Process，写出到指定 .xlsx。" },
            new ThermalOperationOption { Value = ThermalOperation.RepatchFromExcel, DisplayName = "重新修补 v1：从完整 Excel + 图片目录补齐", Description = "原始 PMS Excel 中 device_id 不在“已有数据 Excel”里的行视为缺失；从“完整数据 Excel”按 device_id 找回，复制补丁图片（来自完整图片目录）并写出 表格数据.xlsx，报告仍缺失的数据。" },
            new ThermalOperationOption { Value = ThermalOperation.RepatchFromStore, DisplayName = "重新修补 v2：从本地数据 JSON 库补齐", Description = "与 v1 相同，但完整数据来自“导入数据”追加的本地库（%LOCALAPPDATA%\\ModerBox\\Thermal\\data.json，字段格式兼容旧 data.json）。" },
            new ThermalOperationOption { Value = ThermalOperation.Recompute, DisplayName = "重算数据：强制刷新正常点温度与温升", Description = "对选中 Excel 每行执行 Reprocess：只要 thermal 有效就覆盖正常对应点温度，只要 thermal 与 ambient 有效就覆盖温升；补距离/发射率/负荷电流默认值后另存为新的 .xlsx。" },
            new ThermalOperationOption { Value = ThermalOperation.Compare, DisplayName = "比对新旧数据：输出缺少/多余清单", Description = "按 device_id 比对：新 Excel 有而旧 Excel 没有的行写入输出目录的 缺少数据.xlsx；旧有而新无的行写入 多余数据.xlsx。" },
            new ThermalOperationOption { Value = ThermalOperation.ImportData, DisplayName = "导入数据：追加到本地 JSON 库", Description = "把“图片目录”与所选 Excel 的全部行追加为一条 dataset（image_path + excel_datas）保存到本地 data.json，供“重新修补 v2”使用。只追加不去重（与旧版一致）。" },
        };
        _selectedOperation = Operations[0];

        SelectPrimaryExcels = ReactiveCommand.CreateFromTask(SelectPrimaryExcelsAsync);
        SelectSecondExcels = ReactiveCommand.CreateFromTask(SelectSecondExcelsAsync);
        SelectThirdExcels = ReactiveCommand.CreateFromTask(SelectThirdExcelsAsync);
        SelectSourceImages = ReactiveCommand.CreateFromTask(async () => { var folder = await PickFolderAsync("选择图片文件夹"); if (folder is not null) SourceImageFolder = folder; });
        SelectFullImages = ReactiveCommand.CreateFromTask(async () => { var folder = await PickFolderAsync("选择完整图片目录"); if (folder is not null) FullImageFolder = folder; });
        SelectOutputFolder = ReactiveCommand.CreateFromTask(async () => { var folder = await PickFolderAsync("选择输出文件夹"); if (folder is not null) OutputFolder = folder; });
        SelectOutputExcel = ReactiveCommand.CreateFromTask(SelectOutputExcelAsync);
        Run = ReactiveCommand.CreateFromTask(RunAsync);
    }

    public ThermalOperationOption SelectedOperation {
        get => _selectedOperation;
        set {
            if (value is null || ReferenceEquals(value, _selectedOperation)) return;
            this.RaiseAndSetIfChanged(ref _selectedOperation, value);
            RaiseOperationDependentProperties();
        }
    }

    public string PrimaryExcelText { get => _primaryExcelText; set => this.RaiseAndSetIfChanged(ref _primaryExcelText, value); }
    public string SecondExcelText { get => _secondExcelText; set => this.RaiseAndSetIfChanged(ref _secondExcelText, value); }
    public string ThirdExcelText { get => _thirdExcelText; set => this.RaiseAndSetIfChanged(ref _thirdExcelText, value); }
    public string SourceImageFolder { get => _sourceImageFolder; set => this.RaiseAndSetIfChanged(ref _sourceImageFolder, value); }
    public string FullImageFolder { get => _fullImageFolder; set => this.RaiseAndSetIfChanged(ref _fullImageFolder, value); }
    public string OutputFolder { get => _outputFolder; set => this.RaiseAndSetIfChanged(ref _outputFolder, value); }
    public string OutputExcelPath { get => _outputExcelPath; set => this.RaiseAndSetIfChanged(ref _outputExcelPath, value); }
    public string StatusMessage { get => _statusMessage; set => this.RaiseAndSetIfChanged(ref _statusMessage, value); }

    public bool IsBusy {
        get => _isBusy;
        private set { this.RaiseAndSetIfChanged(ref _isBusy, value); this.RaisePropertyChanged(nameof(IsNotBusy)); }
    }

    public bool IsNotBusy => !IsBusy;

    public bool ShowSecondExcel => SelectedOperation.Value is ThermalOperation.Merge or ThermalOperation.Rebuild or ThermalOperation.RepatchFromExcel or ThermalOperation.RepatchFromStore or ThermalOperation.Compare;
    public bool ShowThirdExcel => SelectedOperation.Value == ThermalOperation.RepatchFromExcel;
    public bool ShowSourceImages => SelectedOperation.Value is ThermalOperation.Convert or ThermalOperation.ConvertByDeviceName or ThermalOperation.RenameImages or ThermalOperation.ImportData;
    public bool ShowFullImages => SelectedOperation.Value == ThermalOperation.RepatchFromExcel;
    public bool ShowOutputFolder => SelectedOperation.Value is ThermalOperation.Convert or ThermalOperation.ConvertByDeviceName or ThermalOperation.RenameImages or ThermalOperation.RepatchFromExcel or ThermalOperation.RepatchFromStore or ThermalOperation.Compare;
    public bool ShowOutputExcel => SelectedOperation.Value is ThermalOperation.Merge or ThermalOperation.Rebuild or ThermalOperation.Recompute;

    public string PrimaryExcelLabel => SelectedOperation.Value switch {
        ThermalOperation.Convert or ThermalOperation.ConvertByDeviceName => "待转换的台账 Excel（可多个，分号分隔）",
        ThermalOperation.RenameImages => "待重命名的台账 Excel（可多个）",
        ThermalOperation.Merge => "源 Excel（被取数的行，可多个）",
        ThermalOperation.Rebuild => "原始 Excel（设备身份字段来源）",
        ThermalOperation.RepatchFromExcel or ThermalOperation.RepatchFromStore => "原始 PMS Excel（完整待办清单）",
        ThermalOperation.Recompute => "待重算的 Excel（可多个）",
        ThermalOperation.Compare => "旧 Excel（可多个）",
        ThermalOperation.ImportData => "要导入的 Excel（可多个）",
        _ => "Excel 文件",
    };

    public string SecondExcelLabel => SelectedOperation.Value switch {
        ThermalOperation.Merge => "目标 Excel（决定输出哪些行，可多个）",
        ThermalOperation.Rebuild => "待重建的 Excel（提供测温字段）",
        _ => "已有/缺失数据 Excel（当前台账）",
    };

    public string ThirdExcelLabel => "完整数据 Excel（含缺失项）";
    public string SourceImagesLabel => SelectedOperation.Value == ThermalOperation.ImportData ? "图片目录（image_path）" : "源图片文件夹（按自然数字顺序读取 jpg/jpeg）";
    public string FullImagesLabel => "完整数据对应的图片文件夹";
    public string OutputFolderLabel => "输出文件夹";
    public string OutputExcelLabel => "输出 Excel 文件路径（.xlsx）";

    public string RunButtonText => SelectedOperation.Value switch {
        ThermalOperation.Convert => "开始转换",
        ThermalOperation.ConvertByDeviceName => "开始二次转换",
        ThermalOperation.RenameImages => "开始重命名",
        ThermalOperation.Merge => "合并表格",
        ThermalOperation.Rebuild => "重建表格",
        ThermalOperation.RepatchFromExcel => "用完整 Excel 修补",
        ThermalOperation.RepatchFromStore => "用本地数据修补",
        ThermalOperation.Recompute => "重算数据",
        ThermalOperation.Compare => "比对新旧数据",
        ThermalOperation.ImportData => "导入到本地库",
        _ => "执行",
    };

    private void RaiseOperationDependentProperties() {
        foreach (var name in new[] {
            nameof(ShowSecondExcel), nameof(ShowThirdExcel), nameof(ShowSourceImages), nameof(ShowFullImages),
            nameof(ShowOutputFolder), nameof(ShowOutputExcel), nameof(PrimaryExcelLabel), nameof(SecondExcelLabel),
            nameof(ThirdExcelLabel), nameof(SourceImagesLabel), nameof(FullImagesLabel), nameof(OutputFolderLabel),
            nameof(OutputExcelLabel), nameof(RunButtonText),
        }) this.RaisePropertyChanged(name);
    }

    private async Task RunAsync() {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = "正在执行，请稍候...";
        try {
            var operation = SelectedOperation.Value;
            StatusMessage = await Task.Run(() => Execute(operation));
        } catch (Exception ex) {
            StatusMessage = "失败：" + ex.Message;
        } finally {
            IsBusy = false;
        }
    }

    private string Execute(ThermalOperation operation) => operation switch {
        ThermalOperation.Convert => ExecuteConvert(byDeviceName: false),
        ThermalOperation.ConvertByDeviceName => ExecuteConvert(byDeviceName: true),
        ThermalOperation.RenameImages => ExecuteRename(),
        ThermalOperation.Merge => ExecuteMerge(),
        ThermalOperation.Rebuild => ExecuteRebuild(),
        ThermalOperation.RepatchFromExcel => ExecuteRepatch(useStore: false),
        ThermalOperation.RepatchFromStore => ExecuteRepatch(useStore: true),
        ThermalOperation.Recompute => ExecuteRecompute(),
        ThermalOperation.Compare => ExecuteCompare(),
        ThermalOperation.ImportData => ExecuteImport(),
        _ => throw new ThermalWorkflowException("不支持的操作"),
    };

    private string ExecuteConvert(bool byDeviceName) {
        var records = ReadRecords(PrimaryExcelText, "台账 Excel");
        var imageFolder = Require(SourceImageFolder, "源图片文件夹");
        var outputFolder = Require(OutputFolder, "输出文件夹");
        var images = ThermalFileNames.ListImages(imageFolder);
        if (records.Count != images.Count) {
            throw new ThermalWorkflowException($"选择的文件数目不对应：Excel 有 {records.Count} 行，图片有 {images.Count} 张");
        }
        if (images.Count == 0) throw new ThermalWorkflowException("源图片文件夹中没有 jpg/jpeg 图片");

        var result = byDeviceName
            ? ThermalWorkflowService.ConvertByDeviceName(records, images, outputFolder)
            : ThermalWorkflowService.Convert(records, images, outputFolder);

        var success = result.Records.Count - result.Failures.Count;
        var message = new StringBuilder($"{(byDeviceName ? "二次转换" : "转换")}完成：输出 {result.OutputPath}；共 {result.Records.Count} 行，温度读取成功 {success}，失败 {result.Failures.Count}。");
        if (result.Failures.Count > 0) {
            message.Append(" 失败示例：");
            message.Append(string.Join("；", result.Failures.Take(3).Select(f => $"{Path.GetFileName(f.SourceImage)}（{f.ErrorMessage}）")));
            if (result.Failures.Count > 3) message.Append(" 等");
        }
        return message.ToString();
    }

    private string ExecuteRename() {
        var records = ReadRecords(PrimaryExcelText, "待重命名的台账 Excel");
        var sourceFolder = Require(SourceImageFolder, "源图片文件夹");
        var outputFolder = Require(OutputFolder, "输出文件夹");
        var updated = ThermalWorkflowService.RenameImages(records, sourceFolder, outputFolder);
        var outputPath = Path.Combine(outputFolder, ThermalFileNames.ResultWorkbookName);
        ThermalExcelService.WriteRecords(outputPath, updated);
        return $"重命名完成：已复制 {updated.Count} 张图片并写入 {outputPath}";
    }

    private string ExecuteMerge() {
        var source = ReadRecords(PrimaryExcelText, "源 Excel");
        var target = ReadRecords(SecondExcelText, "目标 Excel");
        var outputPath = RequireOutputExcel();
        var result = ThermalWorkflowService.Merge(source, target);
        ThermalExcelService.WriteRecords(outputPath, result.Records);
        var message = $"合并完成：写出 {result.Records.Count} 行 → {outputPath}；目标 {target.Count} 行中未匹配 {result.UnmatchedTargets.Count} 行";
        if (result.UnmatchedTargets.Count > 0) message += $"（{FormatDevices(result.UnmatchedTargets)}）";
        return message + "。";
    }

    private string ExecuteRebuild() {
        var source = ReadRecords(PrimaryExcelText, "原始 Excel");
        var rematch = ReadRecords(SecondExcelText, "待重建的 Excel");
        var outputPath = RequireOutputExcel();
        var result = ThermalWorkflowService.Rebuild(source, rematch);
        ThermalExcelService.WriteRecords(outputPath, result.Matched);
        var message = $"重建完成：写出 {result.Matched.Count} 行 → {outputPath}；未匹配 {result.Unmatched.Count} 行";
        if (result.Unmatched.Count > 0) message += $"（{FormatDevices(result.Unmatched)}）";
        return message + "。";
    }

    private string ExecuteRepatch(bool useStore) {
        var original = ReadRecords(PrimaryExcelText, "原始 PMS Excel");
        var existing = ReadRecords(SecondExcelText, useStore ? "已有数据 Excel" : "缺失/已有数据 Excel");
        var outputFolder = Require(OutputFolder, "输出文件夹");

        List<ThermalDataset> library;
        string libraryInfo;
        if (useStore) {
            var store = ThermalStore.Load();
            library = store.Datasets;
            libraryInfo = $"本地库 {library.Count} 条数据集";
        } else {
            var full = ReadRecords(ThirdExcelText, "完整数据 Excel");
            var fullFolder = Require(FullImageFolder, "完整图片目录");
            library = [new ThermalDataset { ImagePath = fullFolder, Records = full }];
            libraryInfo = $"完整 Excel {full.Count} 行";
        }

        var plan = ThermalWorkflowService.Repatch(original, existing, library);
        var copied = ThermalWorkflowService.CopyRepatchImages(plan, outputFolder);
        var outputPath = Path.Combine(outputFolder, ThermalFileNames.ResultWorkbookName);
        ThermalExcelService.WriteRecords(outputPath, plan.Records);
        var message = $"修补完成（{libraryInfo}）：写出 {plan.Records.Count} 行 → {outputPath}，复制补丁图片 {copied} 张；仍缺失 {plan.StillMissing.Count} 行";
        if (plan.StillMissing.Count > 0) message += $"（{FormatDevices(plan.StillMissing)}）";
        return message + "。";
    }

    private string ExecuteRecompute() {
        var records = ReadRecords(PrimaryExcelText, "待重算的 Excel");
        var outputPath = RequireOutputExcel();
        var recomputed = ThermalWorkflowService.Recompute(records);
        ThermalExcelService.WriteRecords(outputPath, recomputed);
        return $"重算完成：写出 {recomputed.Count} 行 → {outputPath}";
    }

    private string ExecuteCompare() {
        var oldRows = ReadRecords(PrimaryExcelText, "旧 Excel");
        var newRows = ReadRecords(SecondExcelText, "新 Excel");
        var outputFolder = Require(OutputFolder, "输出文件夹");
        var result = ThermalWorkflowService.Compare(oldRows, newRows);
        var missingPath = Path.Combine(outputFolder, "缺少数据.xlsx");
        var extraPath = Path.Combine(outputFolder, "多余数据.xlsx");
        ThermalExcelService.WriteRecords(missingPath, result.Missing);
        ThermalExcelService.WriteRecords(extraPath, result.Extra);
        return $"比对完成：缺少数据 {result.Missing.Count} 行 → {missingPath}；多余数据 {result.Extra.Count} 行 → {extraPath}";
    }

    private string ExecuteImport() {
        var records = ReadRecords(PrimaryExcelText, "要导入的 Excel");
        var imageFolder = Require(SourceImageFolder, "图片目录");
        ThermalStore.ImportData(imageFolder, records);
        var total = ThermalStore.Load().Datasets.Count;
        return $"导入完成：已追加 {records.Count} 行、图片目录 {imageFolder}；本地库现有 {total} 条数据集，路径 {ThermalStore.GetDefaultPath()}";
    }

    private string RequireOutputExcel() {
        var path = Require(OutputExcelPath, "输出 Excel 文件路径");
        return path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? path : path + ".xlsx";
    }

    private static string Require(string? value, string label) {
        var trimmed = (value ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed)) throw new ThermalWorkflowException($"请先选择{label}");
        return trimmed;
    }

    private static List<string> SplitExcelPaths(string? text) =>
        (text ?? string.Empty)
            .Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim().Trim('"'))
            .Where(p => p.Length > 0)
            .ToList();

    private static List<ThermalRecord> ReadRecords(string? excelText, string label) {
        var paths = SplitExcelPaths(excelText);
        if (paths.Count == 0) throw new ThermalWorkflowException($"请先选择{label}");
        var records = new List<ThermalRecord>();
        foreach (var path in paths) {
            if (!File.Exists(path)) throw new ThermalWorkflowException($"{label}不存在：{path}");
            records.AddRange(ThermalExcelService.ReadRecords(path));
        }
        return records;
    }

    private static string FormatDevices(IEnumerable<ThermalRecord> rows) {
        var names = rows.Select(r => string.IsNullOrWhiteSpace(r.DeviceName) ? r.DeviceId : r.DeviceName).ToList();
        var preview = string.Join("、", names.Take(8));
        return names.Count > 8 ? $"{preview} 等 {names.Count} 个" : preview;
    }

    private static string JoinExcelPaths(IEnumerable<IStorageFile> files) =>
        string.Join("; ", files.Select(f => f.TryGetLocalPath() ?? f.Name).Where(p => !string.IsNullOrWhiteSpace(p)));

    private async Task SelectPrimaryExcelsAsync() { var files = await PickExcelFilesAsync(); if (files.Count > 0) PrimaryExcelText = JoinExcelPaths(files); }
    private async Task SelectSecondExcelsAsync() { var files = await PickExcelFilesAsync(); if (files.Count > 0) SecondExcelText = JoinExcelPaths(files); }
    private async Task SelectThirdExcelsAsync() { var files = await PickExcelFilesAsync(); if (files.Count > 0) ThirdExcelText = JoinExcelPaths(files); }

    private async Task SelectOutputExcelAsync() {
        var provider = GetStorageProvider();
        if (provider is null) return;
        var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = "保存为 Excel",
            DefaultExtension = "xlsx",
            SuggestedFileName = ThermalFileNames.ResultWorkbookName,
            FileTypeChoices = [new FilePickerFileType("Excel 工作簿") { Patterns = ["*.xlsx"] }],
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) OutputExcelPath = path;
    }

    private static async Task<IReadOnlyList<IStorageFile>> PickExcelFilesAsync() {
        var provider = GetStorageProvider();
        if (provider is null) return [];
        return await provider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "选择 Excel 文件（可多选）",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Excel 文件") { Patterns = ["*.xlsx", "*.xls"] }],
        });
    }

    private static async Task<string?> PickFolderAsync(string title) {
        var provider = GetStorageProvider();
        if (provider is null) return null;
        var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private static IStorageProvider? GetStorageProvider() {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            return desktop.MainWindow?.StorageProvider;
        }
        return null;
    }
}
