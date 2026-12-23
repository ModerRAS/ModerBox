using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("StageTwo")]
public sealed class StageTwoWorkflowTests
{
    [TestMethod]
    public void GenerateDatFiles_UppercaseRouteXmlFileName_IsAcceptedAndOutputEntryIsCanonicalRouteXml()
    {
        using var tmp = TempDirectory.Create("stage2-upperroute");
        string dir = tmp.Path;
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站A", "2026-12-23", "SUB-A", "SD卡");
            PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "单元"), (PlanCols.C, "设备"), (PlanCols.D, "D1"), (PlanCols.F, "任务"), (PlanCols.H, "H1"), (PlanCols.J, "测点")));
        });
        string routePath = Path.Combine(dir, "ROUTE.XML");
        File.WriteAllText(routePath, RouteXmlCodec.Serialize(StageTwoHelpers.SingleStationDoc("站A", "SD卡", StageTwoHelpers.Dev("设备", "H1", "测点", "", "", 7))), new UTF8Encoding(false));
        StageTwoHelpers.WriteOriginalZip(dir, xls, "original.zip");

        var res = new RoutingConverterService(new FakeThermalReader(), () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "");
        Assert.AreEqual(routePath, res.RouteXmlPath, "top-level route.xml lookup is case-insensitive and reports the actual path");
        Assert.IsTrue(File.Exists(res.OutputZipPath!));
        var entries = Fixtures.ReadZip(File.ReadAllBytes(res.OutputZipPath!));
        CollectionAssert.AreEqual(File.ReadAllBytes(routePath), entries.Single(e => e.Name == "route.xml").Data, "output entry name is always canonical route.xml with the selected file bytes");
    }

    [TestMethod]
    public void Workflow_StageOneThenStageTwo_UsesGeneratedBackupAsOriginal_UsesTrimmedXmlForMatching_AndGeneratesBothDats()
    {
        using var tmp = TempDirectory.Create("stage1-to-stage2");
        string dir = tmp.Path;
        string[] origRow = PlanFixture.Row(
            (PlanCols.A, "1"), (PlanCols.B, " 单元1 "), (PlanCols.C, " 设备流程 "), (PlanCols.D, " DFLOW "), (PlanCols.E, "110kV"),
            (PlanCols.F, " 巡检 "), (PlanCols.G, "G7"), (PlanCols.H, "MPFLOW"), (PlanCols.I, "I7"), (PlanCols.J, " A相 "),
            (PlanCols.K, " n.jpg "), (PlanCols.L, "L7"), (PlanCols.M, "M7"), (PlanCols.N, " a.jpg "), (PlanCols.O, "O7"), (PlanCols.P, "P7"),
            (PlanCols.Q, "Q7"), (PlanCols.R, "R7"), (PlanCols.S, "S7"), (PlanCols.T, "T7"), (PlanCols.U, "U7"), (PlanCols.V, "V7"),
            (PlanCols.W, "W7"), (PlanCols.X, "旧结果"), (PlanCols.Y, "oldY"), (PlanCols.Z, "Z7"), (PlanCols.AA, "AA7"),
            (PlanCols.AB, "oldAB"), (PlanCols.AC, "GUID-FLOW"))!;
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站流程", "2026-12-23", "SUB-FLOW", "SD卡");
            PlanFixture.WriteRow(s, 7, origRow);
        });
        string inputZip = tmp.Combine("巡检包.zip");
        File.WriteAllBytes(inputZip, Fixtures.BuildZip(new[] { ("folder/计划.xls", xls) }));

        var stage1 = new RoutingConverterService().GenerateRouteXml(inputZip);
        Assert.IsTrue(stage1.Success, stage1.ErrorMessage ?? "");
        string backup = tmp.Combine("巡检包 - Original.zip");
        Assert.AreEqual(backup, stage1.BackupZipPath);
        Assert.IsTrue(File.Exists(backup));
        var route = RouteXmlCodec.Load(stage1.RouteXmlPath!);
        var routedDevice = route.Substations[0].Subtasks[0].Units[0].Devices[0];
        Assert.AreEqual("设备流程", routedDevice.Name);
        Assert.AreEqual("n.jpg", routedDevice.NormalImage);
        Assert.AreEqual("a.jpg", routedDevice.AbnormalImage);
        Assert.AreEqual("MPFLOW", routedDevice.MeasurementPart);
        Assert.AreEqual(7, routedDevice.RowNumber);

        StageTwoHelpers.WriteImage(dir, "站流程", "n.jpg");
        StageTwoHelpers.WriteImage(dir, "站流程", "a.jpg");
        var reader = new FakeThermalReader();
        int clockCalls = 0;
        var stage2 = new RoutingConverterService(reader, () => { clockCalls++; return StageTwoHelpers.FixedClock; }).GenerateDatFiles(dir);

        Assert.IsTrue(stage2.Success, stage2.ErrorMessage ?? "");
        Assert.AreEqual(backup, stage2.OriginalZipPath, "the generated ' - Original.zip' backup is selected as the original plan package");
        Assert.AreEqual(tmp.Combine("计划.xls"), stage2.WorkbookPath);
        Assert.AreEqual(tmp.Combine("计划.zip"), stage2.OutputZipPath);
        Assert.AreEqual(2, stage2.GeneratedDatFiles.Count);
        CollectionAssert.AreEqual(new[] { "n.dat", "a.dat" }, stage2.GeneratedDatFiles.Select(g => g.DatFileName).ToArray(), "route device order: normal then abnormal");
        Assert.AreEqual(false, stage2.GeneratedDatFiles[0].IsAbnormalImage);
        Assert.AreEqual(true, stage2.GeneratedDatFiles[1].IsAbnormalImage);
        Assert.AreEqual(2, clockCalls);
        CollectionAssert.AreEquivalent(new[] { StageTwoHelpers.ImagePath(dir, "站流程", "n.jpg"), StageTwoHelpers.ImagePath(dir, "站流程", "a.jpg") }, reader.Calls.ToArray());

        var wb = Fixtures.LoadWorkbook(File.ReadAllBytes(stage2.WorkbookPath!));
        ISheet s = wb.GetSheet("站流程")!;
        StageTwoHelpers.AssertRow29(s, 7, origRow, "original stage-one workbook row remains unchanged");
        var copy = StageTwoHelpers.CloneWith(origRow, (PlanCols.K, "n.jpg"), (PlanCols.Y, "n.dat"), (PlanCols.N, "a.jpg"), (PlanCols.AB, "a.dat"), (PlanCols.X, "异常"));
        StageTwoHelpers.AssertRow29(s, 8, copy, "copy row derived from trimmed route XML and original spaced row");
        StageTwoHelpers.AssertBlankRows(s, 9, 2);
        Assert.AreEqual("SD卡", Fixtures.ReadText(s, 4, PlanCols.AC));

        byte[] zip = File.ReadAllBytes(stage2.OutputZipPath!);
        var entries = Fixtures.ReadZip(zip);
        Assert.IsTrue(entries.Any(e => e.Name == "route.xml"));
        Assert.IsTrue(entries.Any(e => e.Name == "计划.xls"));
        Assert.IsTrue(entries.Any(e => e.Name == "红外测温检测-附件/站流程/n.dat"));
        Assert.IsTrue(entries.Any(e => e.Name == "红外测温检测-附件/站流程/a.dat"));
        CollectionAssert.AreEqual(File.ReadAllBytes(stage1.RouteXmlPath!), entries.Single(e => e.Name == "route.xml").Data);
    }
}
