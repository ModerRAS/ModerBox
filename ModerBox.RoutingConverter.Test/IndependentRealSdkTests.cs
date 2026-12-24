using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

/// <summary>
/// Opt-in independent verification with an authorized local FLIR SDK and a real thermal JPEG.
/// Enable with MODERBOX_FLIR_REAL_IMAGE and MODERBOX_FLIR_REAL_SDK_DIR. When either is unset every
/// test is Inconclusive, so the default black-box suite stays hermetic (no SDK/sample required).
/// </summary>
[TestClass]
[TestCategory("RealSdkOptIn")]
public sealed class IndependentRealSdkTests
{
    private const string KnownSampleSha256 = "2BD7AC42D752FCF6053D8FA54EF9315DFA8EAB2F5B2C72A449F9C1A9AF1C3A73";

    private static (string Image, string Sdk, string Bridge, bool KnownSample) RequireEnvironment()
    {
        string? image = Environment.GetEnvironmentVariable("MODERBOX_FLIR_REAL_IMAGE");
        string? sdk = Environment.GetEnvironmentVariable("MODERBOX_FLIR_REAL_SDK_DIR");
        if (string.IsNullOrWhiteSpace(image) || string.IsNullOrWhiteSpace(sdk))
        {
            Assert.Inconclusive("Opt-in real SDK validation requires MODERBOX_FLIR_REAL_IMAGE and MODERBOX_FLIR_REAL_SDK_DIR.");
        }
        Assert.IsTrue(File.Exists(image), "MODERBOX_FLIR_REAL_IMAGE does not exist: " + image);
        Assert.IsTrue(Directory.Exists(sdk), "MODERBOX_FLIR_REAL_SDK_DIR does not exist: " + sdk);
        string bridge = FlirBridgeThermalImageReader.FindDefaultBridgeExecutable()
            ?? throw new AssertFailedException("Test output flir-bridge executable was not found.");
        Assert.IsTrue(File.Exists(bridge));
        string actualHash;
        using (var stream = File.OpenRead(image!))
        {
            actualHash = Convert.ToHexString(SHA256.HashData(stream));
        }
        bool known = string.Equals(actualHash, KnownSampleSha256, StringComparison.OrdinalIgnoreCase);
        return (Path.GetFullPath(image!), Path.GetFullPath(sdk!), bridge, known);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunBridge(string bridge, string workingDirectory, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = bridge,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi) ?? throw new AssertFailedException("Failed to start " + bridge);
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            Assert.Fail("Bridge timed out: " + bridge + " " + string.Join(" ", args));
        }
        process.WaitForExit();
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static void AssertCheckSucceeded((int ExitCode, string StdOut, string StdErr) r, string sdkDir)
    {
        Assert.AreEqual(0, r.ExitCode, $"stdout=[{r.StdOut}] stderr=[{r.StdErr}]");
        Assert.AreEqual("", r.StdErr, "successful --check must leave stderr empty");
        StringAssert.Contains(r.StdOut, "FLIR SDK check: OK");
        StringAssert.Contains(r.StdOut, "ThermalImageFile: Flir.Atlas.Image.ThermalImageFile");
        StringAssert.Contains(r.StdOut, "Required members: OK");
        Assert.IsTrue(Regex.IsMatch(r.StdOut, @"Assemblies scanned: \d+ \(load failures: \d+\)"), r.StdOut);
        Assert.IsTrue(r.StdOut.Contains("SDK directory: " + sdkDir, StringComparison.OrdinalIgnoreCase), "SDK directory line: " + r.StdOut);
    }

    [TestMethod]
    public void RealSdk_BridgeCheck_DefaultAndExplicitSdkDirectory_SucceedExit0()
    {
        var env = RequireEnvironment();
        using var tmp = TempDirectory.Create("realsdk-check");
        var defaultCheck = RunBridge(env.Bridge, tmp.Path, "--check");
        AssertCheckSucceeded(defaultCheck, env.Sdk);
        var explicitCheck = RunBridge(env.Bridge, tmp.Path, "--check", "--sdk-dir", env.Sdk);
        AssertCheckSucceeded(explicitCheck, env.Sdk);
    }

    [TestMethod]
    public void RealSdk_BridgeConvert_RealImage_ProducesMbtsWithPlausibleSnapshot()
    {
        var env = RequireEnvironment();
        using var tmp = TempDirectory.Create("realsdk-convert");
        string mbts = tmp.Combine("snapshot.mbts");
        var r = RunBridge(env.Bridge, tmp.Path, "--convert", env.Image, "--output", mbts, "--sdk-dir", env.Sdk);
        Assert.AreEqual(0, r.ExitCode, $"stdout=[{r.StdOut}] stderr=[{r.StdErr}]");
        Assert.AreEqual("", r.StdErr, "successful --convert must leave stderr empty");
        StringAssert.StartsWith(r.StdOut, "OK: ");
        Assert.IsTrue(File.Exists(mbts), "MBTS output missing: " + r.StdOut);
        Assert.IsTrue(new FileInfo(mbts).Length > 0);

        ThermalImageSnapshot snapshot = ThermalSnapshotBinaryCodec.ReadFromFile(mbts);
        int totalTemps = snapshot.Width * snapshot.Height;
        Assert.IsTrue(snapshot.Width > 0 && snapshot.Height > 0);
        Assert.AreEqual(totalTemps, snapshot.Temperatures.Length);
        Assert.AreEqual(totalTemps, snapshot.Temperatures.LongLength);
        Assert.IsTrue(snapshot.Temperatures.All(float.IsFinite), "all decoded temperatures must be finite Celsius values");
        Assert.IsNotNull(snapshot.RawData);
        Assert.IsTrue(snapshot.RawData.Length > 0, "real thermal raw data must be present");
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.CameraModel));
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.CameraSerialNumber));

        Assert.IsTrue(Regex.IsMatch(r.StdOut.Trim(), @"^OK: .+\.mbts \(" + snapshot.Width + "x" + snapshot.Height + @", temperatures=" + totalTemps + @", jpeg=\d+, raw=\d+\)$"),
            "bridge OK line must agree with MBTS dimensions/count: " + r.StdOut);
        int jpegLen = snapshot.VisualJpeg?.Length ?? 0;
        string expectedLinePart = $"{snapshot.Width}x{snapshot.Height}, temperatures={totalTemps}, jpeg={jpegLen}, raw={snapshot.RawData.Length})";
        StringAssert.Contains(r.StdOut, expectedLinePart);

        if (env.KnownSample)
        {
            // Independently parsed with a standalone BinaryReader: MBTS size 1,847,311; temps 307,200; raw 618,388; jpeg 0.
            Assert.AreEqual(640, snapshot.Width);
            Assert.AreEqual(480, snapshot.Height);
            Assert.AreEqual(307200, snapshot.Temperatures.Length);
            Assert.AreEqual(618388, snapshot.RawData.Length);
            Assert.IsTrue(snapshot.VisualJpeg is null || snapshot.VisualJpeg.Length == 0, "known sample has no visual JPEG");
            Assert.AreEqual("FLIR SC660", snapshot.CameraModel);
            Assert.AreEqual("404003980", snapshot.CameraSerialNumber);
            Assert.AreEqual(2013, snapshot.DateTaken.Year);
            Assert.AreEqual(5, snapshot.DateTaken.Month);
            Assert.AreEqual(9, snapshot.DateTaken.Day);
            Assert.AreEqual(0.95, snapshot.Emissivity, 1e-4);
            Assert.AreEqual(1.0, snapshot.Distance, 1e-3);
            Assert.AreEqual(20.0, snapshot.AtmosphericTemperature, 1e-2);
            Assert.AreEqual(0.5, snapshot.RelativeHumidity, 1e-4);
            Assert.AreEqual(20.0, snapshot.ReflectedTemperature, 1e-2);
            Assert.AreEqual(35.215118, snapshot.MaxTemperature, 1e-2);
            Assert.AreEqual(22.729162, snapshot.MinTemperature, 1e-2);
            Assert.AreEqual(snapshot.MinTemperature, snapshot.Temperatures.Min(), 1e-3, "Statistics.Min equals minimum decoded temperature");
            Assert.AreEqual(snapshot.MaxTemperature, snapshot.Temperatures.Max(), 1e-3, "Statistics.Max equals maximum decoded temperature");
            StringAssert.Contains(r.StdOut, "(640x480, temperatures=307200, jpeg=0, raw=618388)");
        }
    }

    [TestMethod]
    public void RealSdk_FlirBridgeReader_Read_ReturnsSnapshotForRealImage()
    {
        var env = RequireEnvironment();
        var reader = new FlirBridgeThermalImageReader(env.Bridge, env.Sdk, 120_000);
        ThermalImageSnapshot snapshot = reader.Read(env.Image);
        int total = snapshot.Width * snapshot.Height;
        Assert.IsTrue(snapshot.Width > 0 && snapshot.Height > 0);
        Assert.AreEqual(total, snapshot.Temperatures.Length);
        Assert.IsTrue(snapshot.Temperatures.All(float.IsFinite));
        Assert.IsNotNull(snapshot.RawData);
        Assert.IsTrue(snapshot.RawData.Length > 0);
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.CameraModel));
        if (env.KnownSample)
        {
            Assert.AreEqual(640, snapshot.Width);
            Assert.AreEqual(480, snapshot.Height);
            Assert.AreEqual(307200, snapshot.Temperatures.Length);
            Assert.AreEqual(618388, snapshot.RawData.Length);
            Assert.AreEqual("FLIR SC660", snapshot.CameraModel);
            Assert.AreEqual("404003980", snapshot.CameraSerialNumber);
            Assert.IsTrue(snapshot.VisualJpeg is null || snapshot.VisualJpeg.Length == 0);
        }
    }

    [TestMethod]
    public void RealSdk_FullWorkflow_StageOneThenStageTwoWithRealReader_GeneratesTwoRealDatFiles()
    {
        var env = RequireEnvironment();
        using var tmp = TempDirectory.Create("realsdk-workflow");
        string dir = tmp.Path;
        const string station = "站真实";
        var orig = PlanFixture.FullRow("REAL");
        orig[PlanCols.A] = "1";
        orig[PlanCols.B] = "单元真实";
        orig[PlanCols.C] = "真实设备";
        orig[PlanCols.D] = "DEV-REAL";
        orig[PlanCols.E] = "110kV";
        orig[PlanCols.F] = "任务真实";
        orig[PlanCols.G] = "G-REAL";
        orig[PlanCols.H] = "MP-REAL";
        orig[PlanCols.I] = "I-REAL";
        orig[PlanCols.J] = "A相";
        orig[PlanCols.K] = "real-n.jpg";
        orig[PlanCols.N] = "real-a.jpg";
        orig[PlanCols.X] = "旧结果";
        orig[PlanCols.Y] = "";
        orig[PlanCols.AB] = "";
        orig[PlanCols.AC] = "GUID-REAL";
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet s = PlanFixture.AddStation(wb, station, "2026-12-23", "SUB-REAL", "SD卡");
            PlanFixture.WriteRow(s, 7, orig);
        });
        string zipPath = tmp.Combine("巡检计划.zip");
        File.WriteAllBytes(zipPath, Fixtures.BuildZip(new[] { ("folder/真实计划.xls", xls) }));

        var stage1 = new RoutingConverterService().GenerateRouteXml(zipPath);
        Assert.IsTrue(stage1.Success, stage1.ErrorMessage ?? "");
        var route = RouteXmlCodec.Load(stage1.RouteXmlPath!);
        Assert.AreEqual(1, route.Substations.Count);
        var dev = route.Substations[0].Subtasks[0].Units[0].Devices[0];
        Assert.AreEqual("真实设备", dev.Name);
        Assert.AreEqual("MP-REAL", dev.MeasurementPart);
        Assert.AreEqual("real-n.jpg", dev.NormalImage);
        Assert.AreEqual("real-a.jpg", dev.AbnormalImage);
        Assert.AreEqual(7, dev.RowNumber);

        string siteDir = tmp.Combine("DCIM", station);
        Directory.CreateDirectory(siteDir);
        File.Copy(env.Image, Path.Combine(siteDir, "real-n.jpg"), overwrite: true);
        File.Copy(env.Image, Path.Combine(siteDir, "real-a.jpg"), overwrite: true);

        var reader = new FlirBridgeThermalImageReader(env.Bridge, env.Sdk, 120_000);
        var service = new RoutingConverterService(reader, () => StageTwoHelpers.FixedClock);
        var stage2 = service.GenerateDatFiles(dir);

        Assert.IsTrue(stage2.Success, stage2.ErrorMessage ?? "");
        Assert.IsNull(stage2.ErrorMessage);
        Assert.AreEqual(2, stage2.GeneratedDatFiles.Count, "normal + abnormal image for the device yield two .dat files");
        Assert.AreEqual("真实计划.xls", Path.GetFileName(stage2.WorkbookPath));
        Assert.AreEqual(tmp.Combine("真实计划.zip"), stage2.OutputZipPath);
        var dats = stage2.GeneratedDatFiles;
        Assert.AreEqual("real-n.dat", dats[0].DatFileName);
        Assert.AreEqual(false, dats[0].IsAbnormalImage);
        Assert.AreEqual("real-a.dat", dats[1].DatFileName);
        Assert.AreEqual(true, dats[1].IsAbnormalImage);
        Assert.AreEqual("真实设备", dats[0].DeviceName);
        Assert.AreEqual("真实设备", dats[1].DeviceName);
        Assert.AreEqual(tmp.Combine("DCIM", station, "real-n.dat"), dats[0].DatPath);
        Assert.AreEqual(tmp.Combine("DCIM", station, "real-a.dat"), dats[1].DatPath);
        Assert.IsFalse(stage2.Messages.Any(m => m.Level == ConversionLogLevel.Warning), "expected no warnings for real sample workflow");

        byte[] datN = File.ReadAllBytes(dats[0].DatPath);
        byte[] datA = File.ReadAllBytes(dats[1].DatPath);
        foreach (var (dat, label) in new[] { (datN, "real-n.dat"), (datA, "real-a.dat") })
        {
            Assert.IsTrue(dat.Length > 1024 + 36);
            Assert.AreEqual(dat.Length, Bits.I32(dat, 0), label + " total length");
            Assert.AreEqual(dat.Length - 512 - 36, Bits.I32(dat, 513), label + " inner length");
            Assert.AreEqual(StageTwoHelpers.FixedClockNumber, Bits.I64(dat, 8), label + " generated timestamp");
            int width = Bits.I32(dat, 850);
            int height = Bits.I32(dat, 854);
            int jpegLen = Bits.I32(dat, 858);
            int rawLen = Bits.I32(dat, 862);
            Assert.AreEqual(0, jpegLen, "sample has no visual JPEG");
            Assert.AreEqual(rawLen, dat.Length - 1024 - width * height * 4 - jpegLen - 36, label + " raw length from total");
            Assert.AreEqual(width * height * 4 + rawLen + 1024 + 36, dat.Length, label + " formula 1024+temps+jpeg+raw+36");
            Assert.AreEqual(IndependentCrc32.Compute(dat.AsSpan(0, dat.Length - 4)), Bits.U32(dat, dat.Length - 4), label + " CRC last 4 bytes");
            Assert.AreEqual("真实设备", Encoding.Unicode.GetString(dat, 526, 128).TrimEnd('\0'), label + " inner DeviceName");
            Assert.AreEqual("真实设备 A相", Encoding.Unicode.GetString(dat, 686, 128).TrimEnd('\0'), label + " inner label C + space + J");
            Assert.AreEqual("MP-REAL", Encoding.ASCII.GetString(dat, 814, 32).TrimEnd('\0'), label + " inner MeasurementPointId");
            Assert.AreEqual("SUB-REAL", Encoding.ASCII.GetString(dat, 144, 32).TrimEnd('\0'), label + " outer SubstationId from D5");
            Assert.AreEqual(station, Encoding.Unicode.GetString(dat, 16, 128).TrimEnd('\0'), label + " outer SubstationName");
            Assert.AreEqual((byte)4, dat[525], label + " category 4 because route abnormalimage is non-empty");
            Assert.AreEqual(0xFF, dat[176]);
            Assert.AreEqual(4294967296.0f, Bits.F32(dat, 177));
            Assert.AreEqual(9.0f, Bits.F32(dat, 282));
            int count = width * height;
            Assert.AreEqual(count, (dat.Length - 1024 - jpegLen - rawLen - 36) / 4);
            int finite = 0;
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                float temp = Bits.F32(dat, 1024 + i * 4);
                if (float.IsFinite(temp)) { finite++; if (temp < min) min = temp; if (temp > max) max = temp; }
            }
            Assert.AreEqual(count, finite, label + " all temperatures finite");
            if (env.KnownSample)
            {
                Assert.AreEqual(640, width);
                Assert.AreEqual(480, height);
                Assert.AreEqual(618388, rawLen);
                Assert.AreEqual(1848248, dat.Length, label + " expected byte length 1,848,248");
                Assert.AreEqual("FLIR SC660", Encoding.Unicode.GetString(dat, 214, 32).TrimEnd('\0'), label + " camera model");
                Assert.AreEqual("404003980", Encoding.ASCII.GetString(dat, 250, 32).TrimEnd('\0'), label + " serial");
                Assert.AreEqual(20130509202223000L, Bits.I64(dat, 517), label + " DateTaken decimal yyyyMMddHHmmssfff from real image");
                Assert.AreEqual(22.729162f, min, 0.01f, label + " min temperature");
                Assert.AreEqual(35.21512f, max, 0.01f, label + " max temperature");
                Assert.AreEqual(0.95f, Bits.F32(dat, 866), 1e-4f);
                Assert.AreEqual(1.0f, Bits.F32(dat, 870), 1e-3f);
                Assert.AreEqual(20.0f, Bits.F32(dat, 874), 1e-2f);
                Assert.AreEqual((byte)50, dat[878], label + " humidity 0.5 -> 50");
                Assert.AreEqual(20.0f, Bits.F32(dat, 879), 1e-2f);
                Assert.AreEqual(35.21512f, Bits.F32(dat, 883), 1e-2f);
                Assert.AreEqual(22.729162f, Bits.F32(dat, 887), 1e-2f);
            }
        }
        Assert.IsTrue(datN.Length > 1_800_000);

        var outWb = Fixtures.LoadWorkbook(File.ReadAllBytes(stage2.WorkbookPath!));
        ISheet sh = outWb.GetSheet(station)!;
        StageTwoHelpers.AssertRow29(sh, 7, orig, "original row unchanged");
        var expectedCopy = StageTwoHelpers.CloneWith(orig,
            (PlanCols.K, "real-n.jpg"), (PlanCols.Y, "real-n.dat"),
            (PlanCols.N, "real-a.jpg"), (PlanCols.AB, "real-a.dat"), (PlanCols.X, "异常"));
        StageTwoHelpers.AssertRow29(sh, 8, expectedCopy, "copy row with dat names and abnormal result");
        StageTwoHelpers.AssertBlankRows(sh, 9, 2);
        Assert.AreEqual("SD卡", Fixtures.ReadText(sh, 4, PlanCols.AC));

        byte[] zipBytes = File.ReadAllBytes(stage2.OutputZipPath!);
        var entries = Fixtures.ReadZip(zipBytes);
        var names = entries.Select(e => e.Name).ToList();
        CollectionAssert.Contains(names, "route.xml");
        CollectionAssert.Contains(names, "真实计划.xls");
        CollectionAssert.Contains(names, "红外测温检测-附件/" + station + "/real-n.dat");
        CollectionAssert.Contains(names, "红外测温检测-附件/" + station + "/real-a.dat");
        CollectionAssert.Contains(names, "红外测温检测-附件/" + station + "/real-n.jpg");
        CollectionAssert.Contains(names, "红外测温检测-附件/" + station + "/real-a.jpg");
        CollectionAssert.AreEqual(File.ReadAllBytes(dats[0].DatPath), entries.Single(e => e.Name.EndsWith("/real-n.dat")).Data);
        CollectionAssert.AreEqual(File.ReadAllBytes(dats[1].DatPath), entries.Single(e => e.Name.EndsWith("/real-a.dat")).Data);
        foreach (var e in Fixtures.ReadCentralDirectory(zipBytes))
        {
            Assert.AreEqual(0, e.Flags & 0x0800, "CP936 names no UTF8 flag: " + e.Name);
            Assert.AreEqual(8, e.Method, "Deflate: " + e.Name);
        }
    }
}
