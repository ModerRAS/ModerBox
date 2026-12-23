using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ExcelDataReader;
using ModerBox.Thermal.Models;

namespace ModerBox.Thermal.Services;

/// <summary>
/// 旧项目 excel.rs get_excel_lines / write_to_excel 的移植。
/// 读取按 0 基列位（列 0 必须是数字且行宽 >= 22，遍历所有 sheet）；
/// 写出固定 24 列、不带表头、写前统一 Process（与旧 write_to_excel 相同）。
/// </summary>
public static class ThermalExcelService {
    private const int MissingThreshold = 22;

    public static IReadOnlyList<ThermalRecord> ReadRecords(string excelPath) {
        if (string.IsNullOrWhiteSpace(excelPath)) throw new ArgumentException("Excel 路径不能为空", nameof(excelPath));
        if (!File.Exists(excelPath)) throw new FileNotFoundException($"Excel 文件不存在: {excelPath}", excelPath);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        using var stream = File.Open(excelPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var records = new List<ThermalRecord>();

        do {
            while (reader.Read()) {
                var fieldCount = reader.FieldCount;
                if (fieldCount < MissingThreshold) continue;

                var values = new object?[fieldCount];
                for (var i = 0; i < fieldCount; i++) values[i] = reader.GetValue(i);

                if (!TryGetNumber(values[0], out var id)) continue;

                var deviceName = GetString(values[2]);
                records.Add(new ThermalRecord {
                    Id = id,
                    IntervalName = GetString(values[1]),
                    DeviceName = deviceName,
                    DeviceId = GetString(values[3]),
                    VoltageLevel = GetString(values[4]),
                    DetectionPointId = GetString(values[7]),
                    MeasurementImage = GetStringOrNull(values[10]) ?? ThermalFileNames.BuildDefaultMeasurementImage(deviceName),
                    Distance = GetNumberOrDefault(values[14]),
                    Thermal = GetNumberOrDefault(values[15]),
                    NormalCorrespondingPointTemperature = GetNumberOrDefault(values[16]),
                    TemperatureRise = GetNumberOrDefault(values[18]),
                    AmbientTemperature = GetNumberOrDefault(values[19]),
                    Emissivity = GetNumberOrDefault(values[20]),
                    LoadCurrent = GetNumberOrDefault(values[21]),
                });
            }
        } while (reader.NextResult());

        return records;
    }

    /// <summary>写出台账。默认与旧 write_to_excel 一致：每条先 Process 再写。</summary>
    public static void WriteRecords(string filePath, IEnumerable<ThermalRecord> records, bool applyProcessRules = true) {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(records);

        var rows = records.Select(r => applyProcessRules ? r.Process() : r.Clone()).ToList();

        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Sheet1");

        for (var i = 0; i < rows.Count; i++) {
            var row = i + 1;
            var r = rows[i];
            worksheet.Cell(row, 1).Value = r.Id;
            worksheet.Cell(row, 2).Value = r.IntervalName ?? string.Empty;
            worksheet.Cell(row, 3).Value = r.DeviceName ?? string.Empty;
            worksheet.Cell(row, 4).Value = r.DeviceId ?? string.Empty;
            worksheet.Cell(row, 5).Value = r.VoltageLevel ?? string.Empty;
            worksheet.Cell(row, 8).Value = r.DetectionPointId ?? string.Empty;
            worksheet.Cell(row, 10).Value = "整体";
            worksheet.Cell(row, 11).Value = r.MeasurementImage ?? string.Empty;
            worksheet.Cell(row, 15).Value = r.Distance;
            worksheet.Cell(row, 16).Value = r.Thermal;
            worksheet.Cell(row, 17).Value = r.NormalCorrespondingPointTemperature;
            worksheet.Cell(row, 19).Value = r.TemperatureRise;
            worksheet.Cell(row, 20).Value = r.AmbientTemperature;
            worksheet.Cell(row, 21).Value = r.Emissivity;
            worksheet.Cell(row, 22).Value = r.LoadCurrent;
            worksheet.Cell(row, 24).Value = "正常";
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        workbook.SaveAs(filePath);
    }

    private static bool TryGetNumber(object? value, out double number) {
        switch (value) {
            case double d: number = d; return true;
            case float f: number = f; return true;
            case decimal m: number = (double)m; return true;
            case int i: number = i; return true;
            case long l: number = l; return true;
            case short s: number = s; return true;
            case byte b: number = b; return true;
            default: number = 0; return false;
        }
    }

    private static double GetNumberOrDefault(object? value) =>
        TryGetNumber(value, out var number) ? number : ThermalRecord.MissingValue;

    private static string GetString(object? value) => value as string ?? string.Empty;

    private static string? GetStringOrNull(object? value) => value as string;
}
