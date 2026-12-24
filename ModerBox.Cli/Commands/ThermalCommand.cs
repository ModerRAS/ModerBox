using System.CommandLine;
using System.CommandLine.Invocation;
using ModerBox.Cli.Infrastructure;
using ModerBox.Flir;
using ModerBox.Thermal.Models;
using ModerBox.Thermal.Services;

namespace ModerBox.Cli.Commands;

/// <summary>
/// 红外测温台账命令：旧项目 ITMPC 的全部工作流。
/// 温度由 FLIR JPEG 元数据计算（Spot → 该像素；Area → 区域最高温；无测量记录时整幅最大温度兜底），不使用 OCR。
/// </summary>
public static class ThermalCommand {
    public static Command Create() {
        var command = new Command("thermal", "红外测温台账（旧 ITMPC 功能；FLIR 元数据测温）");
        command.AddAlias("itmpc");
        command.AddCommand(CreateConvertCommand());
        command.AddCommand(CreateRenameCommand());
        command.AddCommand(CreateMergeCommand());
        command.AddCommand(CreateRebuildCommand());
        command.AddCommand(CreateRepatchCommand());
        command.AddCommand(CreateRecomputeCommand());
        command.AddCommand(CreateCompareCommand());
        command.AddCommand(CreateImportCommand());
        command.AddCommand(CreateProbeCommand());
        return command;
    }

    private static Option<string[]> ExcelListOption(string name, string description, string alias1, string? alias2 = null) {
        var option = new Option<string[]>(name, description) {
            IsRequired = true,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true,
        };
        option.AddAlias(alias1);
        if (alias2 is not null) option.AddAlias(alias2);
        return option;
    }

    private static Option<string> PathOption(string name, string description, string? alias = null, bool required = true) {
        var option = new Option<string>(name, description) { IsRequired = required };
        if (alias is not null) option.AddAlias(alias);
        return option;
    }

    private static Command CreateConvertCommand() {
        var excel = ExcelListOption("--excel", "台账 Excel（可多个路径/分号分隔）", "-e");
        var images = PathOption("--images", "源图片文件夹（按自然数字顺序配对）", "-i");
        var output = PathOption("--output", "输出文件夹", "-o");
        var byName = new Option<bool>(name: "--by-device-name", description: "使用二次转换规则：输出文件名为 sanitize(device_name)+.jpg，并回写 measurement_image", getDefaultValue: () => false);
        var command = new Command("convert", "转换：按 Excel 行配对图片，复制并回填 FLIR 温度，写 表格数据.xlsx");
        command.AddOption(excel); command.AddOption(images); command.AddOption(output); command.AddOption(byName);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var records = ReadRecords(context.ParseResult.GetValueForOption(excel), "台账 Excel");
                var imageFolder = context.ParseResult.GetValueForOption(images)!;
                var outputFolder = context.ParseResult.GetValueForOption(output)!;
                var useDeviceName = context.ParseResult.GetValueForOption(byName);
                var imagePaths = ThermalFileNames.ListImages(imageFolder);
                if (records.Count != imagePaths.Count) {
                    throw new ThermalWorkflowException($"选择的文件数目不对应：Excel 有 {records.Count} 行，图片有 {imagePaths.Count} 张");
                }
                if (imagePaths.Count == 0) throw new ThermalWorkflowException("源图片文件夹中没有 jpg/jpeg 图片");

                var result = useDeviceName
                    ? ThermalWorkflowService.ConvertByDeviceName(records, imagePaths, outputFolder)
                    : ThermalWorkflowService.Convert(records, imagePaths, outputFolder);
                var success = result.Records.Count - result.Failures.Count;
                if (GlobalJsonOption.IsJsonMode) {
                    JsonOutputWriter.Write(new {
                        success = true,
                        mode = useDeviceName ? "by-device-name" : "by-measurement-image",
                        outputPath = result.OutputPath,
                        total = result.Records.Count,
                        temperatureSuccess = success,
                        temperatureFailed = result.Failures.Count,
                        failures = result.Failures.Select(f => new { sourceImage = f.SourceImage, errorMessage = f.ErrorMessage }),
                    });
                } else {
                    StatusWriter.WriteLine($"{(useDeviceName ? "二次转换" : "转换")}完成: {result.OutputPath}，共 {result.Records.Count} 行，温度成功 {success}，失败 {result.Failures.Count}");
                    foreach (var f in result.Failures.Take(10)) StatusWriter.WriteLine($"  温度读取失败: {f.SourceImage} — {f.ErrorMessage}");
                }
                return ExitCodes.Success;
            });
        });
        return command;
    }

    private static Command CreateRenameCommand() {
        var excel = ExcelListOption("--excel", "待重命名的 Excel（可多个）", "-e");
        var source = PathOption("--source", "源图片文件夹", "-s");
        var output = PathOption("--output", "输出文件夹", "-o");
        var command = new Command("rename", "按表格重命名图片并更新 measurement_image，写 表格数据.xlsx");
        command.AddOption(excel); command.AddOption(source); command.AddOption(output);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var records = ReadRecords(context.ParseResult.GetValueForOption(excel), "待重命名 Excel");
                var sourceFolder = context.ParseResult.GetValueForOption(source)!;
                var outputFolder = context.ParseResult.GetValueForOption(output)!;
                var updated = ThermalWorkflowService.RenameImages(records, sourceFolder, outputFolder);
                var outputPath = Path.Combine(outputFolder, ThermalFileNames.ResultWorkbookName);
                ThermalExcelService.WriteRecords(outputPath, updated);
                if (GlobalJsonOption.IsJsonMode) JsonOutputWriter.Write(new { success = true, outputPath, rows = updated.Count });
                else StatusWriter.WriteLine($"重命名完成: 复制 {updated.Count} 张，输出 {outputPath}");
                return ExitCodes.Success;
            });
        });
        return command;
    }

    private static Command CreateMergeCommand() {
        var source = ExcelListOption("--source", "源 Excel（提供数据行）", "-s");
        var target = ExcelListOption("--target", "目标 Excel（决定输出哪些行）", "-t");
        var output = PathOption("--output", "输出 .xlsx 路径", "-o");
        var command = new Command("merge", "合并表格：按目标顺序先 device_id 后 device_name 取源行");
        command.AddOption(source); command.AddOption(target); command.AddOption(output);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var sourceRows = ReadRecords(context.ParseResult.GetValueForOption(source), "源 Excel");
                var targetRows = ReadRecords(context.ParseResult.GetValueForOption(target), "目标 Excel");
                var outputPath = context.ParseResult.GetValueForOption(output)!;
                var result = ThermalWorkflowService.Merge(sourceRows, targetRows);
                ThermalExcelService.WriteRecords(outputPath, result.Records);
                await WriteMergeLikeResultAsync(outputPath, result.Records.Count, result.UnmatchedTargets, "合并");
                return ExitCodes.Success;
            });
        });
        return command;
    }

    private static Command CreateRebuildCommand() {
        var source = ExcelListOption("--source", "原始 Excel（身份字段来源）", "-s");
        var rematch = ExcelListOption("--rematch", "待重建的 Excel（提供测温字段）", "-r");
        var output = PathOption("--output", "输出 .xlsx 路径", "-o");
        var command = new Command("rebuild", "重建表格：fix_missing_field + process_excel_data");
        command.AddOption(source); command.AddOption(rematch); command.AddOption(output);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var sourceRows = ReadRecords(context.ParseResult.GetValueForOption(source), "原始 Excel");
                var rematchRows = ReadRecords(context.ParseResult.GetValueForOption(rematch), "待重建 Excel");
                var outputPath = context.ParseResult.GetValueForOption(output)!;
                var result = ThermalWorkflowService.Rebuild(sourceRows, rematchRows);
                ThermalExcelService.WriteRecords(outputPath, result.Matched);
                await WriteMergeLikeResultAsync(outputPath, result.Matched.Count, result.Unmatched, "重建");
                return ExitCodes.Success;
            });
        });
        return command;
    }

    private static Command CreateRepatchCommand() {
        var source = ExcelListOption("--source", "原始 PMS Excel（完整待办清单）", "-s");
        var existing = ExcelListOption("--existing", "已有/缺失数据 Excel（当前台账）", "-x");
        var full = new Option<string[]>("--full", "完整数据 Excel（v1 使用，可多个）") { Arity = ArgumentArity.ZeroOrMore, AllowMultipleArgumentsPerToken = true };
        var fullImages = PathOption("--full-images", "完整数据对应的图片目录（v1 使用）", "-f", required: false);
        var output = PathOption("--output", "输出文件夹", "-o");
        var fromStore = new Option<bool>(name: "--from-store", description: "从本地 data.json 库取完整数据（v2）", getDefaultValue: () => false);
        var store = PathOption("--store", "本地 data.json 路径（默认 %LOCALAPPDATA%\\ModerBox\\Thermal\\data.json）", required: false);
        var command = new Command("repatch", "重新修补：按 device_id 补缺失行、复制补丁图片并写 表格数据.xlsx");
        command.AddOption(source); command.AddOption(existing); command.AddOption(full); command.AddOption(fullImages);
        command.AddOption(output); command.AddOption(fromStore); command.AddOption(store);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var original = ReadRecords(context.ParseResult.GetValueForOption(source), "原始 PMS Excel");
                var current = ReadRecords(context.ParseResult.GetValueForOption(existing), "已有数据 Excel");
                var outputFolder = context.ParseResult.GetValueForOption(output)!;
                var useStore = context.ParseResult.GetValueForOption(fromStore);
                var storePath = context.ParseResult.GetValueForOption(store);

                List<ThermalDataset> library;
                if (useStore) {
                    library = ThermalStore.Load(storePath).Datasets;
                } else {
                    var fullRows = ReadRecords(context.ParseResult.GetValueForOption(full) ?? [], "完整数据 Excel");
                    var fullFolder = context.ParseResult.GetValueForOption(fullImages);
                    if (string.IsNullOrWhiteSpace(fullFolder)) throw new ThermalWorkflowException("v1 修补必须提供 --full-images（完整图片目录），或改用 --from-store");
                    library = [new ThermalDataset { ImagePath = fullFolder, Records = fullRows }];
                }

                var plan = ThermalWorkflowService.Repatch(original, current, library);
                var copied = ThermalWorkflowService.CopyRepatchImages(plan, outputFolder);
                var outputPath = Path.Combine(outputFolder, ThermalFileNames.ResultWorkbookName);
                ThermalExcelService.WriteRecords(outputPath, plan.Records);
                var stillMissingNames = plan.StillMissing.Select(DisplayName).ToArray();
                if (GlobalJsonOption.IsJsonMode) {
                    JsonOutputWriter.Write(new {
                        success = true, outputPath, written = plan.Records.Count, copiedImages = copied,
                        patched = plan.Patches.Count, stillMissing = plan.StillMissing.Count, stillMissingDevices = stillMissingNames,
                        fromStore = useStore,
                    });
                } else {
                    StatusWriter.WriteLine($"修补完成: 写出 {plan.Records.Count} 行 → {outputPath}，复制补丁图片 {copied} 张，补丁 {plan.Patches.Count} 行");
                    if (plan.StillMissing.Count > 0) StatusWriter.WriteLine($"仍缺失 {plan.StillMissing.Count} 项: {string.Join("、", stillMissingNames.Take(20))}");
                }
                return ExitCodes.Success;
            });
        });
        return command;
    }

    private static Command CreateRecomputeCommand() {
        var excel = ExcelListOption("--excel", "待重算的 Excel（可多个）", "-e");
        var output = PathOption("--output", "输出 .xlsx 路径", "-o");
        var command = new Command("recompute", "重算数据：强制刷新正常对应点温度与温升后另存");
        command.AddOption(excel); command.AddOption(output);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var records = ReadRecords(context.ParseResult.GetValueForOption(excel), "待重算 Excel");
                var outputPath = context.ParseResult.GetValueForOption(output)!;
                var recomputed = ThermalWorkflowService.Recompute(records);
                ThermalExcelService.WriteRecords(outputPath, recomputed);
                if (GlobalJsonOption.IsJsonMode) JsonOutputWriter.Write(new { success = true, outputPath, written = recomputed.Count });
                else StatusWriter.WriteLine($"重算完成: 写出 {recomputed.Count} 行 → {outputPath}");
                return ExitCodes.Success;
            });
        });
        return command;
    }

    private static Command CreateCompareCommand() {
        var oldRows = ExcelListOption("--old", "旧 Excel（可多个）", "-o");
        var newRows = ExcelListOption("--new", "新 Excel（可多个）", "-n");
        var output = PathOption("--output", "输出文件夹（写 缺少数据.xlsx / 多余数据.xlsx）", "-d");
        var command = new Command("compare", "比对新旧数据：按 device_id 生成缺少/多余清单");
        command.AddOption(oldRows); command.AddOption(newRows); command.AddOption(output);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var oldData = ReadRecords(context.ParseResult.GetValueForOption(oldRows), "旧 Excel");
                var newData = ReadRecords(context.ParseResult.GetValueForOption(newRows), "新 Excel");
                var outputFolder = context.ParseResult.GetValueForOption(output)!;
                var result = ThermalWorkflowService.Compare(oldData, newData);
                var missingPath = Path.Combine(outputFolder, "缺少数据.xlsx");
                var extraPath = Path.Combine(outputFolder, "多余数据.xlsx");
                ThermalExcelService.WriteRecords(missingPath, result.Missing);
                ThermalExcelService.WriteRecords(extraPath, result.Extra);
                if (GlobalJsonOption.IsJsonMode) {
                    JsonOutputWriter.Write(new { success = true, missingPath, extraPath, missing = result.Missing.Count, extra = result.Extra.Count });
                } else {
                    StatusWriter.WriteLine($"比对完成: 缺少数据 {result.Missing.Count} 行 → {missingPath}；多余数据 {result.Extra.Count} 行 → {extraPath}");
                }
                return ExitCodes.Success;
            });
        });
        return command;
    }

    private static Command CreateImportCommand() {
        var excel = ExcelListOption("--excel", "要导入的 Excel（可多个）", "-e");
        var imagePath = PathOption("--image-path", "图片目录（dataset 的 image_path）", "-i");
        var store = PathOption("--store", "本地 data.json 路径（默认 %LOCALAPPDATA%\\ModerBox\\Thermal\\data.json）", required: false);
        var command = new Command("import", "导入数据：把 Excel 行 + 图片目录追加到本地 JSON 库");
        command.AddOption(excel); command.AddOption(imagePath); command.AddOption(store);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var records = ReadRecords(context.ParseResult.GetValueForOption(excel), "要导入 Excel");
                var folder = context.ParseResult.GetValueForOption(imagePath)!;
                var storePath = context.ParseResult.GetValueForOption(store);
                ThermalStore.ImportData(folder, records, storePath);
                var total = ThermalStore.Load(storePath).Datasets.Count;
                var effectivePath = storePath ?? ThermalStore.GetDefaultPath();
                if (GlobalJsonOption.IsJsonMode) JsonOutputWriter.Write(new { success = true, storePath = effectivePath, importedRows = records.Count, totalDatasets = total });
                else StatusWriter.WriteLine($"导入完成: 追加 {records.Count} 行 → {effectivePath}，本地库现有 {total} 条数据集");
                return ExitCodes.Success;
            });
        });
        return command;
    }

    private static Command CreateProbeCommand() {
        var image = PathOption("--image", "一张 FLIR 辐射 JPG", "-i");
        var command = new Command("probe", "查看一张图片的 FLIR 元数据测温结果（不写表）");
        command.AddOption(image);
        command.SetHandler(async (InvocationContext context) => {
            context.ExitCode = await GuardedAsync(async () => {
                var path = context.ParseResult.GetValueForOption(image)!;
                var img = await Task.Run(() => FlirThermalImage.Load(path));
                var reading = img.ResolveReading();
                var hasSpot = img.TryGetSpotPixel(out var spotX, out var spotY);
                var hasArea = img.TryGetAreaRectangle(out var areaX, out var areaY, out var areaWidth, out var areaHeight);
                if (GlobalJsonOption.IsJsonMode) {
                    JsonOutputWriter.Write(new {
                        success = reading.Success, width = img.Width, height = img.Height,
                        cameraModel = img.CameraInfo.CameraModel, measurementCount = img.Measurements.Count,
                        hasSpot, spotX = hasSpot ? spotX : (int?)null, spotY = hasSpot ? spotY : (int?)null,
                        hasArea, areaX = hasArea ? areaX : (int?)null, areaY = hasArea ? areaY : (int?)null,
                        areaWidth = hasArea ? areaWidth : (int?)null, areaHeight = hasArea ? areaHeight : (int?)null,
                        temperature = reading.Success ? reading.TemperatureCelsius : (double?)null,
                        source = reading.Source.ToString(), error = reading.ErrorMessage,
                    });
                } else if (reading.Success) {
                    var detail = hasSpot ? $"（Spot {spotX},{spotY}）" : hasArea ? $"（Area 最高：x={areaX}, y={areaY}, w={areaWidth}, h={areaHeight}）" : "（整幅最大）";
                    StatusWriter.WriteLine($"{path}: {img.Width}×{img.Height}，相机={img.CameraInfo.CameraModel}，温度={reading.TemperatureCelsius:F2}°C，来源={reading.Source}{detail}");
                } else {
                    StatusWriter.WriteLine($"{path}: 测温失败 — {reading.ErrorMessage}");
                }
                return reading.Success ? ExitCodes.Success : ExitCodes.Error;
            });
        });
        return command;
    }

    private static async Task WriteMergeLikeResultAsync(string outputPath, int written, IReadOnlyList<ThermalRecord> unmatched, string verb) {
        var names = unmatched.Select(DisplayName).ToArray();
        if (GlobalJsonOption.IsJsonMode) {
            JsonOutputWriter.Write(new { success = true, outputPath, written, unmatched = unmatched.Count, unmatchedDevices = names });
        } else {
            StatusWriter.WriteLine($"{verb}完成: 写出 {written} 行 → {outputPath}；未匹配 {unmatched.Count} 行");
            if (unmatched.Count > 0) StatusWriter.WriteLine($"  未匹配设备: {string.Join("、", names.Take(20))}");
        }
        await Task.CompletedTask;
    }

    private static string DisplayName(ThermalRecord record) =>
        string.IsNullOrWhiteSpace(record.DeviceName) ? record.DeviceId : record.DeviceName;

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
        foreach (var path in paths) {
            if (!File.Exists(path)) throw new FileNotFoundException($"{role}文件不存在: {path}", path);
            records.AddRange(ThermalExcelService.ReadRecords(path));
        }
        return records;
    }

    private static async Task<int> GuardedAsync(Func<Task<int>> action) {
        try {
            return await action();
        } catch (Exception ex) {
            if (GlobalJsonOption.IsJsonMode) JsonOutputWriter.Write(new { success = false, error = ex.Message });
            else StatusWriter.WriteLine($"错误: {ex.Message}");
            return ExitCodes.Error;
        }
    }
}
