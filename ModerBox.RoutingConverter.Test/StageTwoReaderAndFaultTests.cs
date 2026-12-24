using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("StageTwo")]
public sealed class StageTwoReaderAndFaultTests
{
    [TestMethod]
    public void GenerateDatFiles_MissingImage_ReaderThrows_NullOrInvalidSnapshot_WarnAndSkipDat_KeepWorkbookAndPackaging()
    {
        using var tmp = TempDirectory.Create("stage2-imagefault");
        string dir = tmp.Path;
        var orig = new Dictionary<int, string[]>();
        for (int n = 7; n <= 11; n++)
        {
            var a = PlanFixture.FullRow("F" + n);
            a[PlanCols.A] = (n - 6).ToString();
            a[PlanCols.B] = "单元";
            a[PlanCols.F] = "任务";
            a[PlanCols.H] = "H" + (n - 6);
            a[PlanCols.D] = "D" + (n - 6);
            a[PlanCols.J] = "测点" + (n - 6);
            a[PlanCols.Y] = "";
            a[PlanCols.AB] = "";
            orig[n] = a;
        }
        orig[7][PlanCols.C] = "设备缺图"; orig[7][PlanCols.K] = "origK7"; orig[7][PlanCols.N] = ""; orig[7][PlanCols.X] = "旧结果7";
        orig[8][PlanCols.C] = "设备抛错"; orig[8][PlanCols.K] = ""; orig[8][PlanCols.N] = "oldN8"; orig[8][PlanCols.X] = "旧结果8";
        orig[9][PlanCols.C] = "设备空返"; orig[9][PlanCols.K] = "origK9"; orig[9][PlanCols.N] = ""; orig[9][PlanCols.X] = "旧结果9";
        orig[10][PlanCols.C] = "设备坏快照"; orig[10][PlanCols.K] = ""; orig[10][PlanCols.N] = "oldN10"; orig[10][PlanCols.X] = "旧结果10";
        orig[11][PlanCols.C] = "设备正常"; orig[11][PlanCols.K] = "origK11"; orig[11][PlanCols.N] = ""; orig[11][PlanCols.X] = "旧结果11";

        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, "站F", "2026-12-23", "SUB-F", "旧状态");
            for (int n = 7; n <= 11; n++) PlanFixture.WriteRow(s, n, orig[n]);
        });
        var doc = StageTwoHelpers.SingleStationDoc("站F", "SD卡",
            StageTwoHelpers.Dev("设备缺图", "H1", "A", "missing.jpg", "", 7),
            StageTwoHelpers.Dev("设备抛错", "H2", "B", "", "throw.jpg", 8),
            StageTwoHelpers.Dev("设备空返", "H3", "C", "null.jpg", "", 9),
            StageTwoHelpers.Dev("设备坏快照", "H4", "D", "", "badsnap.jpg", 10),
            StageTwoHelpers.Dev("设备正常", "H5", "E", "ok.jpg", "", 11));
        StageTwoHelpers.WriteRoute(dir, doc);
        StageTwoHelpers.WriteOriginalZip(dir, xls);
        string[] existing = { "throw.jpg", "null.jpg", "badsnap.jpg", "ok.jpg" };
        foreach (string img in existing) StageTwoHelpers.WriteImage(dir, "站F", img);

        string[] staleNames = { "missing.dat", "throw.dat", "null.dat", "badsnap.dat", "ok.dat" };
        var staleBytes = new Dictionary<string, byte[]>();
        foreach (string n in staleNames)
        {
            byte[] b = System.Text.Encoding.UTF8.GetBytes("STALE-" + n);
            staleBytes[n] = b;
            File.WriteAllBytes(tmp.Combine("DCIM", "站F", n), b);
        }

        var reader = new FakeThermalReader();
        reader.ThrowFileNames.Add("throw.jpg");
        reader.NullFileNames.Add("null.jpg");
        reader.InvalidSnapshotFileNames.Add("badsnap.jpg");
        int clockCalls = 0;
        var res = new RoutingConverterService(reader, () => { clockCalls++; return StageTwoHelpers.FixedClock; }).GenerateDatFiles(dir);

        Assert.IsTrue(res.Success, res.ErrorMessage ?? "per-image failures must not fail the flow");
        Assert.IsNull(res.ErrorMessage);
        Assert.AreEqual(1, res.GeneratedDatFiles.Count, "only ok.jpg yields a dat");
        var ok = res.GeneratedDatFiles[0];
        Assert.AreEqual("ok.dat", ok.DatFileName);
        Assert.AreEqual(false, ok.IsAbnormalImage);
        Assert.AreEqual("设备正常", ok.DeviceName);
        Assert.AreEqual(StageTwoHelpers.ImagePath(dir, "站F", "ok.jpg"), ok.ImagePath);
        Assert.IsTrue(clockCalls >= 1, "at least the successful dat must consult the clock");

        string missingPath = StageTwoHelpers.ImagePath(dir, "站F", "missing.jpg");
        CollectionAssert.DoesNotContain(reader.Calls, missingPath, "a missing file must not be passed to the reader");
        string[] expectedReaderCalls =
        {
            StageTwoHelpers.ImagePath(dir, "站F", "throw.jpg"), StageTwoHelpers.ImagePath(dir, "站F", "null.jpg"),
            StageTwoHelpers.ImagePath(dir, "站F", "badsnap.jpg"), StageTwoHelpers.ImagePath(dir, "站F", "ok.jpg"),
        };
        CollectionAssert.AreEqual(expectedReaderCalls, reader.Calls.ToArray());

        foreach (string failed in new[] { "missing.jpg", "throw.jpg", "null.jpg", "badsnap.jpg" })
        {
            Assert.IsTrue(res.Messages.Any(m => m.Level == ConversionLogLevel.Warning && m.Message.Contains(failed)),
                "a Warning mentioning failure path/reason must exist for " + failed);
            string staleDat = Path.GetFileNameWithoutExtension(failed) + ".dat";
            CollectionAssert.AreEqual(staleBytes[staleDat], File.ReadAllBytes(tmp.Combine("DCIM", "站F", staleDat)),
                "failed image must not damage a pre-existing old dat: " + staleDat);
        }
        Assert.IsFalse(staleBytes["ok.dat"].SequenceEqual(File.ReadAllBytes(tmp.Combine("DCIM", "站F", "ok.dat"))), "successful dat overwrites its old dat");
        Assert.IsFalse(res.Messages.Any(m => m.Level == ConversionLogLevel.Error));

        var wb = Fixtures.LoadWorkbook(File.ReadAllBytes(res.WorkbookPath!));
        ISheet s = wb.GetSheet("站F")!;
        var c7 = StageTwoHelpers.CloneWith(orig[7], (PlanCols.K, "missing.jpg"), (PlanCols.X, "正常"));
        var c8 = StageTwoHelpers.CloneWith(orig[8], (PlanCols.N, "throw.jpg"), (PlanCols.X, "异常"));
        var c9 = StageTwoHelpers.CloneWith(orig[9], (PlanCols.K, "null.jpg"), (PlanCols.X, "正常"));
        var c10 = StageTwoHelpers.CloneWith(orig[10], (PlanCols.N, "badsnap.jpg"), (PlanCols.X, "异常"));
        var c11 = StageTwoHelpers.CloneWith(orig[11], (PlanCols.K, "ok.jpg"), (PlanCols.Y, "ok.dat"), (PlanCols.X, "正常"));
        string[][] expected = { orig[7], c7, orig[8], c8, orig[9], c9, orig[10], c10, orig[11], c11 };
        for (int i = 0; i < expected.Length; i++) StageTwoHelpers.AssertRow29(s, 7 + i, expected[i], "fault-tolerance row index " + i);
        StageTwoHelpers.AssertBlankRows(s, 7 + expected.Length, 2);
        Assert.AreEqual(res.OutputZipPath, Path.Combine(dir, "计划.zip"));
        Assert.IsTrue(File.Exists(res.OutputZipPath!), "packaging still completes after per-image warnings");
        Assert.AreEqual(orig[10][PlanCols.N], Fixtures.ReadText(s, 13, PlanCols.N), "original row 10 N is unchanged (it sits at sheet row 13 after its two leading copies)");
    }

    [TestMethod]
    public void GenerateDatFiles_ReaderPriority_ParameterOverridesConstructor_AndNullParameterFallsBackToConstructor()
    {
        using var tmp = TempDirectory.Create("stage2-readerpriority");
        string MakeDir(string sub)
        {
            string dir = Path.Combine(tmp.Path, sub);
            Directory.CreateDirectory(dir);
            byte[] xls = Fixtures.CreateWorkbook(false, wb =>
            {
                PlanFixture.AddCover(wb);
                ISheet s = PlanFixture.AddStation(wb, "站A", "2026-12-23", "SUB-A", "SD卡");
                PlanFixture.WriteRow(s, 7, PlanFixture.Row((PlanCols.B, "单元"), (PlanCols.C, "设备"), (PlanCols.D, "D1"), (PlanCols.F, "任务"),
                    (PlanCols.H, "H1"), (PlanCols.J, "测点"), (PlanCols.K, "n.jpg"), (PlanCols.X, "旧")));
            });
            StageTwoHelpers.WriteRoute(dir, StageTwoHelpers.SingleStationDoc("站A", "SD卡", StageTwoHelpers.Dev("设备", "H1", "测点", "n.jpg", "", 7)));
            StageTwoHelpers.WriteOriginalZip(dir, xls);
            StageTwoHelpers.WriteImage(dir, "站A", "n.jpg");
            return dir;
        }
        var ctorReader = new FakeThermalReader { SnapshotFactory = _ => { var s = FakeThermalReader.MakeSnapshot(); s.CameraModel = "CTOR-MODEL"; return s; } };
        var paramReader = new FakeThermalReader { SnapshotFactory = _ => { var s = FakeThermalReader.MakeSnapshot(); s.CameraModel = "PARAM-MODEL"; return s; } };
        var service = new RoutingConverterService(ctorReader, () => StageTwoHelpers.FixedClock);

        string dirParam = MakeDir("param-wins");
        var rParam = service.GenerateDatFiles(dirParam, paramReader);
        Assert.IsTrue(rParam.Success, rParam.ErrorMessage ?? "");
        Assert.AreEqual(1, paramReader.Calls.Count, "GenerateDatFiles reader parameter takes priority");
        Assert.AreEqual(0, ctorReader.Calls.Count, "constructor reader must not be called when parameter provided");
        byte[] paramDat = File.ReadAllBytes(rParam.GeneratedDatFiles[0].DatPath);
        Bits.EqualBytes(Bits.Utf16Buffer("PARAM-MODEL", 32), paramDat.AsSpan(214, 32), "snapshot from the parameter reader was used");

        string dirCtor = MakeDir("ctor-fallback");
        var rCtor = service.GenerateDatFiles(dirCtor, null);
        Assert.IsTrue(rCtor.Success, rCtor.ErrorMessage ?? "");
        Assert.AreEqual(1, ctorReader.Calls.Count, "null parameter falls back to constructor reader");
        Assert.AreEqual(1, paramReader.Calls.Count, "parameter reader is not reused for another call");
        byte[] ctorDat = File.ReadAllBytes(rCtor.GeneratedDatFiles[0].DatPath);
        Bits.EqualBytes(Bits.Utf16Buffer("CTOR-MODEL", 32), ctorDat.AsSpan(214, 32), "snapshot from the constructor reader was used");
    }
}
