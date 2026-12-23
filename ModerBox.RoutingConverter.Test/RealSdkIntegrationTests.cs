using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

/// <summary>
/// Opt-in integration tests against a real, locally authorized FLIR SDK installation and a real
/// radiometric thermal JPEG. They are skipped (Inconclusive) unless both environment variables are set:
/// MODERBOX_FLIR_REAL_IMAGE = readable radiometric .jpg/.jpeg path;
/// MODERBOX_FLIR_REAL_SDK_DIR = installed FLIR SDK directory. No sample or SDK binary is committed.
/// The real bridge is the copy built into this test project's flir-bridge/ output.
/// </summary>
[TestClass]
[TestCategory("RequiresLocalFlirSdk")]
public sealed class RealSdkIntegrationTests
{
    private const string ImageEnv = "MODERBOX_FLIR_REAL_IMAGE";
    private const string SdkEnv = "MODERBOX_FLIR_REAL_SDK_DIR";

    private static (string ImagePath, string SdkDirectory) RequireEnvironment()
    {
        string? imagePath = Environment.GetEnvironmentVariable(ImageEnv);
        string? sdkDirectory = Environment.GetEnvironmentVariable(SdkEnv);
        if (string.IsNullOrWhiteSpace(imagePath) || string.IsNullOrWhiteSpace(sdkDirectory))
            Assert.Inconclusive($"Opt-in real-SDK integration test: set {ImageEnv} and {SdkEnv}.");
        Assert.IsTrue(File.Exists(imagePath), $"Real radiometric image not found: {imagePath}");
        Assert.IsTrue(Directory.Exists(sdkDirectory), $"FLIR SDK directory not found: {sdkDirectory}");
        return (imagePath, sdkDirectory);
    }

    private static FlirBridgeThermalImageReader CreateRealReader(string sdkDirectory)
    {
        string bridge = Path.Combine(AppContext.BaseDirectory, FlirBridgeThermalImageReader.BridgeRelativeDirectory, FlirBridgeThermalImageReader.BridgeFileName);
        Assert.IsTrue(File.Exists(bridge), "test output is missing the built bridge: " + bridge);
        return new FlirBridgeThermalImageReader(bridgeExecutablePath: bridge, sdkDirectory: sdkDirectory, timeoutMilliseconds: FlirBridgeThermalImageReader.DefaultTimeoutMilliseconds);
    }

    [TestMethod]
    public void Read_RealRadiometricJpeg_UsesInstalledSdkAndReturnsCompleteThermalSnapshot()
    {
        var (imagePath, sdkDirectory) = RequireEnvironment();
        var reader = CreateRealReader(sdkDirectory);

        ThermalImageSnapshot snapshot = reader.Read(imagePath);

        // Keep these checks image-independent: any radiometric JPEG accepted by the installed SDK may be supplied.
        Assert.IsTrue(snapshot.Width > 0 && snapshot.Height > 0, "real image dimensions");
        Assert.AreEqual((long)snapshot.Width * snapshot.Height, snapshot.Temperatures.Length, "one extracted temperature per pixel");
        Assert.IsTrue(snapshot.Temperatures.All(x => float.IsFinite(x)), "real temperatures must be finite Celsius values");
        float actualMin = snapshot.Temperatures.Min();
        float actualMax = snapshot.Temperatures.Max();
        Assert.AreEqual(actualMax, snapshot.MaxTemperature, 0.001, "SDK max must agree with the extracted matrix");
        Assert.AreEqual(actualMin, snapshot.MinTemperature, 0.001, "SDK min must agree with the extracted matrix");
        Assert.IsTrue(snapshot.MaxTemperature >= snapshot.MinTemperature && snapshot.MinTemperature > -273.15f && snapshot.MaxTemperature < 10000f, "plausible Celsius range");
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.CameraModel), "real camera model");
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.CameraSerialNumber), "real camera serial number");
        Assert.IsTrue(snapshot.Emissivity > 0 && snapshot.Emissivity <= 1, "real emissivity setting");
        Assert.IsTrue(snapshot.Distance >= 0, "real distance setting");
        Assert.IsTrue(snapshot.RelativeHumidity >= 0 && snapshot.RelativeHumidity <= 1, "real relative humidity setting");
        Assert.IsTrue(snapshot.AtmosphericTemperature > -273.15 && snapshot.ReflectedTemperature > -273.15, "plausible atmospheric/reflected Celsius settings");
        Assert.IsTrue(snapshot.DateTaken.Year >= 1990, "real capture timestamp");
        Assert.IsTrue(snapshot.RawData.Length > 0, "real FLIR GetData bytes");
        CollectionAssert.AreEqual(new byte[] { 0x46, 0x46, 0x46, 0x00 }, snapshot.RawData.Take(4).ToArray(), "FLIR raw data signature");
        if (snapshot.VisualJpeg is { Length: > 0 })
        {
            CollectionAssert.AreEqual(new byte[] { 0xFF, 0xD8 }, snapshot.VisualJpeg.Take(2).ToArray(), "optional visual JPEG must start with SOI");
        }

        // The extracted snapshot must also survive the public MBTS intermediate-format round trip.
        using var buffer = new MemoryStream();
        ThermalSnapshotBinaryCodec.WriteTo(buffer, snapshot);
        buffer.Position = 0;
        ThermalImageSnapshot decoded = ThermalSnapshotBinaryCodec.ReadFrom(buffer);
        Assert.AreEqual(snapshot.Width, decoded.Width);
        Assert.AreEqual(snapshot.Height, decoded.Height);
        Assert.AreEqual(snapshot.CameraModel, decoded.CameraModel);
        Assert.AreEqual(snapshot.RawData.Length, decoded.RawData.Length);
        CollectionAssert.AreEqual(snapshot.Temperatures, decoded.Temperatures);
    }

    [TestMethod]
    public void PlanZipInDocumentedFormat_EndToEndWithRealSdk_GeneratesDatFilesBackfillsWorkbookAndPackagesZip()
    {
        var (imagePath, sdkDirectory) = RequireEnvironment();
        using var tmp = TempDirectory.Create("real-sdk-e2e");
        string dir = tmp.Path;
        const string station = "真实格式站A";
        string stationDir = Path.Combine(dir, "DCIM", station);

        // Build a format-faithful plan workbook: cover sheet skipped; station sheet carries fixed J3/AC4/D5,
        // header row 6, and 29-column data rows from row 7. Input ZIP nests the .xls below one folder.
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet sheet = PlanFixture.AddStation(wb, station, "2026-12-23", "SUB-REAL-01", "SD卡");
            PlanFixture.WriteRow(sheet, 7, PlanFixture.Row(
                (PlanCols.A, "1"), (PlanCols.B, "主线"), (PlanCols.C, "真实设备一"), (PlanCols.D, "DEV-001"),
                (PlanCols.E, "10kV"), (PlanCols.F, "巡检"), (PlanCols.G, "开关柜"), (PlanCols.H, "MP-REAL-01"),
                (PlanCols.I, "标准图一"), (PlanCols.J, "母排"), (PlanCols.K, "n-real.jpg"), (PlanCols.AC, "GUID-REAL-01"))!);
            PlanFixture.WriteRow(sheet, 8, PlanFixture.Row(
                (PlanCols.A, "2"), (PlanCols.B, "主线"), (PlanCols.C, "真实设备二"), (PlanCols.D, "DEV-002"),
                (PlanCols.E, "10kV"), (PlanCols.F, "巡检"), (PlanCols.G, "开关柜"), (PlanCols.H, "MP-REAL-02"),
                (PlanCols.I, "标准图二"), (PlanCols.J, "母排"), (PlanCols.N, "a-real.jpg"), (PlanCols.AC, "GUID-REAL-02"))!);
        });
        string inputZip = Path.Combine(dir, "冬检计划.zip");
        File.WriteAllBytes(inputZip, Fixtures.BuildZip(new[] { ("计划目录/巡检计划.xls", xls) }));

        // Stage 1: plan ZIP -> route.xml, backup ZIP, DCIM directories.
        RouteGenerationResult stage1 = new RoutingConverterService().GenerateRouteXml(inputZip);
        Assert.IsTrue(stage1.Success, stage1.ErrorMessage ?? "stage1 failed");
        Assert.AreEqual("巡检计划.xls", stage1.SourceXlsEntryName);
        Assert.IsTrue(File.Exists(stage1.RouteXmlPath));
        Assert.IsTrue(File.Exists(stage1.BackupZipPath));
        RoutingListDocument route = RouteXmlCodec.Load(stage1.RouteXmlPath!);
        Assert.AreEqual("1", route.Version);
        Assert.AreEqual("巡检计划.xls", route.SourceXls);
        RouteDevice[] devices = route.Substations.Single().Subtasks.Single().Units.Single().Devices.ToArray();
        Assert.AreEqual(2, devices.Length);
        Assert.AreEqual(7, devices[0].RowNumber);
        Assert.AreEqual(8, devices[1].RowNumber);
        Assert.AreEqual("n-real.jpg", devices[0].NormalImage);
        Assert.AreEqual("a-real.jpg", devices[1].AbnormalImage);
        string routeXmlOnDisk = File.ReadAllText(stage1.RouteXmlPath!);
        Assert.IsFalse(routeXmlOnDisk.Contains("DeviceId", StringComparison.Ordinal), "route.xml must not contain DeviceId");

        // Camera/inspection writeback is represented by the real image files referenced by the plan names.
        Directory.CreateDirectory(stationDir);
        string normalImagePath = Path.Combine(stationDir, "n-real.jpg");
        string abnormalImagePath = Path.Combine(stationDir, "a-real.jpg");
        File.Copy(imagePath, normalImagePath, overwrite: true);
        File.Copy(imagePath, abnormalImagePath, overwrite: true);

        // Read once directly to obtain the real expected numbers for validating the generated binary .dat.
        var reader = CreateRealReader(sdkDirectory);
        ThermalImageSnapshot expected = reader.Read(normalImagePath);
        DateTime fixedTime = new(2026, 12, 23, 19, 30, 0, DateTimeKind.Local);
        DatGenerationResult stage2 = new RoutingConverterService(reader, () => fixedTime).GenerateDatFiles(dir);
        Assert.IsTrue(stage2.Success, (stage2.ErrorMessage ?? "stage2 failed") + " | logs: " + string.Join(" ; ", stage2.Messages.Select(m => m.ToString())));
        Assert.AreEqual(stage1.BackupZipPath, stage2.OriginalZipPath);
        Assert.AreEqual(Path.Combine(dir, "巡检计划.xls"), stage2.WorkbookPath);
        Assert.AreEqual(Path.Combine(dir, "巡检计划.zip"), stage2.OutputZipPath);
        Assert.AreEqual(2, stage2.GeneratedDatFiles.Count, "one normal and one abnormal .dat from real SDK reads");
        CollectionAssert.AreEqual(new[] { "n-real.dat", "a-real.dat" }, stage2.GeneratedDatFiles.Select(g => g.DatFileName).ToArray());
        Assert.IsFalse(stage2.GeneratedDatFiles[0].IsAbnormalImage);
        Assert.IsTrue(stage2.GeneratedDatFiles[1].IsAbnormalImage);
        Assert.AreEqual(Array.Empty<string>(), stage2.Messages.Where(m => m.Level == ConversionLogLevel.Error).Select(m => m.Message).ToArray());

        // Validate real binary output length, headers, raw FLIR payload and CRC against the actual snapshot.
        int expectedVisualLength = expected.VisualJpeg?.Length ?? 0;
        int expectedInnerLength = 512 + expected.Temperatures.Length * 4 + expectedVisualLength + expected.RawData.Length;
        int expectedTotalLength = 512 + expectedInnerLength + 36;
        foreach (GeneratedDatFile generated in stage2.GeneratedDatFiles)
        {
            byte[] dat = File.ReadAllBytes(generated.DatPath);
            Assert.AreEqual(expectedTotalLength, dat.Length, generated.DatFileName + " total size from real temperature/raw bytes");
            Assert.AreEqual(expectedTotalLength, Bits.I32(dat, 0), "outer total length field");
            Assert.AreEqual(expectedInnerLength, Bits.I32(dat, 513), "inner block length field starts after marker 0x71 at .dat offset 512");
            int payload = 1024;
            int firstBits = Bits.I32(dat, payload);
            Assert.AreEqual(expected.Temperatures[0], BitConverter.Int32BitsToSingle(firstBits), "first real Celsius sample");
            int actualMinBits = Bits.I32(dat, payload + (Array.IndexOf(expected.Temperatures, expected.Temperatures.Min())) * 4);
            int actualMaxBits = Bits.I32(dat, payload + (Array.IndexOf(expected.Temperatures, expected.Temperatures.Max())) * 4);
            Assert.AreEqual(expected.MinTemperature, BitConverter.Int32BitsToSingle(actualMinBits), 0.001);
            Assert.AreEqual(expected.MaxTemperature, BitConverter.Int32BitsToSingle(actualMaxBits), 0.001);
            int rawOffset = payload + expected.Temperatures.Length * 4 + expectedVisualLength;
            Assert.IsTrue(dat.AsSpan(rawOffset, expected.RawData.Length).SequenceEqual(expected.RawData), "real FLIR GetData bytes must be embedded verbatim");
            Assert.AreEqual(IndependentCrc32.Compute(dat.AsSpan(0, dat.Length - 4)), (uint)Bits.I32(dat, dat.Length - 4), "independent CRC-32 over all but last four bytes");
        }

        // Check the backfilled working workbook and attachment ZIP from the real end-to-end run.
        IWorkbook resultWorkbook = Fixtures.LoadWorkbook(File.ReadAllBytes(stage2.WorkbookPath!));
        ISheet resultSheet = resultWorkbook.GetSheet(station)!;
        Assert.IsNotNull(resultSheet);
        Assert.AreEqual("正常", Fixtures.ReadText(resultSheet, 8, PlanCols.X), "copy of original row 7 (normal-only)");
        Assert.AreEqual("n-real.dat", Fixtures.ReadText(resultSheet, 8, PlanCols.Y));
        Assert.AreEqual("异常", Fixtures.ReadText(resultSheet, 10, PlanCols.X), "copy of original row 8 (abnormal-only)");
        Assert.AreEqual("a-real.dat", Fixtures.ReadText(resultSheet, 10, PlanCols.AB));
        Assert.AreEqual("n-real.jpg", Fixtures.ReadText(resultSheet, 7, PlanCols.K), "original row 7 remains in place");
        Assert.AreEqual("a-real.jpg", Fixtures.ReadText(resultSheet, 9, PlanCols.N), "original row 8 remains in place");

        var entries = Fixtures.ReadZip(File.ReadAllBytes(stage2.OutputZipPath!));
        Assert.IsTrue(entries.Any(e => e.Name == "route.xml"));
        Assert.IsTrue(entries.Any(e => e.Name == "巡检计划.xls"));
        var normalDat = entries.Single(e => e.Name == $"红外测温检测-附件/{station}/n-real.dat");
        var abnormalDat = entries.Single(e => e.Name == $"红外测温检测-附件/{station}/a-real.dat");
        CollectionAssert.AreEqual(File.ReadAllBytes(stage2.GeneratedDatFiles[0].DatPath), normalDat.Data);
        CollectionAssert.AreEqual(File.ReadAllBytes(stage2.GeneratedDatFiles[1].DatPath), abnormalDat.Data);
    }
}
