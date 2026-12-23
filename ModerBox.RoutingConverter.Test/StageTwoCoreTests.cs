using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("StageTwo")]
public sealed class StageTwoCoreTests
{
    [TestMethod]
    public void GenerateDatFiles_NormalAbnormalThreePhase_RebuildsWorkbookWritesDatsAndResultZip()
    {
        using var tmp = TempDirectory.Create("stage2-core");
        string dir = tmp.Path;
        const string station = "站A";
        var orig = new Dictionary<int, string[]>();
        for (int n = 7; n <= 12; n++)
        {
            var a = PlanFixture.FullRow("R" + n);
            a[PlanCols.A] = (n - 6).ToString();
            a[PlanCols.B] = "单元1";
            a[PlanCols.F] = "巡检任务";
            a[PlanCols.H] = "H" + (n - 6);
            a[PlanCols.C] = "原设备" + (n - 6);
            a[PlanCols.D] = "D-RAW-" + (n - 6);
            a[PlanCols.J] = "原J" + (n - 6);
            a[PlanCols.AC] = "GUID-" + n;
            orig[n] = a;
        }
        orig[7][PlanCols.K] = "oldK1"; orig[7][PlanCols.N] = ""; orig[7][PlanCols.X] = "旧结果7"; orig[7][PlanCols.Y] = "oldY7"; orig[7][PlanCols.AB] = "";
        orig[8][PlanCols.K] = ""; orig[8][PlanCols.N] = "oldN2"; orig[8][PlanCols.X] = "旧结果8"; orig[8][PlanCols.Y] = ""; orig[8][PlanCols.AB] = "oldAB8";
        orig[9][PlanCols.K] = "oldK3"; orig[9][PlanCols.N] = "oldN3"; orig[9][PlanCols.X] = "旧结果9"; orig[9][PlanCols.Y] = "oldY9"; orig[9][PlanCols.AB] = "oldAB9";
        orig[10][PlanCols.K] = "oldK10"; orig[10][PlanCols.N] = "oldN10"; orig[10][PlanCols.X] = "旧结果10"; orig[10][PlanCols.Y] = "oldY10"; orig[10][PlanCols.AB] = "oldAB10";
        orig[11][PlanCols.K] = "oldK11"; orig[11][PlanCols.N] = ""; orig[11][PlanCols.X] = "旧结果11"; orig[11][PlanCols.Y] = "oldY11"; orig[11][PlanCols.AB] = "";
        orig[12][PlanCols.K] = ""; orig[12][PlanCols.N] = "oldN12"; orig[12][PlanCols.X] = "旧结果12"; orig[12][PlanCols.Y] = ""; orig[12][PlanCols.AB] = "oldAB12";

        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, station, "2026-12-23", "SUB-A01", "旧状态");
            for (int n = 7; n <= 12; n++) PlanFixture.WriteRow(s, n, orig[n]);
        });
        StageTwoHelpers.WriteRoute(dir, StageTwoHelpers.SingleStationDoc(station, "SD卡",
            StageTwoHelpers.Dev("设备1", "H1", "A相", "n1.jpg", "", 7),
            StageTwoHelpers.Dev("设备2", "H2", "B相", "", "a2.jpg", 8),
            StageTwoHelpers.Dev("设备3", "H3", "C相", "n3.jpg", "a3.jpg", 9),
            StageTwoHelpers.Dev("设备4", "H4", "D相", "", "", 10),
            StageTwoHelpers.Dev("设备5", "H5", " 三相接头 ", "n5.jpg", "", 11),
            StageTwoHelpers.Dev("设备6", "H6", "三相接头", "", "a6.jpg", 12)));
        StageTwoHelpers.WriteOriginalZip(dir, xls, "original.zip", "nested/计划.xls");
        string[] imageNames = { "n1.jpg", "a2.jpg", "n3.jpg", "a3.jpg", "n5.jpg", "a6.jpg" };
        foreach (string img in imageNames) StageTwoHelpers.WriteImage(dir, station, img);
        File.WriteAllBytes(tmp.Combine("DCIM", station, "n1.dat"), new byte[] { 9, 9, 9 });
        File.WriteAllBytes(tmp.Combine("计划.zip"), new byte[] { 7, 7, 7, 7 });

        var reader = new FakeThermalReader();
        int clockCalls = 0;
        var service = new RoutingConverterService(reader, () => { clockCalls++; return StageTwoHelpers.FixedClock; });
        var res = service.GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "expected success");
        Assert.IsNull(res.ErrorMessage);
        Assert.AreEqual(Path.GetFullPath(dir), res.InputDirectoryPath);
        Assert.AreEqual(tmp.Combine("route.xml"), res.RouteXmlPath);
        Assert.AreEqual(tmp.Combine("original.zip"), res.OriginalZipPath);
        Assert.AreEqual(tmp.Combine("计划.xls"), res.WorkbookPath, "workbook uses the ZIP entry leaf name");
        Assert.AreEqual(tmp.Combine("计划.zip"), res.OutputZipPath, "output zip name is workbook leaf name without extension");
        Assert.IsTrue(File.Exists(res.WorkbookPath!));
        Assert.IsTrue(res.Messages.Any(m => m.Level == ConversionLogLevel.Info && m.Message.Contains(res.OutputZipPath!)), "success log includes final output path");
        Assert.IsFalse(res.Messages.Any(m => m.Level == ConversionLogLevel.Error));

        string[] expectedDatNames = { "n1.dat", "a2.dat", "n3.dat", "a3.dat", "n5.dat", "a6.dat" };
        string[] expectedDeviceNames = { "设备1", "设备2", "设备3", "设备3", "设备5", "设备6" };
        string[] expectedOriginalC = { "原设备1", "原设备2", "原设备3", "原设备3", "原设备5", "原设备6" };
        string[] expectedOriginalJ = { "原J1", "原J2", "原J3", "原J3", "原J5", "原J6" };
        string[] expectedRawD = { "D-RAW-1", "D-RAW-2", "D-RAW-3", "D-RAW-3", "D-RAW-5", "D-RAW-6" };
        string[] expectedH = { "H1", "H2", "H3", "H3", "H5", "H6" };
        int[] expectedRows = { 7, 8, 9, 9, 11, 12 };
        bool[] expectedAbnormal = { false, true, false, true, false, true };
        // Category 4 is a property of the whole Device (route abnormalimage non-empty), so both dats of a mixed device are 4.
        byte[] expectedCategories = { 3, 4, 4, 4, 5, 4 };

        Assert.AreEqual(6, res.GeneratedDatFiles.Count, "one dat per successful non-empty image request");
        Assert.AreEqual(6, clockCalls, "clock called once per prepared dat");
        Assert.AreEqual(6, reader.Calls.Count);
        for (int i = 0; i < 6; i++)
        {
            var g = res.GeneratedDatFiles[i];
            Assert.AreEqual(station, g.SubstationName);
            Assert.AreEqual(expectedDeviceNames[i], g.DeviceName);
            Assert.AreEqual(imageNames[i], g.ImageName);
            Assert.AreEqual(expectedDatNames[i], g.DatFileName);
            Assert.AreEqual(StageTwoHelpers.ImagePath(dir, station, imageNames[i]), g.ImagePath);
            Assert.AreEqual(StageTwoHelpers.ImagePath(dir, station, expectedDatNames[i]), g.DatPath);
            Assert.AreEqual(expectedAbnormal[i], g.IsAbnormalImage);
            Assert.AreEqual(g.ImagePath, reader.Calls[i], "reader receives the resolved absolute image path");
            Assert.IsTrue(File.Exists(g.DatPath), "dat exists: " + g.DatPath);

            byte[] dat = File.ReadAllBytes(g.DatPath);
            Assert.AreEqual(dat.Length, Bits.I32(dat, 0), "total length");
            Assert.AreEqual(dat.Length - 512 - 36, Bits.I32(dat, 513), "inner block length");
            Assert.AreEqual(StageTwoHelpers.FixedClockNumber, Bits.I64(dat, 8), "generated timestamp comes from injected clock");
            Assert.AreEqual(20261122102030456L, Bits.I64(dat, 517), "DateTaken comes from snapshot");
            Assert.AreEqual(expectedCategories[i], dat[525], "category for " + expectedDatNames[i]);
            Bits.EqualBytes(Bits.Utf16Buffer("站A", 128), dat.AsSpan(16, 128), "SubstationName");
            Bits.EqualBytes(Bits.AsciiBuffer("SUB-A01", 32), dat.AsSpan(144, 32), "SubstationId from workbook D5 display text");
            Bits.EqualBytes(Bits.Utf16Buffer("FLIR T540", 32), dat.AsSpan(214, 32), "camera model from snapshot");
            Bits.EqualBytes(Bits.AsciiBuffer("SN-001", 32), dat.AsSpan(250, 32), "camera serial from snapshot");
            Bits.EqualBytes(Bits.Utf16Buffer(expectedDeviceNames[i], 128), dat.AsSpan(526, 128), "DeviceName from route");
            Bits.EqualBytes(Bits.AsciiBuffer(expectedRawD[i], 32), dat.AsSpan(654, 32), "DeviceId from original Excel row D");
            Bits.EqualBytes(Bits.Utf16Buffer(expectedOriginalC[i] + " " + expectedOriginalJ[i], 128), dat.AsSpan(686, 128), "label from original C + space + J");
            Bits.EqualBytes(Bits.AsciiBuffer(expectedH[i], 32), dat.AsSpan(814, 32), "MeasurementPointId from original H");
            Assert.AreEqual(2, Bits.I32(dat, 850));
            Assert.AreEqual(2, Bits.I32(dat, 854));
            Assert.AreEqual(IndependentCrc32.Compute(dat.AsSpan(0, dat.Length - 4)), Bits.U32(dat, dat.Length - 4), "CRC tail");
            Bits.EqualBytes(Bits.Utf16Buffer("FLIR", 32), dat.AsSpan(182, 32), "FLIR marker");
            Assert.AreEqual(BitConverter.SingleToInt32Bits(1.5f), Bits.I32(dat, 1024), "first temperature float bits from snapshot");
        }

        var wb = Fixtures.LoadWorkbook(File.ReadAllBytes(res.WorkbookPath!));
        ISheet outSheet = wb.GetSheet(station);
        Assert.IsNotNull(outSheet, "processed workbook keeps station sheet");
        Assert.AreEqual("SD卡", Fixtures.ReadText(outSheet, 4, PlanCols.AC), "AC4 = current route substation status");
        var origWb = Fixtures.LoadWorkbook(xls);
        ISheet origSheet = origWb.GetSheet(station)!;
        for (int r = 1; r <= 6; r++)
            for (int c = 0; c < 29; c++)
            {
                if (r == 4 && c == PlanCols.AC) continue;
                Assert.AreEqual(Fixtures.ReadText(origSheet, r, c), Fixtures.ReadText(outSheet, r, c), $"first six rows preserved (row {r}, col {c}) except AC4");
            }

        var copy7 = StageTwoHelpers.CloneWith(orig[7], (PlanCols.K, "n1.jpg"), (PlanCols.Y, "n1.dat"), (PlanCols.X, "正常"));
        var copy8 = StageTwoHelpers.CloneWith(orig[8], (PlanCols.N, "a2.jpg"), (PlanCols.AB, "a2.dat"), (PlanCols.X, "异常"));
        var copy9 = StageTwoHelpers.CloneWith(orig[9], (PlanCols.K, "n3.jpg"), (PlanCols.Y, "n3.dat"), (PlanCols.N, "a3.jpg"), (PlanCols.AB, "a3.dat"), (PlanCols.X, "异常"));
        var copy11 = StageTwoHelpers.CloneWith(orig[11], (PlanCols.K, "n5.jpg"), (PlanCols.Y, "n5.dat"), (PlanCols.X, "正常"));
        var copy12 = StageTwoHelpers.CloneWith(orig[12], (PlanCols.N, "a6.jpg"), (PlanCols.AB, "a6.dat"), (PlanCols.X, "异常"));
        string[][] expectedRows7To17 = { orig[7], copy7, orig[8], copy8, orig[9], copy9, orig[10], orig[11], copy11, orig[12], copy12 };
        for (int i = 0; i < expectedRows7To17.Length; i++)
            StageTwoHelpers.AssertRow29(outSheet, 7 + i, expectedRows7To17[i], "final workbook row order");
        StageTwoHelpers.AssertBlankRows(outSheet, 7 + expectedRows7To17.Length, 3);

        byte[] zipBytes = File.ReadAllBytes(res.OutputZipPath!);
        var entries = Fixtures.ReadZip(zipBytes);
        var byName = entries.ToDictionary(e => e.Name, e => e.Data, StringComparer.Ordinal);
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(dir, "route.xml")), byName["route.xml"], "route.xml entry is copied verbatim");
        CollectionAssert.AreEqual(File.ReadAllBytes(res.WorkbookPath!), byName["计划.xls"], "workbook entry is the rewritten XLS");

        string[] topFiles = Directory.GetFiles(tmp.Combine("DCIM", station)).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray()!;
        Assert.AreEqual(12, topFiles.Length, "6 source images + 6 generated dats (stale n1.dat overwritten)");
        var expectedZipNames = new List<string> { "route.xml", "计划.xls" };
        foreach (string f in topFiles) expectedZipNames.Add("红外测温检测-附件/" + station + "/" + f);
        CollectionAssert.AreEquivalent(expectedZipNames, entries.Select(e => e.Name).ToArray(), "result ZIP contains only route.xml, workbook and top-level DCIM attachments");
        foreach (string f in topFiles)
        {
            string entryName = "红外测温检测-附件/" + station + "/" + f;
            CollectionAssert.AreEqual(File.ReadAllBytes(tmp.Combine("DCIM", station, f)), byName[entryName], "attachment content: " + f);
        }

        var cd = Fixtures.ReadCentralDirectory(zipBytes);
        Assert.AreEqual(expectedZipNames.Count, cd.Count);
        foreach (var e in cd)
        {
            Assert.AreEqual(0, e.Flags & 0x0800, "CP936 names must not set the UTF-8 flag: " + e.Name);
            Assert.AreEqual(8, e.Method, "Deflate compression for " + e.Name);
            Bits.EqualBytes(Encoding.GetEncoding(936).GetBytes(e.Name), e.RawName, "raw central-directory name must be CP936 bytes for " + e.Name);
            Assert.AreEqual(e.Name, Encoding.GetEncoding(936).GetString(e.RawName));
        }
    }
}
