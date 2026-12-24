using ModerBox.Flir;


namespace ModerBox.Flir.Test;

[TestClass]
public sealed class FlirThermalImageTests {
    private static readonly ushort[] Values4x2 = [12000, 13000, 14000, 15000, 16000, 17000, 18000, 19000];

    private static string WriteJpeg(TempDirectory temp, byte[] jpeg, string name = "synthetic.jpg") {
        var path = Path.Combine(temp.Path, name);
        File.WriteAllBytes(path, jpeg);
        return path;
    }

    private static double Expected(double raw, FlirCameraInfo camera) {
        Assert.IsTrue(FlirTemperatureConverter.TryConvertToCelsius(raw, camera, out var temperature), $"raw={raw} 换算失败");
        return Math.Round(temperature, 2, MidpointRounding.AwayFromZero);
    }

    [TestMethod]
    public void T660CompactArea_UsesAreaMaximumInsideGeometry_NotGlobalMaximum() {
        using var temp = new TempDirectory();
        var values = Enumerable.Repeat((ushort)12000, 48).ToArray();
        values[1 * 8 + 2] = 17000; // 区域内次高温
        values[2 * 8 + 4] = 18000; // 区域内最高温
        values[5 * 8 + 7] = 20000; // 区域外的全图最高温，不应采用
        var measurement = FlirSyntheticBuilder.BuildT660CompactMeasurement(area: true, 2, 1, 4, 3);
        var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(values, 8, 6), measurement));

        var image = FlirThermalImage.Load(path);

        Assert.AreEqual(1, image.Measurements.Count);
        Assert.AreEqual(FlirMeasurementKind.Area, image.Measurements[0].Kind);
        CollectionAssert.AreEqual(new ushort[] { 2, 1, 4, 3 }, image.Measurements[0].Parameters);
        Assert.IsTrue(image.TryGetAreaRectangle(out var x, out var y, out var width, out var height));
        Assert.AreEqual((2, 1, 4, 3), (x, y, width, height));
        Assert.IsFalse(image.TryGetSpotPixel(out _, out _));

        var reading = image.ResolveReading();
        Assert.IsTrue(reading.Success);
        Assert.AreEqual(FlirTemperatureSource.AreaMaximum, reading.Source);
        Assert.AreEqual(Expected(18000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
    }

    [TestMethod]
    public void T660CompactSpot_ParsesGeometryAndUsesSpotPixel() {
        using var temp = new TempDirectory();
        var measurement = FlirSyntheticBuilder.BuildT660CompactMeasurement(area: false, 2, 1);
        var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(Values4x2, 4, 2), measurement));

        var image = FlirThermalImage.Load(path);

        Assert.AreEqual(1, image.Measurements.Count);
        Assert.AreEqual(FlirMeasurementKind.Spot, image.Measurements[0].Kind);
        CollectionAssert.AreEqual(new ushort[] { 2, 1 }, image.Measurements[0].Parameters);
        Assert.IsTrue(image.TryGetSpotPixel(out var x, out var y));
        Assert.AreEqual((2, 1), (x, y));
        var reading = image.ResolveReading();
        Assert.AreEqual(FlirTemperatureSource.Spot, reading.Source);
        Assert.AreEqual(Expected(18000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
    }

    [TestMethod]
    public void T660DetailedAreas_ParsesAllLabelsAndUsesFirstAreaMaximum() {
        using var temp = new TempDirectory();
        var values = Enumerable.Repeat((ushort)12000, 48).ToArray();
        values[1 * 8 + 2] = 16000; // 第一区域最高
        values[3 * 8 + 6] = 20000; // 第二区域最高，屏显次条不应覆盖第一条
        var measurement = FlirSyntheticBuilder.BuildT660DetailedAreaMeasurements(("Ar1", 1, 1, 2, 2), ("Ar2", 5, 1, 2, 2));
        var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(values, 8, 6), measurement));

        var image = FlirThermalImage.Load(path);

        Assert.AreEqual(2, image.Measurements.Count);
        Assert.AreEqual("Ar1", image.Measurements[0].Label);
        Assert.AreEqual("Ar2", image.Measurements[1].Label);
        Assert.AreEqual(FlirMeasurementKind.Area, image.Measurements[0].Kind);
        CollectionAssert.AreEqual(new ushort[] { 1, 1, 2, 2 }, image.Measurements[0].Parameters);
        CollectionAssert.AreEqual(new ushort[] { 5, 1, 2, 2 }, image.Measurements[1].Parameters);
        var reading = image.ResolveReading();
        Assert.AreEqual(FlirTemperatureSource.AreaMaximum, reading.Source);
        Assert.AreEqual(Expected(16000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
    }

    [TestMethod]
    public void T660AreaWithZeroSize_IsNotUsableAndFallsBackToImageMaximum() {
        using var temp = new TempDirectory();
        var measurement = FlirSyntheticBuilder.BuildT660CompactMeasurement(area: true, 1, 1, 0, 2);
        var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(Values4x2, 4, 2), measurement));

        var image = FlirThermalImage.Load(path);

        Assert.IsFalse(image.TryGetAreaRectangle(out _, out _, out _, out _));
        var reading = image.ResolveReading();
        Assert.AreEqual(FlirTemperatureSource.ImageMaximum, reading.Source);
        Assert.AreEqual(Expected(19000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
    }

    [TestMethod]
    public void Load_WithMeasurementInfoSpot_UsesSpotPixelAndParsesCameraInfo() {
        using var temp = new TempDirectory();
        var measurement = FlirSyntheticBuilder.BuildMeasurementInfo((1, [1, 1], "Spot"));
        var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(Values4x2, 4, 2), measurement));

        var image = FlirThermalImage.Load(path);

        Assert.AreEqual(4, image.Width);
        Assert.AreEqual(2, image.Height);
        CollectionAssert.AreEqual(Values4x2, image.RawValues);
        Assert.AreEqual(0.95, image.CameraInfo.Emissivity, 1e-4);
        Assert.AreEqual(1d, image.CameraInfo.ObjectDistance, 1e-4);
        Assert.AreEqual(293.15, image.CameraInfo.AtmosphericTemperature, 0.01);
        Assert.AreEqual(17837.531, image.CameraInfo.PlanckR1, 0.01);
        Assert.AreEqual(1450.4, image.CameraInfo.PlanckB, 0.01);
        Assert.AreEqual(1d, image.CameraInfo.PlanckF, 1e-6);
        Assert.AreEqual(-1143d, image.CameraInfo.PlanckO);
        Assert.AreEqual(0.012332781, image.CameraInfo.PlanckR2, 1e-7);
        Assert.AreEqual("TESTCAM", image.CameraInfo.CameraModel);
        Assert.AreEqual(2748, image.CameraInfo.RawValueRangeMin);
        Assert.AreEqual(49673, image.CameraInfo.RawValueRangeMax);
        Assert.AreEqual(1, image.Measurements.Count);
        Assert.AreEqual(1, image.Measurements[0].RawType);
        CollectionAssert.AreEqual(new ushort[] { 1, 1 }, image.Measurements[0].Parameters);
        Assert.AreEqual("Spot", image.Measurements[0].Label);

        var reading = image.ResolveReading();

        Assert.IsTrue(reading.Success);
        Assert.AreEqual(FlirTemperatureSource.Spot, reading.Source);
        Assert.AreEqual(Expected(17000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
        Assert.AreNotEqual(Expected(19000, image.CameraInfo), reading.TemperatureCelsius);

        var viaTry = FlirThermalImage.TryReadTemperature(path);
        Assert.IsTrue(viaTry.Success);
        Assert.AreEqual(reading.TemperatureCelsius, viaTry.TemperatureCelsius);
        Assert.AreEqual(FlirTemperatureSource.Spot, viaTry.Source);
    }

    [TestMethod]
    public void Load_PngWithAllFilterTypes_DecodesRawValues() {
        using var temp = new TempDirectory();
        var values = new ushort[25];
        for (var i = 0; i < values.Length; i++) values[i] = (ushort)(100 + i * 977 + (i % 3) * 13);
        var raw = FlirSyntheticBuilder.BuildRawDataPng(values, 5, 5, rowFilters: [0, 1, 2, 3, 4]);
        var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(raw));

        var image = FlirThermalImage.Load(path);

        Assert.AreEqual(5, image.Width);
        Assert.AreEqual(5, image.Height);
        CollectionAssert.AreEqual(values, image.RawValues);
    }

    [TestMethod]
    public void Load_WithoutMeasurements_FallsBackToConvertedImageMaximum_ForPngTiffAndRaw() {
        var values = new ushort[] { 15000, 15500, 16000, 18000, 20000, 16500 };
        var rawPayloads = new[] {
            FlirSyntheticBuilder.BuildRawDataPng(values, 3, 2, rowFilters: [3, 4]),
            FlirSyntheticBuilder.BuildRawDataTiff(values, 3, 2),
            FlirSyntheticBuilder.BuildRawDataRaw(values, 3, 2),
        };

        foreach (var raw in rawPayloads) {
            using var temp = new TempDirectory();
            var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(raw));
            var image = FlirThermalImage.Load(path);

            Assert.AreEqual(3, image.Width);
            Assert.AreEqual(2, image.Height);
            CollectionAssert.AreEqual(values, image.RawValues);
            var reading = image.ResolveReading();
            Assert.IsTrue(reading.Success);
            Assert.AreEqual(FlirTemperatureSource.ImageMaximum, reading.Source);
            Assert.AreEqual(Expected(20000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
        }
    }

    [TestMethod]
    public void Load_MultiSegmentApp1Fff_IsConcatenated() {
        using var temp = new TempDirectory();
        var measurement = FlirSyntheticBuilder.BuildMeasurementInfo((1, [2, 1], "HOT"));
        var jpeg = FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(Values4x2, 4, 2), measurement, chunkSize: 37);
        var flirSegmentCount = 0;
        for (var i = 0; i + 5 < jpeg.Length; i++) {
            if (jpeg[i] == (byte)'F' && jpeg[i + 1] == (byte)'L' && jpeg[i + 2] == (byte)'I' && jpeg[i + 3] == (byte)'R' && jpeg[i + 4] == 0) flirSegmentCount++;
        }
        Assert.IsTrue(flirSegmentCount > 1, $"夹具应跨多个 APP1 段，实际 {flirSegmentCount}");
        var path = WriteJpeg(temp, jpeg);

        var image = FlirThermalImage.Load(path);

        CollectionAssert.AreEqual(Values4x2, image.RawValues);
        Assert.IsNotEmpty(image.RawFffData);
        Assert.AreEqual((byte)'F', image.RawFffData[0]);
        Assert.AreEqual((byte)0, image.RawFffData[3]);
        Assert.IsNull(image.DateTaken);
        Assert.AreEqual(string.Empty, image.CameraInfo.SerialNumber);
        var reading = image.ResolveReading();
        Assert.AreEqual(FlirTemperatureSource.Spot, reading.Source);
        Assert.AreEqual(Expected(18000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
    }

    [TestMethod]
    public void Load_ExifDateTakenAndCameraSerial_AreExposedAsUnspecifiedMetadata() {
        using var temp = new TempDirectory();
        var camera = FlirSyntheticBuilder.BuildCameraInfo("FLIR SC660", "404003980");
        var jpeg = FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(Values4x2, 4, 2),
            cameraInfo: camera, exifDateTaken: "2013:05:09 20:22:23");
        var path = WriteJpeg(temp, jpeg);

        var image = FlirThermalImage.Load(path);

        Assert.AreEqual("FLIR SC660", image.CameraInfo.CameraModel);
        Assert.AreEqual("404003980", image.CameraInfo.SerialNumber);
        Assert.AreEqual(new DateTime(2013, 5, 9, 20, 22, 23), image.DateTaken);
        Assert.AreEqual(DateTimeKind.Unspecified, image.DateTaken!.Value.Kind);
        CollectionAssert.AreEqual(Values4x2, image.RawValues);
        Assert.IsTrue(image.RawFffData.Length > 0 && image.RawFffData[0] == (byte)'F');
    }

    [TestMethod]
    public void TryGetSpotPixel_CoordinatesInEmbeddedDimensions_AreScaledToRawDimensions() {
        using var temp = new TempDirectory();
        var measurement = FlirSyntheticBuilder.BuildMeasurementInfo((1, [6, 2], "Scaled"));
        var jpeg = FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(Values4x2, 4, 2), measurement, embeddedWidth: 8, embeddedHeight: 4);
        var path = WriteJpeg(temp, jpeg);

        var image = FlirThermalImage.Load(path);

        Assert.AreEqual(8, image.EmbeddedWidth);
        Assert.AreEqual(4, image.EmbeddedHeight);
        Assert.IsTrue(image.TryGetSpotPixel(out var x, out var y));
        Assert.AreEqual(3, x);
        Assert.AreEqual(1, y);
        var reading = image.ResolveReading();
        Assert.AreEqual(FlirTemperatureSource.Spot, reading.Source);
        Assert.AreEqual(Expected(19000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
    }

    [TestMethod]
    public void ResolveReading_SpotOutsideAllBounds_FallsBackToImageMaximum() {
        using var temp = new TempDirectory();
        var measurement = FlirSyntheticBuilder.BuildMeasurementInfo((1, [99, 99], "Bad"));
        var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(Values4x2, 4, 2), measurement));

        var image = FlirThermalImage.Load(path);

        Assert.IsFalse(image.TryGetSpotPixel(out _, out _));
        var reading = image.ResolveReading();
        Assert.IsTrue(reading.Success);
        Assert.AreEqual(FlirTemperatureSource.ImageMaximum, reading.Source);
        Assert.AreEqual(Expected(19000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
    }

    [TestMethod]
    public void ParseMeasurements_MultipleTools_PreservesParamsAndLabel_AndSpotUsesFirstSpot() {
        using var temp = new TempDirectory();
        var measurement = FlirSyntheticBuilder.BuildMeasurementInfo(
            (2, [0, 0, 2, 1], "AREA"),
            (1, [2, 1], "HOT"),
            (8, [15000], "DIFF"));
        var path = WriteJpeg(temp, FlirSyntheticBuilder.BuildJpeg(FlirSyntheticBuilder.BuildRawDataPng(Values4x2, 4, 2), measurement));

        var image = FlirThermalImage.Load(path);

        Assert.AreEqual(3, image.Measurements.Count);
        Assert.AreEqual(2, image.Measurements[0].RawType);
        CollectionAssert.AreEqual(new ushort[] { 0, 0, 2, 1 }, image.Measurements[0].Parameters);
        Assert.AreEqual("AREA", image.Measurements[0].Label);
        Assert.AreEqual(1, image.Measurements[1].RawType);
        CollectionAssert.AreEqual(new ushort[] { 2, 1 }, image.Measurements[1].Parameters);
        Assert.AreEqual("HOT", image.Measurements[1].Label);
        Assert.AreEqual(8, image.Measurements[2].RawType);
        CollectionAssert.AreEqual(new ushort[] { 15000 }, image.Measurements[2].Parameters);
        Assert.AreEqual("DIFF", image.Measurements[2].Label);
        var reading = image.ResolveReading();
        Assert.AreEqual(FlirTemperatureSource.Spot, reading.Source);
        Assert.AreEqual(Expected(18000, image.CameraInfo), reading.TemperatureCelsius, 1e-9);
    }

    [TestMethod]
    public void TryReadTemperature_NonFlirOrMissingFile_ReturnsFailureWithReason() {
        using var temp = new TempDirectory();
        var notFlir = WriteJpeg(temp, [0xFF, 0xD8, 0xFF, 0xD9], "visible.jpg");

        var reading = FlirThermalImage.TryReadTemperature(notFlir);

        Assert.IsFalse(reading.Success);
        Assert.AreEqual(FlirTemperatureSource.None, reading.Source);
        StringAssert.Contains(reading.ErrorMessage, "FLIR");
        Assert.ThrowsExactly<FlirFormatException>(() => FlirThermalImage.Load(notFlir));

        var missing = Path.Combine(temp.Path, "missing.jpg");
        var missingReading = FlirThermalImage.TryReadTemperature(missing);
        Assert.IsFalse(missingReading.Success);
        Assert.IsNotNull(missingReading.ErrorMessage);
        Assert.IsTrue(double.IsNaN(missingReading.TemperatureCelsius));
    }
}
