using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("StageTwo")]
public sealed class StageTwoFailureTests
{
    private static byte[] SimpleXls(bool badH = false)
    {
        return Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站F", "2026-12-23", "SUB-F", "SD卡");
            PlanFixture.WriteRow(s, 7, badH
                ? PlanFixture.Row((PlanCols.B, "单元"), (PlanCols.C, "设备"), (PlanCols.F, "任务"), (PlanCols.H, null))
                : PlanFixture.Row((PlanCols.B, "单元"), (PlanCols.C, "设备"), (PlanCols.D, "D1"), (PlanCols.F, "任务"), (PlanCols.H, "H1"), (PlanCols.J, "测点")));
        });
    }

    private static RoutingListDocument SimpleDoc() =>
        StageTwoHelpers.SingleStationDoc("站F", "SD卡", StageTwoHelpers.Dev("设备", "H1", "测点", "", "", 7));

    private static readonly byte[] TargetSentinel = { 0x53, 0x45, 0x4E, 0x54, 0x49, 0x4E, 0x45, 0x4C };

    private static string MakeValid(string root, string sub)
    {
        string dir = Path.Combine(root, sub);
        Directory.CreateDirectory(dir);
        StageTwoHelpers.WriteRoute(dir, SimpleDoc());
        StageTwoHelpers.WriteOriginalZip(dir, SimpleXls());
        File.WriteAllBytes(Path.Combine(dir, "计划.zip"), TargetSentinel);
        return dir;
    }

    private static void AssertFailure(DatGenerationResult r, string context)
    {
        Assert.IsFalse(r.Success, context + ": expected failure");
        Assert.IsNull(r.OutputZipPath, context + ": OutputZipPath must be null on failure");
        Assert.IsFalse(string.IsNullOrWhiteSpace(r.ErrorMessage), context + ": must include a readable ErrorMessage");
        Assert.IsTrue(r.Messages.Any(m => m.Level == ConversionLogLevel.Error), context + ": must log an Error");
    }

    private static void AssertOldTargetUntouched(string dir, string context)
    {
        string target = Path.Combine(dir, "计划.zip");
        Assert.IsTrue(File.Exists(target), context + ": pre-existing target zip must still exist");
        CollectionAssert.AreEqual(TargetSentinel, File.ReadAllBytes(target), context + ": failed run must not damage an old target zip");
    }

    [TestMethod]
    public void GenerateDatFiles_InvalidPaths_ReturnFailureNeverThrow()
    {
        using var tmp = TempDirectory.Create("stage2-badpath");
        string filePath = tmp.Combine("a-file.txt");
        File.WriteAllText(filePath, "not a directory");
        var service = new RoutingConverterService(new FakeThermalReader(), () => StageTwoHelpers.FixedClock);
        foreach (string? p in new string?[] { null, "", "   ", tmp.Combine("missing-dir"), filePath })
        {
            DatGenerationResult r;
            try { r = service.GenerateDatFiles(p!); }
            catch (Exception ex) { Assert.Fail($"GenerateDatFiles([{p}]) must not throw: {ex}"); return; }
            AssertFailure(r, $"path [{p}]");
        }
    }

    [TestMethod]
    public void GenerateDatFiles_MissingOrBadRouteXml_MissingOrBadOriginalZip_FailAndKeepOldTargetZip()
    {
        using var tmp = TempDirectory.Create("stage2-badinputs");
        var service = new RoutingConverterService(new FakeThermalReader(), () => StageTwoHelpers.FixedClock);

        string dir = MakeValid(tmp.Path, "missing-route");
        File.Delete(Path.Combine(dir, "route.xml"));
        AssertFailure(service.GenerateDatFiles(dir), "missing route.xml");
        AssertOldTargetUntouched(dir, "missing route.xml");

        dir = MakeValid(tmp.Path, "malformed-route");
        File.WriteAllText(Path.Combine(dir, "route.xml"), "<RoutingList><Substation name=\"broken\">");
        AssertFailure(service.GenerateDatFiles(dir), "malformed route.xml");
        AssertOldTargetUntouched(dir, "malformed route.xml");

        dir = MakeValid(tmp.Path, "wrong-root");
        File.WriteAllText(Path.Combine(dir, "route.xml"), "<NotRoutingList />");
        AssertFailure(service.GenerateDatFiles(dir), "wrong XML root");
        AssertOldTargetUntouched(dir, "wrong XML root");

        dir = MakeValid(tmp.Path, "no-original-zip");
        File.Delete(Path.Combine(dir, "original.zip"));
        AssertFailure(service.GenerateDatFiles(dir), "no original zip");
        AssertOldTargetUntouched(dir, "no original zip");

        dir = MakeValid(tmp.Path, "original-zip-without-xls");
        File.WriteAllBytes(Path.Combine(dir, "original.zip"), Fixtures.BuildZip(new[] { ("readme.txt", new byte[] { 1, 2, 3 }) }));
        AssertFailure(service.GenerateDatFiles(dir), "original zip without xls");
        AssertOldTargetUntouched(dir, "original zip without xls");

        dir = MakeValid(tmp.Path, "corrupt-original-zip");
        File.WriteAllBytes(Path.Combine(dir, "original.zip"), new byte[] { 1, 2, 3, 4, 5, 6 });
        AssertFailure(service.GenerateDatFiles(dir), "corrupt original zip");
        AssertOldTargetUntouched(dir, "corrupt original zip");

        dir = MakeValid(tmp.Path, "unreadable-xls");
        File.WriteAllBytes(Path.Combine(dir, "original.zip"), Fixtures.BuildZip(new[] { ("nested/计划.xls", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }) }));
        AssertFailure(service.GenerateDatFiles(dir), "unreadable xls in original zip");
        AssertOldTargetUntouched(dir, "unreadable xls");
    }

    [TestMethod]
    public void GenerateDatFiles_BlankHInOriginalWorkbook_FailsWithSheetAndRowAndKeepsOldTargetZip()
    {
        using var tmp = TempDirectory.Create("stage2-badh");
        string dir = MakeValid(tmp.Path, "bad-h");
        File.WriteAllBytes(Path.Combine(dir, "original.zip"), Fixtures.BuildZip(new[] { ("nested/计划.xls", SimpleXls(badH: true)) }));
        var res = new RoutingConverterService(new FakeThermalReader(), () => StageTwoHelpers.FixedClock).GenerateDatFiles(dir);
        AssertFailure(res, "blank H in original workbook");
        StringAssert.Contains(res.ErrorMessage!, "站F");
        Assert.IsTrue(Regex.IsMatch(res.ErrorMessage!, @"(?<!\d)7(?!\d)"), "error must identify Excel row 7: " + res.ErrorMessage);
        AssertOldTargetUntouched(dir, "blank H in original workbook");
    }
}
