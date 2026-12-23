using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("StageTwo")]
public sealed class StageTwoStatusTests
{
    [TestMethod]
    public void GenerateDatFiles_ProcessesOnlyTrimmedSdCardStations_RawStatusWrittenToAc4()
    {
        using var tmp = TempDirectory.Create("stage2-status");
        string dir = tmp.Path;
        var specs = new (string Sheet, string RouteStatus, string WorkbookStatus, bool Process)[]
        {
            ("站真", "SD卡", "旧1", true),
            ("站空格", " SD卡 ", "旧2", true),
            ("站小写", "sd卡", "旧3", false),
            ("站中间空格", "SD 卡", "旧4", false),
            ("站完成", "完成", "旧5", false),
            ("站空", "", "旧6", false),
        };
        var originals = new Dictionary<string, string[]>();
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            for (int i = 0; i < specs.Length; i++)
            {
                var sp = specs[i];
                ISheet s = PlanFixture.AddStation(wb, sp.Sheet, "2026-12-23", "SUB-" + i, sp.WorkbookStatus);
                var a = PlanFixture.FullRow("S" + i);
                a[PlanCols.A] = "1";
                a[PlanCols.B] = "单元";
                a[PlanCols.C] = "设备" + i;
                a[PlanCols.D] = "D" + i;
                a[PlanCols.F] = "任务";
                a[PlanCols.H] = "H" + i;
                a[PlanCols.J] = "测点" + i;
                a[PlanCols.K] = "oldK" + i;
                a[PlanCols.N] = "";
                a[PlanCols.X] = "旧结果" + i;
                a[PlanCols.Y] = "";
                a[PlanCols.AB] = "";
                originals[sp.Sheet] = a;
                PlanFixture.WriteRow(s, 7, a);
                StageTwoHelpers.WriteImage(dir, sp.Sheet, "n" + i + ".jpg");
            }
        });
        var doc = new RoutingListDocument { Version = "1", SourceXls = "计划.xls" };
        for (int i = 0; i < specs.Length; i++)
        {
            var sp = specs[i];
            var sub = new RouteSubstation { Name = sp.Sheet, Date = "2026-12-23", Status = sp.RouteStatus };
            var task = new RouteSubtask { Name = "任务" };
            var unit = new RouteUnit { Name = "单元" };
            unit.Devices.Add(StageTwoHelpers.Dev("设备" + i, "H" + i, "测点" + i, "n" + i + ".jpg", "", 7));
            task.Units.Add(unit);
            sub.Subtasks.Add(task);
            doc.Substations.Add(sub);
        }
        StageTwoHelpers.WriteRoute(dir, doc);
        StageTwoHelpers.WriteOriginalZip(dir, xls);

        var reader = new FakeThermalReader();
        var res = new RoutingConverterService(reader, () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "");
        Assert.AreEqual(2, res.GeneratedDatFiles.Count);
        CollectionAssert.AreEquivalent(new[] { "站真", "站空格" }, res.GeneratedDatFiles.Select(g => g.SubstationName).ToArray());
        CollectionAssert.AreEquivalent(new[] { StageTwoHelpers.ImagePath(dir, "站真", "n0.jpg"), StageTwoHelpers.ImagePath(dir, "站空格", "n1.jpg") }, reader.Calls.ToArray());
        Assert.AreEqual("n0.dat", res.GeneratedDatFiles.Single(g => g.SubstationName == "站真").DatFileName);
        Assert.AreEqual("n1.dat", res.GeneratedDatFiles.Single(g => g.SubstationName == "站空格").DatFileName);
        foreach (var sp in specs.Where(x => !x.Process))
        {
            int i = Array.IndexOf(specs, sp);
            Assert.IsFalse(File.Exists(Path.Combine(dir, "DCIM", sp.Sheet, "n" + i + ".dat")), "skipped station must not generate a dat: " + sp.Sheet);
        }

        var outWb = Fixtures.LoadWorkbook(File.ReadAllBytes(res.WorkbookPath!));
        for (int i = 0; i < specs.Length; i++)
        {
            var sp = specs[i];
            ISheet s = outWb.GetSheet(sp.Sheet);
            Assert.IsNotNull(s, "sheet retained: " + sp.Sheet);
            var orig = originals[sp.Sheet];
            StageTwoHelpers.AssertRow29(s, 7, orig, "original row preserved for " + sp.Sheet);
            if (sp.Process)
            {
                var copy = StageTwoHelpers.CloneWith(orig, (PlanCols.K, "n" + i + ".jpg"), (PlanCols.Y, "n" + i + ".dat"), (PlanCols.X, "正常"));
                StageTwoHelpers.AssertRow29(s, 8, copy, "rebuilt copy row for " + sp.Sheet);
                StageTwoHelpers.AssertBlankRows(s, 9, 2);
                Assert.AreEqual(sp.RouteStatus, Fixtures.ReadText(s, 4, PlanCols.AC), "AC4 is raw route status for processed station " + sp.Sheet);
            }
            else
            {
                StageTwoHelpers.AssertBlankRows(s, 8, 2);
                Assert.AreEqual(sp.WorkbookStatus, Fixtures.ReadText(s, 4, PlanCols.AC), "skipped station AC4 remains original " + sp.Sheet);
            }
        }
    }

    [TestMethod]
    public void GenerateDatFiles_NoSdCardStation_PreservesOriginalXlsBytes_AndNeverCallsReader()
    {
        using var tmp = TempDirectory.Create("stage2-nosd");
        string dir = tmp.Path;
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站未写", "2026-12-23", "SUB-1", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.A, "1"), (PlanCols.B, "单元"), (PlanCols.C, "设备"), (PlanCols.D, "D"), (PlanCols.F, "任务"),
                (PlanCols.H, "H1"), (PlanCols.J, "测点"), (PlanCols.K, "n.jpg"), (PlanCols.N, ""), (PlanCols.X, "旧结果")));
        });
        var doc = StageTwoHelpers.SingleStationDoc("站未写", "完成", StageTwoHelpers.Dev("设备", "H1", "测点", "n.jpg", "", 7));
        StageTwoHelpers.WriteRoute(dir, doc);
        StageTwoHelpers.WriteOriginalZip(dir, xls);
        StageTwoHelpers.WriteImage(dir, "站未写", "n.jpg");

        var reader = new FakeThermalReader();
        var res = new RoutingConverterService(reader, () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "");
        Assert.AreEqual(0, res.GeneratedDatFiles.Count);
        Assert.AreEqual(0, reader.Calls.Count, "no reader call for a skipped substation");
        Assert.AreEqual(tmp.Combine("计划.xls"), res.WorkbookPath);
        CollectionAssert.AreEqual(xls, File.ReadAllBytes(res.WorkbookPath!), "no SD card station reconstructed: original XLS bytes preserved");
        Assert.IsTrue(File.Exists(res.OutputZipPath!));
        var entries = Fixtures.ReadZip(File.ReadAllBytes(res.OutputZipPath!));
        CollectionAssert.AreEqual(xls, entries.Single(e => e.Name == "计划.xls").Data, "result ZIP carries untouched original XLS bytes");
        CollectionAssert.AreEqual(File.ReadAllBytes(tmp.Combine("route.xml")), entries.Single(e => e.Name == "route.xml").Data);
        var wb = Fixtures.LoadWorkbook(File.ReadAllBytes(res.WorkbookPath!));
        Assert.AreEqual("SD卡", Fixtures.ReadText(wb.GetSheet("站未写")!, 4, PlanCols.AC), "skipped station workbook AC4 is unchanged");
        Assert.AreEqual("旧结果", Fixtures.ReadText(wb.GetSheet("站未写")!, 7, PlanCols.X));
        StageTwoHelpers.AssertBlankRows(wb.GetSheet("站未写")!, 8, 2);
    }
}
