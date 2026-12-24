using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("StageOne")]
public sealed class StageOneTests
{
    private static string DeviceAttrSignature(XElement e) =>
        string.Join("|", e.Attributes().Select(a => a.Name.LocalName + "=" + a.Value));

    private static RouteDevice[] DevicesOf(RoutingListDocument doc, int station = 0, int task = 0, int unit = 0) =>
        doc.Substations[station].Subtasks[task].Units[unit].Devices.ToArray();

    private static RouteGenerationResult CheckFailure(RouteGenerationResult r, string context)
    {
        Assert.IsFalse(r.Success, context + ": expected failure");
        Assert.IsNull(r.RouteXmlPath, context + ": RouteXmlPath must be null on failure");
        Assert.IsFalse(string.IsNullOrWhiteSpace(r.ErrorMessage), context + ": ErrorMessage must be non-empty Chinese reason");
        Assert.IsTrue(r.Messages.Any(m => m.Level == ConversionLogLevel.Error), context + ": Messages must include Error");
        return r;
    }

    [TestMethod]
    public void GenerateRouteXml_HssfNestedZip_ProducesExactV11XmlDirsBackupAndResult()
    {
        using var tmp = TempDirectory.Create("stage1-main");
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "变电站A", "2026-12-23", "SUB-A01", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row(
                (PlanCols.A, "1"), (PlanCols.B, "单元1"), (PlanCols.C, " 设备A "), (PlanCols.D, " DEV-01 "), (PlanCols.E, "110kV"),
                (PlanCols.F, "巡检任务"), (PlanCols.G, "G7"), (PlanCols.H, " MP-01 "), (PlanCols.I, "std7"), (PlanCols.J, " 母排 "),
                (PlanCols.K, " n7.jpg "), (PlanCols.L, "L7"), (PlanCols.M, "M7"), (PlanCols.N, " a7.jpg "), (PlanCols.O, "O7"), (PlanCols.P, "P7"),
                (PlanCols.Q, "Q7"), (PlanCols.R, "R7"), (PlanCols.S, "S7"), (PlanCols.T, "T7"), (PlanCols.U, "U7"), (PlanCols.V, "V7"),
                (PlanCols.W, "W7"), (PlanCols.X, "正常"), (PlanCols.Y, "Y7"), (PlanCols.Z, "Z7"), (PlanCols.AA, "AA7"), (PlanCols.AB, "AB7"), (PlanCols.AC, "GUID-7")));
            PlanFixture.WriteRow(s, 8, PlanFixture.Row(
                (PlanCols.A, "2"), (PlanCols.B, "单元1"), (PlanCols.C, "设备B "), (PlanCols.D, "DEV-02"), (PlanCols.F, "巡检任务"), (PlanCols.H, "MP-02"),
                (PlanCols.J, "接头"), (PlanCols.K, "n8.jpg"), (PlanCols.N, "")));
            PlanFixture.WriteRow(s, 9, PlanFixture.Row(
                (PlanCols.A, "3"), (PlanCols.B, " 单元2 "), (PlanCols.C, "设备C"), (PlanCols.D, "DEV-03"), (PlanCols.F, "巡检任务2"), (PlanCols.H, "MP-03"),
                (PlanCols.J, " "), (PlanCols.K, ""), (PlanCols.N, "a9.jpg ")));
        });

        byte[] zip = Fixtures.BuildZip(new[]
        {
            ("docs/readme.txt", System.Text.Encoding.UTF8.GetBytes("readme")),
            ("folder/sub/计划.xls", xls),
        });
        string zipPath = tmp.Combine("巡检计划.zip");
        File.WriteAllBytes(zipPath, zip);
        string backupPath = tmp.Combine("巡检计划 - Original.zip");
        File.WriteAllBytes(backupPath, new byte[] { 1, 2, 3, 4 });
        string existingSiteDir = tmp.Combine("DCIM", "变电站A");
        Directory.CreateDirectory(existingSiteDir);
        string sentinel = Path.Combine(existingSiteDir, "keep.txt");
        File.WriteAllText(sentinel, "keep");

        var result = new RoutingConverterService().GenerateRouteXml(zipPath);

        Assert.IsTrue(result.Success, result.ErrorMessage ?? "success expected");
        Assert.IsNull(result.ErrorMessage);
        Assert.AreEqual(Path.GetFullPath(zipPath), result.InputZipPath);
        Assert.AreEqual(tmp.Combine("route.xml"), result.RouteXmlPath);
        Assert.AreEqual(backupPath, result.BackupZipPath);
        Assert.AreEqual("计划.xls", result.SourceXlsEntryName);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.RouteXmlPath));
        Assert.IsTrue(File.Exists(result.RouteXmlPath!));
        Assert.IsTrue(result.Messages.Count > 0);
        Assert.IsTrue(result.Messages.Any(m => m.Level == ConversionLogLevel.Info));
        Assert.IsTrue(result.Messages.Any(m => m.Level == ConversionLogLevel.Info && m.Message.Contains(result.RouteXmlPath!)),
            "success log must contain the final absolute output path");
        Assert.IsFalse(result.Messages.Any(m => m.Level == ConversionLogLevel.Error), "success should have no Error logs");

        CollectionAssert.AreEqual(zip, File.ReadAllBytes(zipPath), "input zip must not be modified");
        CollectionAssert.AreEqual(zip, File.ReadAllBytes(backupPath), "backup is a byte copy of the input zip, overwriting the old backup");
        Assert.IsTrue(File.Exists(sentinel) && File.ReadAllText(sentinel) == "keep", "existing DCIM directories are reused");
        Assert.IsTrue(Directory.Exists(tmp.Combine("DCIM", "变电站A")));

        var doc = RouteXmlCodec.Load(result.RouteXmlPath!);
        Assert.AreEqual("1", doc.Version);
        Assert.AreEqual("计划.xls", doc.SourceXls, "sourcexls is the leaf entry name");
        Assert.AreEqual(1, doc.Substations.Count);
        var sub = doc.Substations[0];
        Assert.AreEqual("变电站A", sub.Name);
        Assert.AreEqual("2026-12-23", sub.Date);
        Assert.AreEqual("SD卡", sub.Status);
        Assert.AreEqual(2, sub.Subtasks.Count);
        Assert.AreEqual("巡检任务", sub.Subtasks[0].Name);
        Assert.AreEqual(1, sub.Subtasks[0].Units.Count);
        Assert.AreEqual("单元1", sub.Subtasks[0].Units[0].Name);
        var d = DevicesOf(doc);
        Assert.AreEqual(2, d.Length);
        Assert.AreEqual("设备A", d[0].Name);
        Assert.AreEqual("母排", d[0].Measurepoint);
        Assert.AreEqual("MP-01", d[0].MeasurementPart);
        Assert.AreEqual("n7.jpg", d[0].NormalImage);
        Assert.AreEqual("a7.jpg", d[0].AbnormalImage);
        Assert.AreEqual(7, d[0].RowNumber);
        Assert.AreEqual("设备B", d[1].Name);
        Assert.AreEqual("接头", d[1].Measurepoint);
        Assert.AreEqual("MP-02", d[1].MeasurementPart);
        Assert.AreEqual("n8.jpg", d[1].NormalImage);
        Assert.AreEqual("", d[1].AbnormalImage);
        Assert.AreEqual(8, d[1].RowNumber);
        Assert.AreEqual("巡检任务2", sub.Subtasks[1].Name);
        Assert.AreEqual("单元2", sub.Subtasks[1].Units[0].Name);
        var d2 = DevicesOf(doc, 0, 1, 0);
        Assert.AreEqual(1, d2.Length);
        Assert.AreEqual("设备C", d2[0].Name);
        Assert.AreEqual("", d2[0].Measurepoint, "whitespace-only J is trimmed to empty");
        Assert.AreEqual("", d2[0].NormalImage);
        Assert.AreEqual("a9.jpg", d2[0].AbnormalImage);
        Assert.AreEqual(9, d2[0].RowNumber);

        string raw = File.ReadAllText(result.RouteXmlPath!, System.Text.Encoding.UTF8);
        Assert.IsFalse(raw.Contains("DeviceId", StringComparison.OrdinalIgnoreCase), "v1.1 XML must not contain DeviceId");
        Assert.IsFalse(raw.Contains("DEV-01") || raw.Contains("DEV-02") || raw.Contains("DEV-03"), "D column values must not enter XML");
        Assert.IsFalse(raw.Contains("folder/sub"), "no ZIP path inside sourcexls");
        var xdoc = XDocument.Parse(raw);
        var xdev = xdoc.Root!.Elements("Substation").Elements("Subtask").Elements("Unit").Elements("Device").First();
        Assert.AreEqual("name=设备A|measurepoint=母排|MeasurementPart=MP-01|normalimage=n7.jpg|abnormalimage=a7.jpg|RowNumber=7", DeviceAttrSignature(xdev));
        Assert.AreEqual(6, xdev.Attributes().Count(), "Device has exactly six attributes");
    }

    [TestMethod]
    public void GenerateRouteXml_FirstXlsInArchiveOrder_AnyNesting_DirectoryEntryIgnored_XssfContentAllowed()
    {
        using var tmp = TempDirectory.Create("stage1-order");
        byte[] xssfAsXls = Fixtures.CreateWorkbook(true, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "计划站", "2026-01-01", "ID-X", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "U"), (PlanCols.C, "设备X"), (PlanCols.D, "DX"), (PlanCols.F, "T"), (PlanCols.H, "MP-X"), (PlanCols.J, "JP")));
        });
        byte[] laterXls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "错误站", "1999-01-01", "ID-BAD", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "U"), (PlanCols.C, "错误设备"), (PlanCols.H, "MP-BAD")));
        });

        byte[] zip = Fixtures.BuildZip(new[]
        {
            ("dir.xls/", Array.Empty<byte>()),
            ("说明.txt", new byte[] { 65 }),
            ("folder/sub/PLAN.XLS", xssfAsXls),
            ("top.xls", laterXls),
            ("other.xlsx", xssfAsXls),
        });
        string zipPath = tmp.Combine("打包.zip");
        File.WriteAllBytes(zipPath, zip);

        var result = new RoutingConverterService().GenerateRouteXml(zipPath);

        Assert.IsTrue(result.Success, result.ErrorMessage ?? "");
        Assert.AreEqual("PLAN.XLS", result.SourceXlsEntryName, "leaf file name, original extension case preserved");
        var doc = RouteXmlCodec.Load(result.RouteXmlPath!);
        Assert.AreEqual("PLAN.XLS", doc.SourceXls);
        Assert.AreEqual(1, doc.Substations.Count, "only the first .xls entry is used");
        Assert.AreEqual("计划站", doc.Substations[0].Name, "XSSF content behind .xls extension is readable by NPOI");
        Assert.AreEqual("MP-X", DevicesOf(doc)[0].MeasurementPart);
        Assert.AreEqual(7, DevicesOf(doc)[0].RowNumber);
        Assert.IsTrue(Directory.Exists(tmp.Combine("DCIM", "计划站")));
        Assert.IsFalse(Directory.Exists(tmp.Combine("DCIM", "错误站")));
        CollectionAssert.AreEqual(zip, File.ReadAllBytes(tmp.Combine("打包 - Original.zip")));
    }

    [TestMethod]
    public void GenerateRouteXml_PreservesRawDateStatus_TrimsOnlyDeviceAttributeValues()
    {
        using var tmp = TempDirectory.Create("stage1-raw");
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站Raw", " 2026-12-23 原样 ", " D5-ID ", " SD卡 ");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.A, "1"), (PlanCols.B, "U"), (PlanCols.C, "\t设备A\n"), (PlanCols.D, "D-RAW"), (PlanCols.F, "T"),
                (PlanCols.H, "  MP-01\t"), (PlanCols.J, "  测点  "), (PlanCols.K, "  n.jpg "), (PlanCols.N, " a.jpg\t")));
        });
        string zipPath = tmp.Combine("raw.zip");
        File.WriteAllBytes(zipPath, Fixtures.BuildZip(new[] { ("x/raw.xls", xls) }));
        var result = new RoutingConverterService().GenerateRouteXml(zipPath);
        Assert.IsTrue(result.Success, result.ErrorMessage ?? "");
        string rawXml = File.ReadAllText(result.RouteXmlPath!);
        var doc = RouteXmlCodec.Load(result.RouteXmlPath!);
        Assert.AreEqual(" 2026-12-23 原样 ", doc.Substations[0].Date, "J3 is written verbatim");
        Assert.AreEqual(" SD卡 ", doc.Substations[0].Status, "AC4 is written verbatim (spaces preserved)");
        var dev = DevicesOf(doc)[0];
        Assert.AreEqual("设备A", dev.Name);
        Assert.AreEqual("测点", dev.Measurepoint);
        Assert.AreEqual("MP-01", dev.MeasurementPart);
        Assert.AreEqual("n.jpg", dev.NormalImage);
        Assert.AreEqual("a.jpg", dev.AbnormalImage);
        Assert.AreEqual(7, dev.RowNumber);
        Assert.IsFalse(rawXml.Contains("D5-ID"), "D5 is not part of v1.1 route.xml");
        Assert.IsFalse(rawXml.Contains("D-RAW"), "D column is not serialized");
    }

    [TestMethod]
    public void GenerateRouteXml_UsesInvariantDisplayTextForDateAndNumericCells()
    {
        using var tmp = TempDirectory.Create("stage1-display");
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "数字站", "placeholder", "42.5", "SD卡");
            var style = wb.CreateCellStyle();
            style.DataFormat = wb.CreateDataFormat().GetFormat("yyyy-mm-dd");
            IRow r3 = s.GetRow(2) ?? s.CreateRow(2);
            ICell dateCell = r3.GetCell(PlanCols.J) ?? r3.CreateCell(PlanCols.J);
            dateCell.SetCellValue(new DateTime(2026, 12, 23));
            dateCell.CellStyle = style;

            IRow row = s.CreateRow(6); // Excel row 7
            CreateNumeric(wb, row, PlanCols.A, 7);
            CreateNumeric(wb, row, PlanCols.B, 1); // B numeric display "1"
            CreateNumeric(wb, row, PlanCols.C, 1234.5);
            CreateNumeric(wb, row, PlanCols.D, 88);
            Fixtures.SetText(s, 7, PlanCols.F, "T");
            CreateNumeric(wb, row, PlanCols.H, 1001);
            CreateNumeric(wb, row, PlanCols.J, 0.25);
            CreateNumeric(wb, row, PlanCols.K, 123);
        });
        string zipPath = tmp.Combine("display.zip");
        File.WriteAllBytes(zipPath, Fixtures.BuildZip(new[] { ("display.xls", xls) }));
        var result = new RoutingConverterService().GenerateRouteXml(zipPath);
        Assert.IsTrue(result.Success, result.ErrorMessage ?? "");
        var doc = RouteXmlCodec.Load(result.RouteXmlPath!);
        Assert.AreEqual("2026-12-23", doc.Substations[0].Date, "date cell formats using invariant display text");
        var dev = DevicesOf(doc)[0];
        Assert.AreEqual("1234.5", dev.Name, "numeric C cell");
        Assert.AreEqual("1001", dev.MeasurementPart, "numeric H cell");
        Assert.AreEqual("0.25", dev.Measurepoint, "numeric J cell");
        Assert.AreEqual("123", dev.NormalImage, "numeric K cell");
        Assert.AreEqual(7, dev.RowNumber, "RowNumber comes from Excel row number, not A column");
    }

    private static void CreateNumeric(IWorkbook wb, IRow row, int col, double value)
    {
        ICell c = row.GetCell(col) ?? row.CreateCell(col);
        c.SetCellValue(value);
    }

    [TestMethod]
    public void GenerateRouteXml_GroupsByAdjacentTrimmedNames_NewSubtaskResetsUnit_DoesNotMergeNonAdjacent()
    {
        using var tmp = TempDirectory.Create("stage1-groups");
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "分组站", "2026-01-01", "ID", "SD卡");
            void Row(int r, string task, string unit, string device, string h) =>
                PlanFixture.WriteRow(s, r, PlanFixture.Row((PlanCols.B, unit), (PlanCols.C, device), (PlanCols.F, task), (PlanCols.H, h)));
            Row(7, "任务A", "单元1", "设备7", "H7");
            Row(8, "任务A", "单元1", "设备8", "H8");
            Row(9, "任务B", "单元1", "设备9", "H9");
            Row(10, "任务B", "单元2", "设备10", "H10");
            Row(11, "任务B", " 单元2 ", "设备11", "H11");
            Row(12, "任务A", "单元1", "设备12", "H12");
            Row(13, " 任务B ", "单元2", "设备13", "H13");
        });
        string zipPath = tmp.Combine("groups.zip");
        File.WriteAllBytes(zipPath, Fixtures.BuildZip(new[] { ("groups.xls", xls) }));
        var result = new RoutingConverterService().GenerateRouteXml(zipPath);
        Assert.IsTrue(result.Success, result.ErrorMessage ?? "");
        var sub = RouteXmlCodec.Load(result.RouteXmlPath!).Substations[0];
        Assert.AreEqual(4, sub.Subtasks.Count, "adjacent changes create new subtasks; non-adjacent names are not merged");
        Assert.AreEqual("任务A", sub.Subtasks[0].Name);
        Assert.AreEqual(1, sub.Subtasks[0].Units.Count);
        Assert.AreEqual("单元1", sub.Subtasks[0].Units[0].Name);
        CollectionAssert.AreEqual(new[] { 7, 8 }, sub.Subtasks[0].Units[0].Devices.Select(x => x.RowNumber).ToArray());
        CollectionAssert.AreEqual(new[] { "设备7", "设备8" }, sub.Subtasks[0].Units[0].Devices.Select(x => x.Name).ToArray());

        Assert.AreEqual("任务B", sub.Subtasks[1].Name);
        Assert.AreEqual(2, sub.Subtasks[1].Units.Count, "new subtask resets unit tracking even when the same unit name recurs");
        Assert.AreEqual("单元1", sub.Subtasks[1].Units[0].Name);
        Assert.AreEqual(9, sub.Subtasks[1].Units[0].Devices[0].RowNumber);
        Assert.AreEqual("单元2", sub.Subtasks[1].Units[1].Name.Trim());
        CollectionAssert.AreEqual(new[] { 10, 11 }, sub.Subtasks[1].Units[1].Devices.Select(x => x.RowNumber).ToArray());

        Assert.AreEqual("任务A", sub.Subtasks[2].Name);
        Assert.AreEqual(1, sub.Subtasks[2].Units.Count);
        Assert.AreEqual(12, sub.Subtasks[2].Units[0].Devices[0].RowNumber);

        Assert.AreEqual("任务B", sub.Subtasks[3].Name.Trim(), "trimmed whitespace differences still start a new subtask");
        Assert.AreEqual(1, sub.Subtasks[3].Units.Count);
        Assert.AreEqual("单元2", sub.Subtasks[3].Units[0].Name);
        Assert.AreEqual(13, sub.Subtasks[3].Units[0].Devices[0].RowNumber);
    }

    [TestMethod]
    public void GenerateRouteXml_BlankOrWhitespaceH_ErrorsWithSheetAndRow_AndNeverWritesRouteXml()
    {
        var cases = new (string Label, string Sheet, int BadRow, int Mode)[]
        {
            ("absent-row7", "站Alpha", 7, 0),
            ("empty-row8", "站Alpha", 8, 1),
            ("whitespace-row9", "站Alpha", 9, 2),
            ("second-station-row8", "站Beta", 8, 0),
        };
        foreach (var (label, sheetName, badRow, mode) in cases)
        {
            using var tmp = TempDirectory.Create("stage1-badh-" + label);
            byte[] xls = Fixtures.CreateWorkbook(false, wb =>
            {
                PlanFixture.AddCover(wb);
                if (sheetName == "站Beta") PlanFixture.AddStation(wb, "站Alpha", "2026-01-01", "ID1", "SD卡");
                ISheet s = PlanFixture.AddStation(wb, sheetName, "2026-01-01", "ID2", "SD卡");
                if (sheetName == "站Beta") PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.C, "有效设备"), (PlanCols.F, "T"), (PlanCols.B, "U"), (PlanCols.H, "H7")));
                for (int r = sheetName == "站Beta" ? 8 : 7; r < badRow; r++)
                    PlanFixture.WriteRow(s, r, PlanFixture.Row((PlanCols.C, "有效设备" + r), (PlanCols.F, "T"), (PlanCols.B, "U"), (PlanCols.H, "H" + r)));
                string? h = mode == 0 ? null : mode == 1 ? "" : " \t ";
                PlanFixture.WriteRow(s, badRow, PlanFixture.Row((PlanCols.C, "无测量点设备"), (PlanCols.F, "T"), (PlanCols.B, "U"), (PlanCols.H, h)));
            });
            string zipPath = tmp.Combine("bad-h.zip");
            File.WriteAllBytes(zipPath, Fixtures.BuildZip(new[] { ("nested/bad-h.xls", xls) }));
            string existingRoute = tmp.Combine("route.xml");
            byte[] sentinel = System.Text.Encoding.UTF8.GetBytes("<old-route-sentinel />");
            File.WriteAllBytes(existingRoute, sentinel);

            RouteGenerationResult r;
            try { r = new RoutingConverterService().GenerateRouteXml(zipPath); }
            catch (Exception ex) { Assert.Fail($"{label}: service must not throw predictable business errors: {ex}"); return; }

            CheckFailure(r, label);
            StringAssert.Contains(r.ErrorMessage!, sheetName, $"{label}: error must include worksheet name; actual: {r.ErrorMessage}");
            Assert.IsTrue(Regex.IsMatch(r.ErrorMessage!, $"(?<!\\d){badRow}(?!\\d)"),
                $"{label}: error must include the 1-based Excel row number {badRow}; actual: {r.ErrorMessage}");
            CollectionAssert.AreEqual(sentinel, File.ReadAllBytes(existingRoute), $"{label}: an existing route.xml must not be overwritten (whole conversion fails without writing)");
        }
    }

    [TestMethod]
    public void GenerateRouteXml_FirstAllBlankMappedRow_WhitespaceOnly_TerminatesDataBlock()
    {
        using var tmp = TempDirectory.Create("stage1-blankstop");
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "停止站", "2026-01-01", "ID", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "U"), (PlanCols.C, "有效设备"), (PlanCols.F, "T"), (PlanCols.H, "H7")));
            var blank = new string[29];
            for (int i = 0; i < 29; i++) blank[i] = "   ";
            Fixtures.WritePlanRow(s, 8, blank);
            PlanFixture.WriteRow(s, 9, PlanFixture.Row((PlanCols.C, "不应被读取"), (PlanCols.H, null)));
            PlanFixture.WriteRow(s, 10, PlanFixture.Row((PlanCols.C, "也不应被读取"), (PlanCols.H, "H10")));
        });
        string zipPath = tmp.Combine("blankstop.zip");
        File.WriteAllBytes(zipPath, Fixtures.BuildZip(new[] { ("blankstop.xls", xls) }));
        var result = new RoutingConverterService().GenerateRouteXml(zipPath);
        Assert.IsTrue(result.Success, result.ErrorMessage ?? "");
        var doc = RouteXmlCodec.Load(result.RouteXmlPath!);
        var dev = DevicesOf(doc);
        Assert.AreEqual(1, dev.Length, "data block ends at first all-whitespace row");
        Assert.AreEqual("有效设备", dev[0].Name);
        Assert.AreEqual(7, dev[0].RowNumber);
    }

    [TestMethod]
    public void GenerateRouteXml_InvalidPathsBadZipsMissingOrUnreadableXls_FailGracefullyWithoutHalfRouteXml()
    {
        using var tmp = TempDirectory.Create("stage1-invalid");
        var service = new RoutingConverterService();
        string routePath = tmp.Combine("route.xml");

        var invalidPaths = new string?[] { null, "", "   ", tmp.Combine("does-not-exist.zip"), tmp.Path };
        foreach (string? p in invalidPaths)
        {
            RouteGenerationResult r;
            try { r = service.GenerateRouteXml(p!); }
            catch (Exception ex) { Assert.Fail($"GenerateRouteXml([{p}]) must not throw: {ex}"); return; }
            CheckFailure(r, $"path [{p}]");
        }
        Assert.IsFalse(File.Exists(routePath));

        string badZip = tmp.Combine("bad.zip");
        File.WriteAllBytes(badZip, new byte[] { 0x50, 0x4B, 1, 2, 3, 4, 5 });
        CheckFailure(service.GenerateRouteXml(badZip), "corrupt zip");
        Assert.IsFalse(File.Exists(routePath));

        string noXls = tmp.Combine("no-xls.zip");
        File.WriteAllBytes(noXls, Fixtures.BuildZip(new[]
        {
            ("readme.txt", new byte[] { 1 }),
            ("nested/file.xlsx", Fixtures.CreateWorkbook(true, wb => { PlanFixture.AddCover(wb); PlanFixture.AddStation(wb, "站", "d", "id", "SD卡"); })),
            ("folder.xls/", Array.Empty<byte>()),
        }));
        CheckFailure(service.GenerateRouteXml(noXls), "zip without .xls entry");
        Assert.IsFalse(File.Exists(routePath));

        string unreadable = tmp.Combine("unreadable.zip");
        File.WriteAllBytes(unreadable, Fixtures.BuildZip(new[] { ("broken.xls", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }) }));
        CheckFailure(service.GenerateRouteXml(unreadable), "unreadable xls");
        Assert.IsFalse(File.Exists(routePath));
    }

    [TestMethod]
    public void GenerateRouteXml_BackupFailure_LogsWarningButStillWritesRouteXml()
    {
        using var tmp = TempDirectory.Create("stage1-backupfail");
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站", "2026-01-01", "ID", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "U"), (PlanCols.C, "设备"), (PlanCols.F, "T"), (PlanCols.H, "H7")));
        });
        string zipPath = tmp.Combine("计划备.zip");
        File.WriteAllBytes(zipPath, Fixtures.BuildZip(new[] { ("plan.xls", xls) }));
        string backupPath = tmp.Combine("计划备 - Original.zip");
        Directory.CreateDirectory(backupPath); // makes the backup target unwritable as a file

        var r = new RoutingConverterService().GenerateRouteXml(zipPath);

        Assert.IsTrue(r.Success, r.ErrorMessage ?? "backup failure must not stop route generation");
        Assert.IsNull(r.ErrorMessage);
        Assert.IsNull(r.BackupZipPath, "backup path is null when backup failed");
        Assert.IsTrue(File.Exists(r.RouteXmlPath!), "route.xml still written");
        Assert.AreEqual(1, RouteXmlCodec.Load(r.RouteXmlPath!).Substations.Count);
        Assert.IsTrue(r.Messages.Any(m => m.Level == ConversionLogLevel.Warning), "backup failure must be recorded as Warning");
    }

    [TestMethod]
    public void GenerateRouteXml_DirectoryCreationFailure_LogsWarningButDoesNotBlock()
    {
        using var tmp = TempDirectory.Create("stage1-dirfail");
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站", "2026-01-01", "ID", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "U"), (PlanCols.C, "设备"), (PlanCols.F, "T"), (PlanCols.H, "H7")));
        });
        string zipPath = tmp.Combine("dirfail.zip");
        File.WriteAllBytes(zipPath, Fixtures.BuildZip(new[] { ("plan.xls", xls) }));
        File.WriteAllText(tmp.Combine("DCIM"), "this is a file, so DCIM directory creation fails");

        var r = new RoutingConverterService().GenerateRouteXml(zipPath);

        Assert.IsTrue(r.Success, r.ErrorMessage ?? "DCIM creation failure must not stop route generation");
        Assert.IsTrue(File.Exists(r.RouteXmlPath!));
        Assert.AreEqual("站", RouteXmlCodec.Load(r.RouteXmlPath!).Substations[0].Name);
        Assert.IsTrue(r.Messages.Any(m => m.Level == ConversionLogLevel.Warning), "directory creation failure must be logged as Warning");
    }
}
