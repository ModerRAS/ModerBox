using System.Buffers.Binary;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.Flir;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

/// <summary>
/// Opt-in real radiometric JPEG check for the pure managed path. Unlike RealSdkIntegrationTests it needs only
/// MODERBOX_FLIR_REAL_IMAGE (no SDK installed and no Windows bridge). Skips Inconclusive when the image is absent.
/// </summary>
[TestClass]
[TestCategory("RequiresLocalFlirImage")]
public sealed class RealManagedIntegrationTests
{
    private const string ImageEnv = "MODERBOX_FLIR_REAL_IMAGE";

    private static string RequireImage()
    {
        var path = Environment.GetEnvironmentVariable(ImageEnv);
        if (string.IsNullOrWhiteSpace(path)) Assert.Inconclusive($"Opt-in real managed-FLIR test: set {ImageEnv} to a readable radiometric JPEG.");
        Assert.IsTrue(File.Exists(path), $"Real radiometric image not found: {path}");
        return path;
    }

    [TestMethod]
    public void Read_RealRadiometricJpeg_UsesManagedUpstreamLibraryWithoutSdk()
    {
        var path = RequireImage();
        var snapshot = new FlirManagedThermalImageReader().Read(path);
        var parsed = FlirThermalImage.Load(path);

        Assert.IsTrue(snapshot.Width > 0 && snapshot.Height > 0);
        Assert.AreEqual(parsed.Width, snapshot.Width);
        Assert.AreEqual(parsed.Height, snapshot.Height);
        Assert.AreEqual((long)snapshot.Width * snapshot.Height, snapshot.Temperatures.Length);
        Assert.IsTrue(snapshot.Temperatures.All(float.IsFinite), "managed temperatures must be finite Celsius values");
        Assert.AreEqual(snapshot.Temperatures.Max(), snapshot.MaxTemperature);
        Assert.AreEqual(snapshot.Temperatures.Min(), snapshot.MinTemperature);
        Assert.IsTrue(snapshot.MaxTemperature >= snapshot.MinTemperature && snapshot.MinTemperature > -273.15f && snapshot.MaxTemperature < 10000f);

        var model = FlirRadiometricModel.TryCreate(parsed.CameraInfo);
        Assert.IsNotNull(model);
        for (var i = 0; i < parsed.RawValues.Length; i++)
        {
            Assert.IsTrue(model!.TryConvert(parsed.RawValues[i], out var celsius), $"upstream model rejected pixel {i}");
            Assert.AreEqual((float)celsius, snapshot.Temperatures[i], $"managed adapter kept upstream temperature at pixel {i}");
        }

        Assert.AreEqual(parsed.CameraInfo.CameraModel, snapshot.CameraModel);
        Assert.AreEqual(parsed.CameraInfo.SerialNumber, snapshot.CameraSerialNumber);
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.CameraModel), "real camera model parsed from CameraInfo");
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.CameraSerialNumber), "real camera serial parsed from CameraInfo");
        Assert.AreEqual(parsed.DateTaken ?? DateTime.MinValue, snapshot.DateTaken);
        Assert.AreNotEqual(DateTime.MinValue, snapshot.DateTaken, "real EXIF capture timestamp parsed");
        Assert.AreEqual(DateTimeKind.Unspecified, snapshot.DateTaken.Kind);
        Assert.AreEqual(parsed.CameraInfo.Emissivity, snapshot.Emissivity, 1e-9);
        Assert.AreEqual(parsed.CameraInfo.ObjectDistance, snapshot.Distance, 1e-9);
        Assert.AreEqual(parsed.CameraInfo.AtmosphericTemperature - 273.15, snapshot.AtmosphericTemperature, 1e-3);
        Assert.AreEqual(parsed.CameraInfo.ReflectedApparentTemperature - 273.15, snapshot.ReflectedTemperature, 1e-3);
        Assert.AreEqual(parsed.CameraInfo.RelativeHumidity, snapshot.RelativeHumidity, 1e-9);
        Assert.IsNull(snapshot.VisualJpeg, "the read-only upstream library does not extract a Fusion visual image");

        var rawFff = parsed.RawFffData;
        Assert.IsTrue(rawFff.Length > 0 && rawFff[0] == (byte)'F' && rawFff[3] == 0);
        var bigEndian = BinaryPrimitives.ReadUInt32BigEndian(rawFff.AsSpan(0x14, 4)) is >= 100 and < 200;
        if (bigEndian)
        {
            var jpeg = File.ReadAllBytes(path);
            var segments = CountFlirSegments(jpeg);
            Assert.IsTrue(segments > 0);
            Assert.AreEqual(rawFff.Length + segments * 8, snapshot.RawData.Length, "observed SDK GetData layout adds one 8-byte zero slot per FLIR APP1 segment");
            Assert.AreEqual((uint)100, BinaryPrimitives.ReadUInt32LittleEndian(snapshot.RawData.AsSpan(0x14, 4)));
            Assert.AreEqual(1u, BinaryPrimitives.ReadUInt32LittleEndian(snapshot.RawData.AsSpan(0x24, 4)));
            Assert.IsTrue(snapshot.RawData.AsSpan(rawFff.Length).IndexOfAnyExcept((byte)0) < 0);
        }
        else
        {
            CollectionAssert.AreEqual(rawFff, snapshot.RawData, "little-endian source is intentionally preserved without unverified normalization");
        }
    }

    [TestMethod]
    public void PlanZipInDocumentedFormat_EndToEndWithManagedReader_GeneratesDatFilesBackfillsWorkbookAndPackagesZip()
    {
        var imagePath = RequireImage();
        using var tmp = TempDirectory.Create("real-managed-e2e");
        string dir = tmp.Path;
        const string station = "托管格式站A";
        string stationDir = Path.Combine(dir, "DCIM", station);
        byte[] xls = Fixtures.CreateWorkbook(false, wb =>
        {
            PlanFixture.AddCover(wb);
            ISheet sheet = PlanFixture.AddStation(wb, station, "2026-12-23", "SUB-MGD-01", "SD卡");
            PlanFixture.WriteRow(sheet, 7, PlanFixture.Row(
                (PlanCols.A, "1"), (PlanCols.B, "主线"), (PlanCols.C, "托管设备一"), (PlanCols.D, "DEV-M01"),
                (PlanCols.E, "10kV"), (PlanCols.F, "巡检"), (PlanCols.G, "开关柜"), (PlanCols.H, "MP-MGD-01"),
                (PlanCols.I, "标准图一"), (PlanCols.J, "母排"), (PlanCols.K, "n-managed.jpg"), (PlanCols.AC, "GUID-MGD-01"))!);
            PlanFixture.WriteRow(sheet, 8, PlanFixture.Row(
                (PlanCols.A, "2"), (PlanCols.B, "主线"), (PlanCols.C, "托管设备二"), (PlanCols.D, "DEV-M02"),
                (PlanCols.E, "10kV"), (PlanCols.F, "巡检"), (PlanCols.G, "开关柜"), (PlanCols.H, "MP-MGD-02"),
                (PlanCols.I, "标准图二"), (PlanCols.J, "母排"), (PlanCols.N, "a-managed.jpg"), (PlanCols.AC, "GUID-MGD-02"))!);
        });
        string inputZip = Path.Combine(dir, "冬检计划.zip");
        File.WriteAllBytes(inputZip, Fixtures.BuildZip(new[] { ("计划目录/巡检计划.xls", xls) }));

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
        Assert.AreEqual("n-managed.jpg", devices[0].NormalImage);
        Assert.AreEqual("a-managed.jpg", devices[1].AbnormalImage);
        string routeXmlOnDisk = File.ReadAllText(stage1.RouteXmlPath!);
        Assert.IsFalse(routeXmlOnDisk.Contains("DeviceId", StringComparison.Ordinal), "route.xml must not contain DeviceId");

        Directory.CreateDirectory(stationDir);
        string normalImagePath = Path.Combine(stationDir, "n-managed.jpg");
        string abnormalImagePath = Path.Combine(stationDir, "a-managed.jpg");
        File.Copy(imagePath, normalImagePath, overwrite: true);
        File.Copy(imagePath, abnormalImagePath, overwrite: true);

        var reader = new FlirManagedThermalImageReader();
        ThermalImageSnapshot expected = reader.Read(normalImagePath);
        DateTime fixedTime = new(2026, 12, 23, 19, 30, 0, DateTimeKind.Local);
        DatGenerationResult stage2 = new RoutingConverterService(reader, () => fixedTime).GenerateDatFiles(dir);
        Assert.IsTrue(stage2.Success, (stage2.ErrorMessage ?? "stage2 failed") + " | logs: " + string.Join(" ; ", stage2.Messages.Select(m => m.ToString())));
        Assert.AreEqual(stage1.BackupZipPath, stage2.OriginalZipPath);
        Assert.AreEqual(Path.Combine(dir, "巡检计划.xls"), stage2.WorkbookPath);
        Assert.AreEqual(Path.Combine(dir, "巡检计划.zip"), stage2.OutputZipPath);
        Assert.AreEqual(2, stage2.GeneratedDatFiles.Count, "one normal and one abnormal .dat from managed reads");
        CollectionAssert.AreEqual(new[] { "n-managed.dat", "a-managed.dat" }, stage2.GeneratedDatFiles.Select(g => g.DatFileName).ToArray());
        Assert.IsFalse(stage2.GeneratedDatFiles[0].IsAbnormalImage);
        Assert.IsTrue(stage2.GeneratedDatFiles[1].IsAbnormalImage);
        Assert.AreEqual(Array.Empty<string>(), stage2.Messages.Where(m => m.Level == ConversionLogLevel.Error).Select(m => m.Message).ToArray());

        int expectedVisualLength = expected.VisualJpeg?.Length ?? 0;
        int expectedInnerLength = 512 + expected.Temperatures.Length * 4 + expectedVisualLength + expected.RawData.Length;
        int expectedTotalLength = 512 + expectedInnerLength + 36;
        foreach (GeneratedDatFile generated in stage2.GeneratedDatFiles)
        {
            byte[] dat = File.ReadAllBytes(generated.DatPath);
            Assert.AreEqual(expectedTotalLength, dat.Length, generated.DatFileName + " total size from managed temperature/raw bytes");
            Assert.AreEqual(expectedTotalLength, Bits.I32(dat, 0), "outer total length field");
            Assert.AreEqual(expectedInnerLength, Bits.I32(dat, 513), "inner block length field starts after marker 0x71 at .dat offset 512");
            int payload = 1024;
            int firstBits = Bits.I32(dat, payload);
            Assert.AreEqual(expected.Temperatures[0], BitConverter.Int32BitsToSingle(firstBits), "first managed Celsius sample");
            int actualMinBits = Bits.I32(dat, payload + (Array.IndexOf(expected.Temperatures, expected.Temperatures.Min())) * 4);
            int actualMaxBits = Bits.I32(dat, payload + (Array.IndexOf(expected.Temperatures, expected.Temperatures.Max())) * 4);
            Assert.AreEqual(expected.MinTemperature, BitConverter.Int32BitsToSingle(actualMinBits));
            Assert.AreEqual(expected.MaxTemperature, BitConverter.Int32BitsToSingle(actualMaxBits));
            int rawOffset = payload + expected.Temperatures.Length * 4 + expectedVisualLength;
            Assert.IsTrue(dat.AsSpan(rawOffset, expected.RawData.Length).SequenceEqual(expected.RawData), "managed SDK-style raw bytes embedded verbatim");
            Assert.AreEqual(IndependentCrc32.Compute(dat.AsSpan(0, dat.Length - 4)), (uint)Bits.I32(dat, dat.Length - 4), "independent CRC-32 over all but last four bytes");
        }

        IWorkbook resultWorkbook = Fixtures.LoadWorkbook(File.ReadAllBytes(stage2.WorkbookPath!));
        ISheet resultSheet = resultWorkbook.GetSheet(station)!;
        Assert.IsNotNull(resultSheet);
        Assert.AreEqual("正常", Fixtures.ReadText(resultSheet, 8, PlanCols.X));
        Assert.AreEqual("n-managed.dat", Fixtures.ReadText(resultSheet, 8, PlanCols.Y));
        Assert.AreEqual("异常", Fixtures.ReadText(resultSheet, 10, PlanCols.X));
        Assert.AreEqual("a-managed.dat", Fixtures.ReadText(resultSheet, 10, PlanCols.AB));

        var entries = Fixtures.ReadZip(File.ReadAllBytes(stage2.OutputZipPath!));
        Assert.IsTrue(entries.Any(e => e.Name == "route.xml"));
        Assert.IsTrue(entries.Any(e => e.Name == "巡检计划.xls"));
        var normalDat = entries.Single(e => e.Name == $"红外测温检测-附件/{station}/n-managed.dat");
        var abnormalDat = entries.Single(e => e.Name == $"红外测温检测-附件/{station}/a-managed.dat");
        CollectionAssert.AreEqual(File.ReadAllBytes(stage2.GeneratedDatFiles[0].DatPath), normalDat.Data);
        CollectionAssert.AreEqual(File.ReadAllBytes(stage2.GeneratedDatFiles[1].DatPath), abnormalDat.Data);
    }

    private static int CountFlirSegments(byte[] jpeg)
    {
        var count = 0;
        var i = 2;
        while (i + 4 <= jpeg.Length)
        {
            if (jpeg[i] != 0xFF) { i++; continue; }
            var marker = jpeg[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { i += 2; continue; }
            if (marker == 0xD9) break;
            var length = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (length < 2 || i + 2L + length > jpeg.Length) break;
            if (marker == 0xE1 && length - 2 >= 8 && jpeg.AsSpan(i + 4, 5).SequenceEqual("FLIR\0"u8)) count++;
            i += 2 + length;
            if (marker == 0xDA) break;
        }
        return count;
    }
}
