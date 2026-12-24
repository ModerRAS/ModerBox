using ClosedXML.Excel;
using ModerBox.Thermal.Models;
using ModerBox.Thermal.Services;
using NPOI.HSSF.UserModel;

namespace ModerBox.Thermal.Test;

[TestClass]
public sealed class ThermalExcelServiceTests {
    [TestMethod]
    public void WriteRecords_ThenReadRecords_RoundTripsAllFieldsAndFixedColumns() {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "台账.xlsx");
        var source = new ThermalRecord {
            Id = 7, IntervalName = "220kV某某线", DeviceName = "主变/1#", DeviceId = "D-007",
            VoltageLevel = "交流500kV", DetectionPointId = "P-3", MeasurementImage = "IMG_007.jpg",
            Thermal = 48.25, NormalCorrespondingPointTemperature = 40, Emissivity = 0.92,
            AmbientTemperature = 21.5, TemperatureRise = 26.75, Distance = 5.5, LoadCurrent = 133.3,
        };

        ThermalExcelService.WriteRecords(path, [source]);
        var rows = ThermalExcelService.ReadRecords(path);

        Assert.AreEqual(1, rows.Count);
        var row = rows[0];
        Assert.AreEqual(7d, row.Id);
        Assert.AreEqual(source.IntervalName, row.IntervalName);
        Assert.AreEqual(source.DeviceName, row.DeviceName);
        Assert.AreEqual(source.DeviceId, row.DeviceId);
        Assert.AreEqual(source.VoltageLevel, row.VoltageLevel);
        Assert.AreEqual(source.DetectionPointId, row.DetectionPointId);
        Assert.AreEqual(source.MeasurementImage, row.MeasurementImage);
        Assert.AreEqual(6d, row.Distance, "写出时 process_excel_data 会用电压等级覆写 distance");
        Assert.AreEqual(source.Thermal, row.Thermal);
        Assert.AreEqual(source.NormalCorrespondingPointTemperature, row.NormalCorrespondingPointTemperature);
        Assert.AreEqual(source.Emissivity, row.Emissivity);
        Assert.AreEqual(source.AmbientTemperature, row.AmbientTemperature);
        Assert.AreEqual(source.TemperatureRise, row.TemperatureRise);
        Assert.AreEqual(source.LoadCurrent, row.LoadCurrent);
    }

    [TestMethod]
    public void WriteRecords_Layout_IsFixed24ColumnsWithoutHeader() {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "out.xlsx");
        ThermalExcelService.WriteRecords(path, [TestRecords.Create()]);

        using var book = new XLWorkbook(path);
        var sheet = book.Worksheets.First();
        Assert.AreEqual(1, sheet.LastRowUsed()!.RowNumber());
        Assert.AreEqual(24, sheet.LastColumnUsed()!.ColumnNumber());
        Assert.AreEqual(1d, sheet.Cell(1, 1).GetDouble());
        Assert.AreEqual("间隔一", sheet.Cell(1, 2).GetString());
        Assert.AreEqual("设备A", sheet.Cell(1, 3).GetString());
        Assert.AreEqual("ID-1", sheet.Cell(1, 4).GetString());
        Assert.AreEqual("交流220kV", sheet.Cell(1, 5).GetString());
        Assert.AreEqual("点-01", sheet.Cell(1, 8).GetString());
        Assert.AreEqual("整体", sheet.Cell(1, 10).GetString());
        Assert.AreEqual("设备A.jpg", sheet.Cell(1, 11).GetString());
        Assert.AreEqual(3d, sheet.Cell(1, 15).GetDouble());
        Assert.AreEqual(42.5, sheet.Cell(1, 16).GetDouble());
        Assert.AreEqual(42.5, sheet.Cell(1, 17).GetDouble());
        Assert.AreEqual(22.5, sheet.Cell(1, 19).GetDouble());
        Assert.AreEqual(20d, sheet.Cell(1, 20).GetDouble());
        Assert.AreEqual(0.9, sheet.Cell(1, 21).GetDouble());
        Assert.AreEqual(0d, sheet.Cell(1, 22).GetDouble());
        Assert.AreEqual("正常", sheet.Cell(1, 24).GetString());
        Assert.IsTrue(sheet.Cell(1, 6).IsEmpty());
        Assert.IsTrue(sheet.Cell(1, 9).IsEmpty());
        Assert.IsTrue(sheet.Cell(1, 12).IsEmpty());
        Assert.IsTrue(sheet.Cell(1, 23).IsEmpty());
    }

    [TestMethod]
    public void WriteRecords_FalseSkipRules_WritesRawValues() {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "raw.xlsx");
        var record = TestRecords.Create();
        ThermalExcelService.WriteRecords(path, [record], applyProcessRules: false);
        using var book = new XLWorkbook(path);
        Assert.AreEqual(ThermalRecord.MissingValue, book.Worksheets.First().Cell(1, 15).GetDouble());
    }

    [TestMethod]
    public void ReadRecords_AllSheets_SkipsNonNumericIdAndShortRows_AndDerivesDefaultImageName() {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "multi.xlsx");
        using (var book = new XLWorkbook()) {
            var first = book.Worksheets.Add("S1");
            first.Cell(1, 1).Value = "序号"; // 非数字：跳过
            first.Cell(2, 1).Value = 11;
            first.Cell(2, 2).Value = "间隔";
            first.Cell(2, 3).Value = "设备/一";
            first.Cell(2, 4).Value = "ID-11";
            first.Cell(2, 5).Value = "交流1000kV";
            first.Cell(2, 8).Value = "P11";
            // 第 11 列不填：默认 measurement_image 使用 device_name 去掉 9 个非法字符
            first.Cell(2, 16).Value = 55.5;
            first.Cell(2, 19).Value = 25;
            first.Cell(2, 24).Value = "正常"; // 旧代码要求整行宽度 >= 22 列
            first.Cell(3, 1).Value = 12; // 只有两列：因字段数不足跳过
            first.Cell(3, 2).Value = "短行";

            var second = book.Worksheets.Add("S2");
            second.Cell(1, 1).Value = 21;
            second.Cell(1, 2).Value = "间隔二";
            second.Cell(1, 3).Value = "设备?二";
            second.Cell(1, 4).Value = "ID-21";
            second.Cell(1, 5).Value = "直流500kV";
            second.Cell(1, 11).Value = "custom.jpeg";
            second.Cell(1, 16).Value = "not-a-number"; // 非数字单元格按 -99999 哨兵处理
            second.Cell(1, 21).Value = 0.88;
            second.Cell(1, 24).Value = "正常";
            book.SaveAs(path);
        }

        var rows = ThermalExcelService.ReadRecords(path);

        // ExcelDataReader 的 FieldCount 与旧 calamine 的 row.len() 一样是整张表的列宽；
        // 因此只填了 id 的稀疏行也会被读入（其余字段用空串/哨兵），这里保留该旧行为并固定断言。
        Assert.AreEqual(3, rows.Count);
        var firstRow = rows[0];
        Assert.AreEqual(11d, firstRow.Id);
        Assert.AreEqual("设备/一", firstRow.DeviceName);
        Assert.AreEqual("设备一.jpg", firstRow.MeasurementImage);
        Assert.AreEqual(55.5, firstRow.Thermal);
        Assert.AreEqual(ThermalRecord.MissingValue, firstRow.NormalCorrespondingPointTemperature);
        Assert.AreEqual(25d, firstRow.TemperatureRise);
        var sparseRow = rows[1];
        Assert.AreEqual(12d, sparseRow.Id);
        Assert.AreEqual(string.Empty, sparseRow.DeviceName);
        Assert.AreEqual(".jpg", sparseRow.MeasurementImage);
        Assert.AreEqual(ThermalRecord.MissingValue, sparseRow.Thermal);
        var secondRow = rows[2];
        Assert.AreEqual(21d, secondRow.Id);
        Assert.AreEqual("custom.jpeg", secondRow.MeasurementImage);
        Assert.AreEqual(ThermalRecord.MissingValue, secondRow.Thermal);
        Assert.AreEqual(0.88, secondRow.Emissivity);
        Assert.AreEqual(ThermalRecord.MissingValue, secondRow.LoadCurrent);
    }

    [TestMethod]
    public void ReadRecords_LegacyXls_IsSupported() {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "legacy.xls");

        var workbook = new HSSFWorkbook();
        var sheet = workbook.CreateSheet("Sheet1");
        var row = sheet.CreateRow(0);
        row.CreateCell(0).SetCellValue(1d);
        row.CreateCell(1).SetCellValue("间隔");
        row.CreateCell(2).SetCellValue("老设备");
        row.CreateCell(3).SetCellValue("OLD-1");
        row.CreateCell(4).SetCellValue("交流220kV");
        row.CreateCell(10).SetCellValue("legacy.jpg");
        row.CreateCell(15).SetCellValue(31.5);
        row.CreateCell(23).SetCellValue("正常"); // 宽表：至少 22 列
        using (var fs = File.Create(path)) workbook.Write(fs);

        var rows = ThermalExcelService.ReadRecords(path);

        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual("老设备", rows[0].DeviceName);
        Assert.AreEqual("legacy.jpg", rows[0].MeasurementImage);
        Assert.AreEqual(31.5, rows[0].Thermal);
    }
}
