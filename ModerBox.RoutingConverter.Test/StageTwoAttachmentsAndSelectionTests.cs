using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("StageTwo")]
public sealed class StageTwoAttachmentsAndSelectionTests
{
    [TestMethod]
    public void GenerateDatFiles_Attachments_AllSubstations_TopLevelOnly_ChineseNames_Cp936WithoutUtf8Flag()
    {
        using var tmp = TempDirectory.Create("stage2-attach");
        string dir = tmp.Path;
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站甲", "2026-12-23", "SUB-J", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.A, "1"), (PlanCols.B, "单元"), (PlanCols.C, "设备甲"), (PlanCols.D, "D1"),
                (PlanCols.F, "任务"), (PlanCols.H, "H1"), (PlanCols.J, "测点甲"), (PlanCols.K, "n.jpg"), (PlanCols.X, "旧")));
        });
        var doc = new RoutingListDocument { Version = "1", SourceXls = "计划.xls" };
        var subA = new RouteSubstation { Name = "站甲", Date = "2026-12-23", Status = "SD卡" };
        var task = new RouteSubtask { Name = "任务" };
        var unit = new RouteUnit { Name = "单元" };
        unit.Devices.Add(StageTwoHelpers.Dev("设备甲", "H1", "测点甲", "n.jpg", "", 7));
        task.Units.Add(unit);
        subA.Subtasks.Add(task);
        doc.Substations.Add(subA);
        doc.Substations.Add(new RouteSubstation { Name = "站乙", Date = "2026-12-23", Status = "完成" });
        doc.Substations.Add(new RouteSubstation { Name = "站丙", Date = "2026-12-23", Status = "完成" });
        StageTwoHelpers.WriteRoute(dir, doc);
        StageTwoHelpers.WriteOriginalZip(dir, xls, "original.zip", "nested/计划.xls");

        StageTwoHelpers.WriteImage(dir, "站甲", "n.jpg");
        File.WriteAllBytes(tmp.Combine("DCIM", "站甲", "附件 说明.txt"), Encoding.UTF8.GetBytes("附件内容 A"));
        File.WriteAllBytes(tmp.Combine("DCIM", "站甲", "中文文件.bin"), new byte[] { 0, 1, 2, 0x80, 0xFF });
        Directory.CreateDirectory(tmp.Combine("DCIM", "站甲", "嵌套"));
        File.WriteAllText(tmp.Combine("DCIM", "站甲", "嵌套", "ignored.txt"), "must not be attached");
        Directory.CreateDirectory(tmp.Combine("DCIM", "站乙"));
        File.WriteAllText(tmp.Combine("DCIM", "站乙", "keep.txt"), "attached even for a skipped status");
        Directory.CreateDirectory(tmp.Combine("DCIM", "站乙", "子目录"));
        File.WriteAllText(tmp.Combine("DCIM", "站乙", "子目录", "ignore2.txt"), "must not be attached");

        var reader = new FakeThermalReader();
        var res = new RoutingConverterService(reader, () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "");
        Assert.AreEqual(1, res.GeneratedDatFiles.Count);
        Assert.AreEqual("n.dat", res.GeneratedDatFiles[0].DatFileName);
        Assert.IsTrue(res.Messages.Any(m => m.Level == ConversionLogLevel.Warning && m.Message.Contains("站丙")),
            "missing DCIM directory for 站丙 must be warned and continue");
        Assert.IsFalse(res.Messages.Any(m => m.Level == ConversionLogLevel.Error));

        byte[] zipBytes = File.ReadAllBytes(res.OutputZipPath!);
        var entries = Fixtures.ReadZip(zipBytes);
        var byName = entries.ToDictionary(e => e.Name, e => e.Data, StringComparer.Ordinal);
        string[] topA = Directory.GetFiles(tmp.Combine("DCIM", "站甲")).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray()!;
        string[] topB = Directory.GetFiles(tmp.Combine("DCIM", "站乙")).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray()!;
        Assert.AreEqual(4, topA.Length, "n.jpg + n.dat + two extra top-level files");
        CollectionAssert.AreEquivalent(new[] { "n.jpg", "n.dat", "附件 说明.txt", "中文文件.bin" }, topA);
        CollectionAssert.AreEqual(new[] { "keep.txt" }, topB);
        var expectedNames = new List<string> { "route.xml", "计划.xls" };
        foreach (string f in topA) expectedNames.Add("红外测温检测-附件/站甲/" + f);
        foreach (string f in topB) expectedNames.Add("红外测温检测-附件/站乙/" + f);
        CollectionAssert.AreEquivalent(expectedNames, entries.Select(e => e.Name).ToArray());
        Assert.IsFalse(entries.Any(e => e.Name.Contains("ignored.txt") || e.Name.Contains("ignore2.txt") || e.Name.Contains("嵌套") || e.Name.Contains("子目录")),
            "attachments must only include top-level regular files, never nested directories");
        foreach (string f in topA)
            CollectionAssert.AreEqual(File.ReadAllBytes(tmp.Combine("DCIM", "站甲", f)), byName["红外测温检测-附件/站甲/" + f], "站甲 attachment bytes " + f);
        foreach (string f in topB)
            CollectionAssert.AreEqual(File.ReadAllBytes(tmp.Combine("DCIM", "站乙", f)), byName["红外测温检测-附件/站乙/" + f], "站乙 attachment bytes " + f);
        CollectionAssert.AreEqual(File.ReadAllBytes(res.WorkbookPath!), byName["计划.xls"]);
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(dir, "route.xml")), byName["route.xml"]);

        foreach (var e in Fixtures.ReadCentralDirectory(zipBytes))
        {
            Assert.AreEqual(0, e.Flags & 0x0800, "must use CP936 names without the UTF-8 flag: " + e.Name);
            Assert.AreEqual(8, e.Method, "Deflate compression: " + e.Name);
            Bits.EqualBytes(Encoding.GetEncoding(936).GetBytes(e.Name), e.RawName, "raw CP936 name bytes for " + e.Name);
            Assert.AreEqual(e.Name, Encoding.GetEncoding(936).GetString(e.RawName));
        }
    }

    [TestMethod]
    public void GenerateDatFiles_OriginalZipSelection_FullPathLowerContainsOriginal_AndUppercaseZipExtension()
    {
        using var tmp = TempDirectory.Create("original-path"); // the directory path itself contains "original"
        string dir = tmp.Path;
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站A", "2026-12-23", "SUB-A", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "单元"), (PlanCols.C, "设备"), (PlanCols.D, "D1"), (PlanCols.F, "任务"), (PlanCols.H, "H1"), (PlanCols.J, "测点")));
        });
        StageTwoHelpers.WriteRoute(dir, StageTwoHelpers.SingleStationDoc("站A", "SD卡", StageTwoHelpers.Dev("设备", "H1", "测点", "", "", 7)));
        string notOriginalName = tmp.Combine("巡检包.ZIP"); // uppercase .ZIP, no original in the file name
        File.WriteAllBytes(notOriginalName, Fixtures.BuildZip(new[] { ("deep/dir/计划.xls", xls) }));

        var res = new RoutingConverterService(new FakeThermalReader(), () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "");
        Assert.AreEqual(notOriginalName, res.OriginalZipPath, "the full path (directory included) is lowercased when looking for 'original'; .ZIP is accepted");
        Assert.AreEqual(tmp.Combine("计划.xls"), res.WorkbookPath);
        Assert.AreEqual(tmp.Combine("计划.zip"), res.OutputZipPath);
        Assert.AreEqual(0, res.GeneratedDatFiles.Count);
    }

    [TestMethod]
    public void GenerateDatFiles_Selection_FirstMatchingZipInDirectoryGetFilesOrder()
    {
        using var tmp = TempDirectory.Create("stage2-select");
        string dir = tmp.Path;
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站A", "2026-12-23", "SUB-A", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "单元"), (PlanCols.C, "设备"), (PlanCols.D, "D1"), (PlanCols.F, "任务"), (PlanCols.H, "H1"), (PlanCols.J, "测点")));
        });
        StageTwoHelpers.WriteRoute(dir, StageTwoHelpers.SingleStationDoc("站A", "SD卡", StageTwoHelpers.Dev("设备", "H1", "测点", "", "", 7)));
        var leafByZip = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (zipName, leaf) in new[] { ("originalA.zip", "A.xls"), ("originalB.zip", "B.xls"), ("unrelated.zip", "C.xls") })
        {
            string p = Path.Combine(dir, zipName);
            File.WriteAllBytes(p, Fixtures.BuildZip(new[] { ("deep/" + leaf, xls) }));
            leafByZip[p] = leaf;
        }
        string[] zips = Directory.GetFiles(dir);
        string expectedZip = zips.First(f => f.ToLowerInvariant().EndsWith(".zip") && f.ToLowerInvariant().Contains("original"));
        string expectedLeaf = leafByZip[expectedZip];

        var res = new RoutingConverterService(new FakeThermalReader(), () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "");
        Assert.AreEqual(expectedZip, res.OriginalZipPath, "first matching zip in Directory.GetFiles order (not sorted/nor by zip content)");
        Assert.AreEqual(Path.Combine(dir, expectedLeaf), res.WorkbookPath, "extracted workbook uses the leaf entry name of the chosen zip");
        Assert.AreEqual(Path.Combine(dir, Path.GetFileNameWithoutExtension(expectedLeaf) + ".zip"), res.OutputZipPath);
    }

    [TestMethod]
    public void GenerateDatFiles_OriginalInsideZipContentOrSubdirectory_DoesNotQualify()
    {
        using var tmp = TempDirectory.Create("stage2-ziptrick");
        string dir = tmp.Path;
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站A", "2026-12-23", "SUB-A", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "单元"), (PlanCols.C, "设备"), (PlanCols.D, "D1"), (PlanCols.F, "任务"), (PlanCols.H, "H1"), (PlanCols.J, "测点")));
        });
        StageTwoHelpers.WriteRoute(dir, StageTwoHelpers.SingleStationDoc("站A", "SD卡", StageTwoHelpers.Dev("设备", "H1", "测点", "", "", 7)));
        string planZip = tmp.Combine("计划.zip");
        byte[] planZipBytes = Fixtures.BuildZip(new[] { ("计划.xls", xls), ("original.txt", Encoding.UTF8.GetBytes("original is only content, not the zip path")) });
        File.WriteAllBytes(planZip, planZipBytes);
        Directory.CreateDirectory(tmp.Combine("sub"));
        File.WriteAllBytes(tmp.Combine("sub", "original.zip"), Fixtures.BuildZip(new[] { ("计划.xls", xls) }));

        var res = new RoutingConverterService(new FakeThermalReader(), () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsFalse(res.Success, "no top-level .zip whose full path contains 'original' exists");
        Assert.IsFalse(string.IsNullOrWhiteSpace(res.ErrorMessage));
        Assert.IsNull(res.OutputZipPath);
        Assert.IsTrue(res.Messages.Any(m => m.Level == ConversionLogLevel.Error));
        CollectionAssert.AreEqual(planZipBytes, File.ReadAllBytes(planZip), "non-qualifying top-level zip is untouched");
    }
}
