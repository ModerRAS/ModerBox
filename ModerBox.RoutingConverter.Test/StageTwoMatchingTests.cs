using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("StageTwo")]
public sealed class StageTwoMatchingTests
{
    [TestMethod]
    public void GenerateDatFiles_Matching_PrimaryExactFirstRowAndReuse_FallbackFourFieldsExact_NoTrimCaseSensitive()
    {
        using var tmp = TempDirectory.Create("stage2-match");
        string dir = tmp.Path;
        var orig = new Dictionary<int, string[]>();
        for (int n = 7; n <= 10; n++)
        {
            var a = PlanFixture.FullRow("M" + n);
            a[PlanCols.A] = (n - 6).ToString();
            a[PlanCols.B] = "单元1";
            a[PlanCols.D] = "D" + (n - 6);
            a[PlanCols.F] = "任务";
            a[PlanCols.N] = "";
            a[PlanCols.Y] = "";
            a[PlanCols.AB] = "";
            orig[n] = a;
        }
        orig[7][PlanCols.C] = "设备A"; orig[7][PlanCols.H] = "MP-1"; orig[7][PlanCols.J] = "A相"; orig[7][PlanCols.K] = "origK7"; orig[7][PlanCols.X] = "旧7";
        orig[8][PlanCols.C] = "设备B"; orig[8][PlanCols.H] = "MP-2"; orig[8][PlanCols.J] = "B相"; orig[8][PlanCols.K] = "origK8"; orig[8][PlanCols.X] = "旧8";
        orig[9][PlanCols.C] = "设备C"; orig[9][PlanCols.H] = "MP-1"; orig[9][PlanCols.J] = "A相"; orig[9][PlanCols.K] = "origK9"; orig[9][PlanCols.X] = "旧9";
        orig[10][PlanCols.C] = " 设备A "; orig[10][PlanCols.H] = "MP-10"; orig[10][PlanCols.J] = " A相 "; orig[10][PlanCols.K] = "origK10"; orig[10][PlanCols.X] = "旧10";

        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站M", "2026-12-23", "SUB-M", "旧状态");
            for (int n = 7; n <= 10; n++) PlanFixture.WriteRow(s, n, orig[n]);
        });

        var doc = new RoutingListDocument { Version = "1", SourceXls = "计划.xls" };
        var sub = new RouteSubstation { Name = "站M", Date = "2026-12-23", Status = "SD卡" };
        sub.Subtasks.Add(new RouteSubtask
        {
            Name = "任务",
            Units =
            {
                new RouteUnit
                {
                    Name = "单元1",
                    Devices =
                    {
                        StageTwoHelpers.Dev("ignored1", "MP-1", "ignored", "p1.jpg"),      // primary row 7, first in row order
                        StageTwoHelpers.Dev("ignored2", "MP-1", "ignored", "p2.jpg"),      // reuse row 7
                        StageTwoHelpers.Dev("ignored3", "MP-2", "ignored", "p3.jpg"),      // row 8
                        StageTwoHelpers.Dev("完全不存在", "MP-1 ", "x"),                    // H trailing space: no trim, no fallback match
                        StageTwoHelpers.Dev("完全不存在2", "mp-1", "x"),                    // H lowercase: case sensitive
                        StageTwoHelpers.Dev("ignored6", "MP-10", "ignored", "p6.jpg"),     // primary row 10 (does not fall back)
                        StageTwoHelpers.Dev("设备B", "", "B相", "f7.jpg"),                  // fallback row 8
                        StageTwoHelpers.Dev(" 设备A ", "不存在", " A相 ", "f8.jpg"),        // fallback row 10 with spaced raw values
                        StageTwoHelpers.Dev("设备A ", "", "A相"),                           // C has extra trailing space -> no match
                        StageTwoHelpers.Dev("设备A", "", "a相"),                            // J case difference -> no match
                        StageTwoHelpers.Dev("设备A", "MP-2", "A相", "p13.jpg"),             // primary row 8 wins over fallback row 7
                    },
                },
            },
        });
        sub.Subtasks.Add(new RouteSubtask { Name = "任务 ", Units = { new RouteUnit { Name = "单元1", Devices = { StageTwoHelpers.Dev("设备A", "", "A相") } } } });
        sub.Subtasks.Add(new RouteSubtask { Name = "任务", Units = { new RouteUnit { Name = "单元1 ", Devices = { StageTwoHelpers.Dev("设备A", "", "A相") } } } });
        doc.Substations.Add(sub);
        StageTwoHelpers.WriteRoute(dir, doc);
        StageTwoHelpers.WriteOriginalZip(dir, xls);

        string[] imageNames = { "p1.jpg", "p2.jpg", "p3.jpg", "p6.jpg", "f7.jpg", "f8.jpg", "p13.jpg" };
        foreach (string img in imageNames) StageTwoHelpers.WriteImage(dir, "站M", img);

        var reader = new FakeThermalReader();
        var res = new RoutingConverterService(reader, () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "");
        Assert.AreEqual(7, res.GeneratedDatFiles.Count, "seven matched devices with images; unmatched devices contribute nothing");
        CollectionAssert.AreEqual(new[] { "p1.dat", "p2.dat", "p3.dat", "p6.dat", "f7.dat", "f8.dat", "p13.dat" },
            res.GeneratedDatFiles.Select(g => g.DatFileName).ToArray(), "dat generation follows route device order");
        CollectionAssert.AreEqual(imageNames.Select(n => StageTwoHelpers.ImagePath(dir, "站M", n)).ToArray(), reader.Calls.ToArray());
        Assert.IsTrue(res.Messages.Count(m => m.Level == ConversionLogLevel.Warning) >= 6, "six unmatched devices must each log a warning");

        var outWb = Fixtures.LoadWorkbook(File.ReadAllBytes(res.WorkbookPath!));
        ISheet outSheet = outWb.GetSheet("站M")!;
        var c7D1 = StageTwoHelpers.CloneWith(orig[7], (PlanCols.K, "p1.jpg"), (PlanCols.Y, "p1.dat"), (PlanCols.X, "正常"));
        var c7D2 = StageTwoHelpers.CloneWith(orig[7], (PlanCols.K, "p2.jpg"), (PlanCols.Y, "p2.dat"), (PlanCols.X, "正常"));
        var c8D3 = StageTwoHelpers.CloneWith(orig[8], (PlanCols.K, "p3.jpg"), (PlanCols.Y, "p3.dat"), (PlanCols.X, "正常"));
        var c8D7 = StageTwoHelpers.CloneWith(orig[8], (PlanCols.K, "f7.jpg"), (PlanCols.Y, "f7.dat"), (PlanCols.X, "正常"));
        var c8D13 = StageTwoHelpers.CloneWith(orig[8], (PlanCols.K, "p13.jpg"), (PlanCols.Y, "p13.dat"), (PlanCols.X, "正常"));
        var c10D6 = StageTwoHelpers.CloneWith(orig[10], (PlanCols.K, "p6.jpg"), (PlanCols.Y, "p6.dat"), (PlanCols.X, "正常"));
        var c10D8 = StageTwoHelpers.CloneWith(orig[10], (PlanCols.K, "f8.jpg"), (PlanCols.Y, "f8.dat"), (PlanCols.X, "正常"));
        string[][] expected =
        {
            orig[7], c7D1, c7D2,
            orig[8], c8D3, c8D7, c8D13,
            orig[9],
            orig[10], c10D6, c10D8,
        };
        for (int i = 0; i < expected.Length; i++) StageTwoHelpers.AssertRow29(outSheet, 7 + i, expected[i], "stable matching order row index " + i);
        StageTwoHelpers.AssertBlankRows(outSheet, 7 + expected.Length, 2);
    }

    [TestMethod]
    public void GenerateDatFiles_AbnormalPropagation_UsesTrimmedLowerHKey_MarksAllCopiesAbnormal_KeepsOriginals()
    {
        using var tmp = TempDirectory.Create("stage2-propagate");
        string dir = tmp.Path;
        var orig = new Dictionary<int, string[]>();
        for (int n = 7; n <= 11; n++)
        {
            var a = PlanFixture.FullRow("P" + n);
            a[PlanCols.A] = (n - 6).ToString();
            a[PlanCols.B] = "单元1";
            a[PlanCols.D] = "D" + (n - 6);
            a[PlanCols.F] = "任务";
            a[PlanCols.N] = "";
            a[PlanCols.Y] = "";
            a[PlanCols.AB] = "";
            a[PlanCols.X] = "旧结果" + n;
            a[PlanCols.K] = "origK" + n;
            orig[n] = a;
        }
        orig[7][PlanCols.C] = "设备7"; orig[7][PlanCols.H] = "MP-1"; orig[7][PlanCols.J] = "A";
        orig[8][PlanCols.C] = "设备8"; orig[8][PlanCols.H] = " mp-1 "; orig[8][PlanCols.J] = "B"; orig[8][PlanCols.N] = "oldN8"; orig[8][PlanCols.K] = "";
        orig[9][PlanCols.C] = "设备9"; orig[9][PlanCols.H] = "MP-1 "; orig[9][PlanCols.J] = "C";
        orig[10][PlanCols.C] = "设备10"; orig[10][PlanCols.H] = "MP-2"; orig[10][PlanCols.J] = "D";
        orig[11][PlanCols.C] = "设备11"; orig[11][PlanCols.H] = "MP-1"; orig[11][PlanCols.J] = "E";

        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站P", "2026-12-23", "SUB-P", "旧状态");
            for (int n = 7; n <= 11; n++) PlanFixture.WriteRow(s, n, orig[n]);
        });
        var doc = StageTwoHelpers.SingleStationDoc("站P", "SD卡", "任务", "单元1",
            StageTwoHelpers.Dev("N7", "MP-1", "A", "n7.jpg", "", 7),
            StageTwoHelpers.Dev("A8", " mp-1 ", "B", "", "a8.jpg", 8),
            StageTwoHelpers.Dev("N9", "MP-1 ", "C", "n9.jpg", "", 9),
            StageTwoHelpers.Dev("N10", "MP-2", "D", "n10.jpg", "", 10));
        StageTwoHelpers.WriteRoute(dir, doc);
        StageTwoHelpers.WriteOriginalZip(dir, xls);
        string[] images = { "n7.jpg", "a8.jpg", "n9.jpg", "n10.jpg" };
        foreach (string img in images) StageTwoHelpers.WriteImage(dir, "站P", img);

        var reader = new FakeThermalReader();
        var res = new RoutingConverterService(reader, () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "");
        Assert.AreEqual(4, res.GeneratedDatFiles.Count);
        var wb = Fixtures.LoadWorkbook(File.ReadAllBytes(res.WorkbookPath!));
        ISheet s = wb.GetSheet("站P")!;
        var c7 = StageTwoHelpers.CloneWith(orig[7], (PlanCols.K, "n7.jpg"), (PlanCols.Y, "n7.dat"), (PlanCols.X, "异常"));
        var c8 = StageTwoHelpers.CloneWith(orig[8], (PlanCols.N, "a8.jpg"), (PlanCols.AB, "a8.dat"), (PlanCols.X, "异常"));
        var c9 = StageTwoHelpers.CloneWith(orig[9], (PlanCols.K, "n9.jpg"), (PlanCols.Y, "n9.dat"), (PlanCols.X, "异常"));
        var c10 = StageTwoHelpers.CloneWith(orig[10], (PlanCols.K, "n10.jpg"), (PlanCols.Y, "n10.dat"), (PlanCols.X, "正常"));
        string[][] expected =
        {
            orig[7], c7, orig[8], c8, orig[9], c9, orig[10], c10, orig[11],
        };
        for (int i = 0; i < expected.Length; i++) StageTwoHelpers.AssertRow29(s, 7 + i, expected[i], "propagation row index " + i);
        StageTwoHelpers.AssertBlankRows(s, 7 + expected.Length, 2);
        Assert.AreEqual("旧结果7", Fixtures.ReadText(s, 7, PlanCols.X), "original row 7 X is never modified (sheet row 7)");
        Assert.AreEqual("旧结果8", Fixtures.ReadText(s, 9, PlanCols.X), "original row 8 X is never modified (sheet row 9 after its copies)");
        Assert.AreEqual("旧结果9", Fixtures.ReadText(s, 11, PlanCols.X), "original row 9 X is never modified (sheet row 11)");
        Assert.AreEqual("oldN8", Fixtures.ReadText(s, 9, PlanCols.N), "original row 8 N is never modified");
        Assert.AreEqual("正常", Fixtures.ReadText(s, 14, PlanCols.X), "separate H group copy stays 正常");
        Assert.AreEqual("异常", Fixtures.ReadText(s, 12, PlanCols.X), "trim+lower matched group copy row9 is marked abnormal");
    }
}
