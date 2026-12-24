using System.Text.Json;
using System.Text.Json.Serialization;
using ModerBox.Flir;
using ModerBox.Thermal.Models;

namespace ModerBox.Thermal.Services;

/// <summary>移植时保留的“业务失败”异常（如行数与图片数不相等）。</summary>
public sealed class ThermalWorkflowException : Exception {
    public ThermalWorkflowException(string message) : base(message) { }
}

public delegate ThermalReading ThermalReadingProvider(string imagePath);

public sealed record ThermalMergeResult(IReadOnlyList<ThermalRecord> Records, IReadOnlyList<ThermalRecord> UnmatchedTargets);

public sealed record ThermalFixMissingFieldResult(IReadOnlyList<ThermalRecord> Matched, IReadOnlyList<ThermalRecord> Unmatched);

public sealed record ThermalRepatchPatch(ThermalRecord Record, string ImagePath);

public sealed record ThermalRepatchResult(IReadOnlyList<ThermalRecord> Records, IReadOnlyList<ThermalRecord> StillMissing, IReadOnlyList<ThermalRepatchPatch> Patches);

public sealed record ThermalCompareResult(IReadOnlyList<ThermalRecord> Missing, IReadOnlyList<ThermalRecord> Extra);

public sealed record ThermalRenameReference(string DeviceName, bool IsSame, string SourceImageName, string TargetImageName);

public sealed record ThermalTemperatureFailure(string SourceImage, string ErrorMessage);

public sealed record ThermalConversionResult(IReadOnlyList<ThermalRecord> Records, IReadOnlyList<ThermalTemperatureFailure> Failures, string OutputPath);

/// <summary>
/// 旧项目各页面业务逻辑的纯服务移植。返回值均为“写表前应得到的数据”（已按旧 UI 行为执行 Process，
/// 其中 FixMissingFields 是中间步骤，保持旧函数原样不 Process）。
/// </summary>
public static class ThermalWorkflowService {
    /// <summary>合并：按目标行遍历，先按 device_id 找源行，找不到再按 device_name 找（都取源里最后出现的同键行）。</summary>
    public static ThermalMergeResult Merge(IEnumerable<ThermalRecord> source, IEnumerable<ThermalRecord> target) {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        var sourceById = new Dictionary<string, ThermalRecord>(StringComparer.Ordinal);
        var sourceByName = new Dictionary<string, ThermalRecord>(StringComparer.Ordinal);
        foreach (var s in source) {
            sourceById[s.DeviceId] = s;
            sourceByName[s.DeviceName] = s;
        }

        var records = new List<ThermalRecord>();
        var unmatched = new List<ThermalRecord>();
        foreach (var t in target) {
            if (sourceById.TryGetValue(t.DeviceId, out var byId)) {
                records.Add(byId.Clone());
            } else if (sourceByName.TryGetValue(t.DeviceName, out var byName)) {
                records.Add(byName.Clone());
            } else {
                unmatched.Add(t.Clone());
            }
        }

        return new ThermalMergeResult(records.Select(r => r.Process()).ToList(), unmatched);
    }

    /// <summary>
    /// fix_missing_field：source 按 device_name 建表（后出现覆盖先出现）；
    /// 对 missingFieldData 的每一行，取出 source 的身份字段 + missing 行的测温字段。
    /// 未命中的 missing 行原样返回。此方法（与旧函数一致）不 Process。
    /// </summary>
    public static ThermalFixMissingFieldResult FixMissingFields(IEnumerable<ThermalRecord> source, IEnumerable<ThermalRecord> missingFieldData) {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(missingFieldData);

        var sourceByName = new Dictionary<string, ThermalRecord>(StringComparer.Ordinal);
        foreach (var s in source) sourceByName[s.DeviceName] = s;

        var matched = new List<ThermalRecord>();
        var unmatched = new List<ThermalRecord>();
        foreach (var r in missingFieldData) {
            if (!sourceByName.TryGetValue(r.DeviceName, out var s)) {
                unmatched.Add(r.Clone());
                continue;
            }

            matched.Add(new ThermalRecord {
                Id = s.Id,
                IntervalName = s.IntervalName,
                DeviceName = s.DeviceName,
                DeviceId = s.DeviceId,
                VoltageLevel = s.VoltageLevel,
                DetectionPointId = s.DetectionPointId,
                MeasurementImage = r.MeasurementImage,
                Thermal = r.Thermal,
                NormalCorrespondingPointTemperature = r.NormalCorrespondingPointTemperature,
                Emissivity = r.Emissivity,
                AmbientTemperature = r.AmbientTemperature,
                TemperatureRise = r.TemperatureRise,
                Distance = r.Distance,
                LoadCurrent = r.LoadCurrent,
            });
        }

        return new ThermalFixMissingFieldResult(matched, unmatched);
    }

    /// <summary>重建：先 FixMissingFields 再逐条 Process（旧 rebuild 页面）。</summary>
    public static ThermalFixMissingFieldResult Rebuild(IEnumerable<ThermalRecord> source, IEnumerable<ThermalRecord> rematch) {
        var fixedData = FixMissingFields(source, rematch);
        return new ThermalFixMissingFieldResult(fixedData.Matched.Select(r => r.Process()).ToList(), fixedData.Unmatched);
    }

    /// <summary>
    /// 重新修补（v1/v2 共用）：original 中 device_id 不在 existing 里的视为缺失；
    /// 在 library 中按 dataset 顺序、dataset 内按记录顺序找第一个同 device_id 的记录作为补丁。
    /// 输出 = existing 的行 + 补丁行（顺序与旧页面相同，不重排）。
    /// </summary>
    public static ThermalRepatchResult Repatch(IEnumerable<ThermalRecord> original, IEnumerable<ThermalRecord> existing, IEnumerable<ThermalDataset> library) {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(library);

        var existingList = existing.ToList();
        var existingIds = new HashSet<string>(existingList.Select(r => r.DeviceId), StringComparer.Ordinal);
        var missing = original.Where(r => !existingIds.Contains(r.DeviceId)).ToList();

        var patches = new List<ThermalRepatchPatch>();
        var stillMissing = new List<ThermalRecord>();
        foreach (var m in missing) {
            ThermalRepatchPatch? found = null;
            foreach (var data in library) {
                var record = data.Records.FirstOrDefault(e => string.Equals(e.DeviceId, m.DeviceId, StringComparison.Ordinal));
                if (record is not null) {
                    found = new ThermalRepatchPatch(record, data.ImagePath);
                    break;
                }
            }

            if (found is null) stillMissing.Add(m.Clone());
            else patches.Add(found);
        }

        var records = existingList.Select(r => r.Clone()).ToList();
        records.AddRange(patches.Select(p => p.Record.Clone()));

        return new ThermalRepatchResult(records.Select(r => r.Process()).ToList(), stillMissing, patches);
    }

    /// <summary>把补丁行的图片从 dataset.image_path/measurement_image 复制到 targetFolder/measurement_image。</summary>
    public static int CopyRepatchImages(ThermalRepatchResult result, string targetFolder) {
        ArgumentNullException.ThrowIfNull(result);
        if (string.IsNullOrWhiteSpace(targetFolder)) throw new ArgumentException("目标目录不能为空", nameof(targetFolder));
        Directory.CreateDirectory(targetFolder);

        foreach (var patch in result.Patches) {
            var source = Path.Combine(patch.ImagePath, patch.Record.MeasurementImage);
            var destination = Path.Combine(targetFolder, patch.Record.MeasurementImage);
            if (!File.Exists(source)) throw new FileNotFoundException($"补丁图片不存在: {source}", source);
            File.Copy(source, destination, overwrite: true);
        }

        return result.Patches.Count;
    }

    /// <summary>重算数据：逐条 Reprocess。</summary>
    public static IReadOnlyList<ThermalRecord> Recompute(IEnumerable<ThermalRecord> records) =>
        records.Select(r => r.Reprocess()).ToList();

    /// <summary>
    /// 比对新旧：Missing = New 中有而 Old 中没有的 device_id（写“缺少数据.xlsx”）；
    /// Extra = Old 中有而 New 中没有的（写“多余数据.xlsx”）。按各自来源顺序。
    /// </summary>
    public static ThermalCompareResult Compare(IEnumerable<ThermalRecord> oldData, IEnumerable<ThermalRecord> newData) {
        ArgumentNullException.ThrowIfNull(oldData);
        ArgumentNullException.ThrowIfNull(newData);
        var oldList = oldData.ToList();
        var newList = newData.ToList();
        var oldIds = new HashSet<string>(oldList.Select(r => r.DeviceId), StringComparer.Ordinal);
        var newIds = new HashSet<string>(newList.Select(r => r.DeviceId), StringComparer.Ordinal);

        var missing = newList.Where(r => !oldIds.Contains(r.DeviceId)).Select(r => r.Clone()).Select(r => r.Process()).ToList();
        var extra = oldList.Where(r => !newIds.Contains(r.DeviceId)).Select(r => r.Clone()).Select(r => r.Process()).ToList();
        return new ThermalCompareResult(missing, extra);
    }

    public static IReadOnlyList<ThermalRenameReference> GetRenameReferences(IEnumerable<ThermalRecord> records) =>
        records.Select(r => {
            var source = ThermalFileNames.SanitizeRename(r.MeasurementImage);
            var target = ThermalFileNames.BuildRenameTarget(r.DeviceName);
            return new ThermalRenameReference(r.DeviceName, string.Equals(source, target, StringComparison.Ordinal), source, target);
        }).ToList();

    /// <summary>按表格重命名后的行：measurement_image 改为 sanitize(device_name)+“.jpg”。</summary>
    public static IReadOnlyList<ThermalRecord> ApplyRenameToRecords(IEnumerable<ThermalRecord> records) =>
        records.Select(r => { var clone = r.Clone(); clone.MeasurementImage = ThermalFileNames.BuildRenameTarget(clone.DeviceName); return clone; }).ToList();

    /// <summary>按表格重命名：复制 sourceFolder/source -> targetFolder/target，并返回 measurement_image 已更新的行。</summary>
    public static IReadOnlyList<ThermalRecord> RenameImages(IEnumerable<ThermalRecord> records, string sourceFolder, string targetFolder) {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(sourceFolder)) throw new ArgumentException("源目录不能为空", nameof(sourceFolder));
        if (string.IsNullOrWhiteSpace(targetFolder)) throw new ArgumentException("目标目录不能为空", nameof(targetFolder));
        Directory.CreateDirectory(targetFolder);

        var list = records.ToList();
        foreach (var reference in GetRenameReferences(list)) {
            var source = Path.GetFullPath(Path.Combine(sourceFolder, reference.SourceImageName));
            var destination = Path.GetFullPath(Path.Combine(targetFolder, reference.TargetImageName));
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) continue;
            if (!File.Exists(source)) throw new FileNotFoundException($"源图片不存在: {source}", source);
            File.Copy(source, destination, overwrite: true);
        }

        return ApplyRenameToRecords(list);
    }

    /// <summary>
    /// 首次转换：按照片顺序（调用方传入已排序列表）与台账行一一配对；
    /// 复制为 targetFolder/{measurement_image}，用 temperatureReader 读源图温度回填 thermal，
    /// 然后 Process 并写 targetFolder/表格数据.xlsx。行数与图片数不等时抛 ThermalWorkflowException。
    /// </summary>
    public static ThermalConversionResult Convert(
        IEnumerable<ThermalRecord> records,
        IReadOnlyList<string> sourceImages,
        string targetFolder,
        ThermalReadingProvider? temperatureReader = null) {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(sourceImages);
        if (string.IsNullOrWhiteSpace(targetFolder)) throw new ArgumentException("目标目录不能为空", nameof(targetFolder));
        var list = records.Select(r => r.Clone()).ToList();
        if (list.Count != sourceImages.Count) throw new ThermalWorkflowException("选择的文件数目不对应");

        Directory.CreateDirectory(targetFolder);
        for (var i = 0; i < list.Count; i++) {
            if (string.IsNullOrWhiteSpace(list[i].MeasurementImage)) throw new ThermalWorkflowException($"第 {i + 1} 行缺少测温图片文件名");
            if (!File.Exists(sourceImages[i])) throw new FileNotFoundException($"源图片不存在: {sourceImages[i]}", sourceImages[i]);
            File.Copy(sourceImages[i], Path.Combine(targetFolder, list[i].MeasurementImage), overwrite: true);
        }

        var failures = ApplyTemperatures(list, sourceImages, temperatureReader);
        var processed = list.Select(r => r.Process()).ToList();
        var outputPath = Path.Combine(targetFolder, ThermalFileNames.ResultWorkbookName);
        ThermalExcelService.WriteRecords(outputPath, processed, applyProcessRules: false);
        return new ThermalConversionResult(processed, failures, outputPath);
    }

    /// <summary>
    /// 二次转换（旧 convertTwo 的修正实现）：同样按顺序配对，但目标名固定为 sanitize(device_name)+“.jpg”；
    /// 回写 measurement_image 为新文件名、回填温度并写表。
    /// </summary>
    public static ThermalConversionResult ConvertByDeviceName(
        IEnumerable<ThermalRecord> records,
        IReadOnlyList<string> sourceImages,
        string targetFolder,
        ThermalReadingProvider? temperatureReader = null) {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(sourceImages);
        if (string.IsNullOrWhiteSpace(targetFolder)) throw new ArgumentException("目标目录不能为空", nameof(targetFolder));
        var list = records.Select(r => r.Clone()).ToList();
        if (list.Count != sourceImages.Count) throw new ThermalWorkflowException("选择的文件数目不对应");

        Directory.CreateDirectory(targetFolder);
        for (var i = 0; i < list.Count; i++) {
            if (!File.Exists(sourceImages[i])) throw new FileNotFoundException($"源图片不存在: {sourceImages[i]}", sourceImages[i]);
            var targetName = ThermalFileNames.BuildRenameTarget(list[i].DeviceName);
            if (targetName == ".jpg") throw new ThermalWorkflowException($"第 {i + 1} 行缺少设备名称");
            list[i].MeasurementImage = targetName;
            File.Copy(sourceImages[i], Path.Combine(targetFolder, targetName), overwrite: true);
        }

        var failures = ApplyTemperatures(list, sourceImages, temperatureReader);
        var processed = list.Select(r => r.Process()).ToList();
        var outputPath = Path.Combine(targetFolder, ThermalFileNames.ResultWorkbookName);
        ThermalExcelService.WriteRecords(outputPath, processed, applyProcessRules: false);
        return new ThermalConversionResult(processed, failures, outputPath);
    }

    private static List<ThermalTemperatureFailure> ApplyTemperatures(List<ThermalRecord> records, IReadOnlyList<string> sourceImages, ThermalReadingProvider? temperatureReader) {
        temperatureReader ??= ReadFlirTemperature;
        var failures = new List<ThermalTemperatureFailure>();
        for (var i = 0; i < records.Count; i++) {
            try {
                var reading = temperatureReader(sourceImages[i]);
                if (reading.Success && !double.IsNaN(reading.TemperatureCelsius) && !double.IsInfinity(reading.TemperatureCelsius)) {
                    records[i].Thermal = Math.Round(reading.TemperatureCelsius, 2, MidpointRounding.AwayFromZero);
                } else {
                    failures.Add(new ThermalTemperatureFailure(sourceImages[i], reading.ErrorMessage ?? "未识别到温度"));
                }
            } catch (Exception ex) {
                failures.Add(new ThermalTemperatureFailure(sourceImages[i], ex.Message));
            }
        }
        return failures;
    }

    private static ThermalReading ReadFlirTemperature(string imagePath) {
        var reading = FlirThermalImage.TryReadTemperature(imagePath);
        if (!reading.Success) return ThermalReading.Failed(reading.ErrorMessage ?? "FLIR 测温失败");
        var source = reading.Source switch {
            FlirTemperatureSource.Spot => ThermalReadingSource.Spot,
            FlirTemperatureSource.AreaMaximum => ThermalReadingSource.AreaMaximum,
            FlirTemperatureSource.ImageMaximum => ThermalReadingSource.ImageMaximum,
            _ => ThermalReadingSource.None,
        };
        return new ThermalReading(true, reading.TemperatureCelsius, source, reading.ErrorMessage);
    }
}
