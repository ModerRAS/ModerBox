using ModelContextProtocol.Server;
using ModerBox.Flir;
using ModerBox.Thermal.Models;
using ModerBox.Thermal.Services;
using System.ComponentModel;

namespace ModerBox.MCP.Tools;

/// <summary>旧项目 ITMPC 的全部台账工作流。温度来自 FLIR JPEG 元数据，不使用 OCR。</summary>
[McpServerToolType]
public static class ThermalTools {
    [McpServerTool, Description("红外测温台账转换：按 Excel 行配对源图片（自然数字排序），复制为 measurement_image 指定的文件名，读取 FLIR 元数据回填 thermal 并写出 表格数据.xlsx。byDeviceName=true 时使用二次转换规则（目标名为 sanitize(device_name)+.jpg，并回写 measurement_image）。")]
    public static ThermalToolResult ThermalConvert(
        [Description("台账 Excel 路径数组（可多个；单个元素里用分号分隔也可）")] string[] excelFiles,
        [Description("源图片文件夹（只读顶层 jpg/jpeg，按自然数字顺序）")] string imageFolder,
        [Description("输出文件夹")] string outputFolder,
        [Description("false=首次转换；true=二次转换（按设备名命名并回写 measurement_image）")] bool byDeviceName = false) =>
        Guard(() => {
            var records = ReadRecords(excelFiles, "台账 Excel");
            var images = ThermalFileNames.ListImages(imageFolder);
            if (records.Count != images.Count) throw new ThermalWorkflowException($"选择的文件数目不对应：Excel 有 {records.Count} 行，图片有 {images.Count} 张");
            if (images.Count == 0) throw new ThermalWorkflowException("源图片文件夹中没有 jpg/jpeg 图片");
            var result = byDeviceName
                ? ThermalWorkflowService.ConvertByDeviceName(records, images, outputFolder)
                : ThermalWorkflowService.Convert(records, images, outputFolder);
            return new ThermalToolResult {
                Success = true, OutputPath = result.OutputPath, RowCount = result.Records.Count,
                TemperatureSuccessCount = result.Records.Count - result.Failures.Count,
                TemperatureFailureCount = result.Failures.Count,
                Failures = result.Failures.Select(f => new ThermalFailureInfo { SourceImage = f.SourceImage, ErrorMessage = f.ErrorMessage }).ToList(),
            };
        });

    [McpServerTool, Description("按表格重命名：把源目录中 measurement_image 的图片复制为 sanitize(device_name)+.jpg，更新 measurement_image 并写出 表格数据.xlsx。")]
    public static ThermalToolResult ThermalRename(
        [Description("待重命名的台账 Excel 路径数组")] string[] excelFiles,
        [Description("源图片文件夹")] string sourceFolder,
        [Description("输出文件夹")] string outputFolder) =>
        Guard(() => {
            var records = ReadRecords(excelFiles, "待重命名 Excel");
            var updated = ThermalWorkflowService.RenameImages(records, sourceFolder, outputFolder);
            var outputPath = Path.Combine(outputFolder, ThermalFileNames.ResultWorkbookName);
            ThermalExcelService.WriteRecords(outputPath, updated);
            return new ThermalToolResult { Success = true, OutputPath = outputPath, RowCount = updated.Count };
        });

    [McpServerTool, Description("合并表格：源 Excel 建 device_id/device_name 索引；按目标 Excel 的行顺序先按 device_id 再按 device_name 取源行，Process 后写出。未命中的目标行只在结果里报告。")]
    public static ThermalToolResult ThermalMerge(
        [Description("源 Excel 路径数组")] string[] sourceFiles,
        [Description("目标 Excel 路径数组")] string[] targetFiles,
        [Description("输出 .xlsx 路径")] string outputPath) =>
        Guard(() => {
            var source = ReadRecords(sourceFiles, "源 Excel");
            var target = ReadRecords(targetFiles, "目标 Excel");
            var result = ThermalWorkflowService.Merge(source, target);
            ThermalExcelService.WriteRecords(outputPath, result.Records);
            return new ThermalToolResult {
                Success = true, OutputPath = outputPath, RowCount = result.Records.Count,
                UnmatchedCount = result.UnmatchedTargets.Count, UnmatchedDevices = DeviceNames(result.UnmatchedTargets),
            };
        });

    [McpServerTool, Description("重建表格：原始 Excel 提供身份字段（id/间隔/device_id/电压等级/检测点），待重建 Excel 按 device_name 提供 measurement_image 与测温字段，fix_missing_field 后逐行 Process 并写出。")]
    public static ThermalToolResult ThermalRebuild(
        [Description("原始 Excel 路径数组")] string[] sourceFiles,
        [Description("待重建 Excel 路径数组")] string[] rematchFiles,
        [Description("输出 .xlsx 路径")] string outputPath) =>
        Guard(() => {
            var source = ReadRecords(sourceFiles, "原始 Excel");
            var rematch = ReadRecords(rematchFiles, "待重建 Excel");
            var result = ThermalWorkflowService.Rebuild(source, rematch);
            ThermalExcelService.WriteRecords(outputPath, result.Matched);
            return new ThermalToolResult {
                Success = true, OutputPath = outputPath, RowCount = result.Matched.Count,
                UnmatchedCount = result.Unmatched.Count, UnmatchedDevices = DeviceNames(result.Unmatched),
            };
        });

    [McpServerTool, Description("重新修补：原始 PMS Excel 中 device_id 不在已有数据 Excel 里的行视为缺失；从完整数据 Excel（v1：fullFiles + fullImageFolder）或本地 data.json 库（v2：fromStore=true）按 device_id 找补丁，复制图片并写出 表格数据.xlsx，报告仍缺失的数据。")]
    public static ThermalToolResult ThermalRepatch(
        [Description("原始 PMS Excel 路径数组")] string[] sourceFiles,
        [Description("已有数据 Excel 路径数组（当前台账）")] string[] existingFiles,
        [Description("输出文件夹")] string outputFolder,
        [Description("v1：完整数据 Excel 路径数组；fromStore=true 时忽略")] string[]? fullFiles = null,
        [Description("v1：完整数据对应的图片目录；fromStore=true 时忽略")] string? fullImageFolder = null,
        [Description("true=从本地 data.json 库取完整数据（v2）")] bool fromStore = false,
        [Description("v2：data.json 路径；null 用默认 %LOCALAPPDATA%\\ModerBox\\Thermal\\data.json")] string? storePath = null) =>
        Guard(() => {
            var original = ReadRecords(sourceFiles, "原始 PMS Excel");
            var existing = ReadRecords(existingFiles, "已有数据 Excel");
            List<ThermalDataset> library;
            if (fromStore) {
                library = ThermalStore.Load(storePath).Datasets;
            } else {
                if (fullFiles is not { Length: > 0 } || string.IsNullOrWhiteSpace(fullImageFolder))
                    throw new ThermalWorkflowException("v1 修补需要 fullFiles 与 fullImageFolder；或设置 fromStore=true");
                library = [new ThermalDataset { ImagePath = fullImageFolder, Records = ReadRecords(fullFiles, "完整数据 Excel") }];
            }
            var plan = ThermalWorkflowService.Repatch(original, existing, library);
            var copied = ThermalWorkflowService.CopyRepatchImages(plan, outputFolder);
            var outputPath = Path.Combine(outputFolder, ThermalFileNames.ResultWorkbookName);
            ThermalExcelService.WriteRecords(outputPath, plan.Records);
            return new ThermalToolResult {
                Success = true, OutputPath = outputPath, RowCount = plan.Records.Count,
                PatchedCount = plan.Patches.Count, CopiedImageCount = copied,
                StillMissingCount = plan.StillMissing.Count, StillMissingDevices = DeviceNames(plan.StillMissing),
            };
        });

    [McpServerTool, Description("重算数据：对每条记录 Reprocess（thermal 有效就覆盖正常对应点温度；thermal 与 ambient 有效就覆盖温升），补距离/发射率/负荷电流默认值后另存到 outputPath。")]
    public static ThermalToolResult ThermalRecompute(
        [Description("待重算 Excel 路径数组")] string[] excelFiles,
        [Description("输出 .xlsx 路径")] string outputPath) =>
        Guard(() => {
            var records = ReadRecords(excelFiles, "待重算 Excel");
            var recomputed = ThermalWorkflowService.Recompute(records);
            ThermalExcelService.WriteRecords(outputPath, recomputed);
            return new ThermalToolResult { Success = true, OutputPath = outputPath, RowCount = recomputed.Count };
        });

    [McpServerTool, Description("比对新旧 Excel：按 device_id 找差集。新有旧无 → outputFolder/缺少数据.xlsx；旧有新无 → outputFolder/多余数据.xlsx。")]
    public static ThermalToolResult ThermalCompare(
        [Description("旧 Excel 路径数组")] string[] oldFiles,
        [Description("新 Excel 路径数组")] string[] newFiles,
        [Description("输出文件夹")] string outputFolder) =>
        Guard(() => {
            var oldRows = ReadRecords(oldFiles, "旧 Excel");
            var newRows = ReadRecords(newFiles, "新 Excel");
            var result = ThermalWorkflowService.Compare(oldRows, newRows);
            var missingPath = Path.Combine(outputFolder, "缺少数据.xlsx");
            var extraPath = Path.Combine(outputFolder, "多余数据.xlsx");
            ThermalExcelService.WriteRecords(missingPath, result.Missing);
            ThermalExcelService.WriteRecords(extraPath, result.Extra);
            return new ThermalToolResult {
                Success = true, MissingPath = missingPath, ExtraPath = extraPath,
                MissingCount = result.Missing.Count, ExtraCount = result.Extra.Count,
            };
        });

    [McpServerTool, Description("导入数据：把一组 Excel 行与一个图片目录（image_path）追加成一条 dataset 存入本地 data.json，供重新修补 v2 使用。只追加不去重。")]
    public static ThermalToolResult ThermalImport(
        [Description("要导入的 Excel 路径数组")] string[] excelFiles,
        [Description("图片目录（dataset.image_path）")] string imagePath,
        [Description("data.json 路径；null 用默认 %LOCALAPPDATA%\\ModerBox\\Thermal\\data.json")] string? storePath = null) =>
        Guard(() => {
            var records = ReadRecords(excelFiles, "要导入 Excel");
            ThermalStore.ImportData(imagePath, records, storePath);
            var effectivePath = storePath ?? ThermalStore.GetDefaultPath();
            return new ThermalToolResult {
                Success = true, StorePath = effectivePath, ImportedRows = records.Count,
                TotalDatasets = ThermalStore.Load(storePath).Datasets.Count,
            };
        });

    [McpServerTool, Description("查看一张 FLIR 辐射 JPG 的元数据测温结果（不写表）：尺寸、相机型号、测量点数、是否找到测量点、温度（°C）与来源（Spot / AreaMaximum / ImageMaximum）。")]
    public static ThermalToolResult ThermalProbe([Description("FLIR 辐射 JPEG 路径")] string imagePath) =>
        Guard(() => {
            var image = FlirThermalImage.Load(imagePath);
            var reading = image.ResolveReading();
            var hasSpot = image.TryGetSpotPixel(out var spotX, out var spotY);
            return new ThermalToolResult {
                Success = reading.Success, ErrorMessage = reading.ErrorMessage,
                Width = image.Width, Height = image.Height, CameraModel = image.CameraInfo.CameraModel,
                MeasurementCount = image.Measurements.Count, HasSpot = hasSpot,
                SpotX = hasSpot ? spotX : null, SpotY = hasSpot ? spotY : null,
                TemperatureCelsius = reading.Success ? reading.TemperatureCelsius : null,
                Source = reading.Source.ToString(),
            };
        });

    private static ThermalToolResult Guard(Func<ThermalToolResult> action) {
        try { return action(); }
        catch (Exception ex) { return new ThermalToolResult { Success = false, ErrorMessage = ex.Message }; }
    }

    private static string[] ExpandPaths(IEnumerable<string>? raw) =>
        (raw ?? [])
            .SelectMany(s => s.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(s => s.Trim().Trim('"'))
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static List<ThermalRecord> ReadRecords(IEnumerable<string>? rawPaths, string role) {
        var paths = ExpandPaths(rawPaths);
        if (paths.Length == 0) throw new ThermalWorkflowException($"{role}不能为空");
        var records = new List<ThermalRecord>();
        foreach (var path in paths) records.AddRange(ThermalExcelService.ReadRecords(path));
        return records;
    }

    private static List<string> DeviceNames(IEnumerable<ThermalRecord> rows) =>
        rows.Select(r => string.IsNullOrWhiteSpace(r.DeviceName) ? r.DeviceId : r.DeviceName).Take(100).ToList();
}

public sealed class ThermalToolResult {
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public string? OutputPath { get; set; }
    public int RowCount { get; set; }
    public int TemperatureSuccessCount { get; set; }
    public int TemperatureFailureCount { get; set; }
    public List<ThermalFailureInfo> Failures { get; set; } = [];
    public int UnmatchedCount { get; set; }
    public List<string> UnmatchedDevices { get; set; } = [];
    public int PatchedCount { get; set; }
    public int CopiedImageCount { get; set; }
    public int StillMissingCount { get; set; }
    public List<string> StillMissingDevices { get; set; } = [];
    public int MissingCount { get; set; }
    public int ExtraCount { get; set; }
    public string? MissingPath { get; set; }
    public string? ExtraPath { get; set; }
    public string? StorePath { get; set; }
    public int ImportedRows { get; set; }
    public int TotalDatasets { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? CameraModel { get; set; }
    public int? MeasurementCount { get; set; }
    public bool? HasSpot { get; set; }
    public int? SpotX { get; set; }
    public int? SpotY { get; set; }
    public double? TemperatureCelsius { get; set; }
    public string? Source { get; set; }
}

public sealed class ThermalFailureInfo {
    public string SourceImage { get; set; } = string.Empty;
    public string ErrorMessage { get; set; } = string.Empty;
}
