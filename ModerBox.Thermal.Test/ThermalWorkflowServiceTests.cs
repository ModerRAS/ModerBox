using ModerBox.Thermal.Models;
using ModerBox.Thermal.Services;

namespace ModerBox.Thermal.Test;

[TestClass]
public sealed class ThermalWorkflowServiceTests {
    [TestMethod]
    public void Merge_PrefersDeviceIdThenName_KeepsLastDuplicateKey_AndProcessesMatchedRows() {
        var s1 = TestRecords.Create("N1", "ID1", 10, "交流500kV"); s1.MeasurementImage = "s1.jpg";
        var s2 = TestRecords.Create("N2", "ID2", 20); s2.MeasurementImage = "s2.jpg";
        var s3 = TestRecords.Create("N1", "ID3", 30, "交流1000kV"); s3.MeasurementImage = "s3.jpg";
        var t1 = new ThermalRecord { DeviceId = "ID1", DeviceName = "不同名" };
        var t2 = new ThermalRecord { DeviceId = "不存在", DeviceName = "N2" };
        var t3 = new ThermalRecord { DeviceId = "不存在", DeviceName = "N1" };
        var t4 = new ThermalRecord { DeviceId = "无", DeviceName = "无" };

        var result = ThermalWorkflowService.Merge([s1, s2, s3], [t1, t2, t3, t4]);

        CollectionAssert.AreEqual(new[] { "s1.jpg", "s2.jpg", "s3.jpg" }, result.Records.Select(r => r.MeasurementImage).ToArray());
        Assert.AreEqual(1, result.UnmatchedTargets.Count);
        Assert.AreEqual("无", result.UnmatchedTargets[0].DeviceId);
        Assert.AreEqual(6d, result.Records[0].Distance);
        Assert.AreEqual(9d, result.Records[2].Distance);
        Assert.AreEqual(ThermalRecord.MissingValue, s1.Distance, "Merge 不应改源行");
    }

    [TestMethod]
    public void FixMissingFields_UsesSourceIdentityAndMissingMeasurements_AndReportsUnmatched() {
        var sourceA = TestRecords.Create("设备A", "SRC-ID-1"); sourceA.Id = 1; sourceA.IntervalName = "原间隔";
        sourceA.VoltageLevel = "交流1000kV"; sourceA.DetectionPointId = "原测点";
        var sourceLast = TestRecords.Create("设备A", "SRC-ID-2"); sourceLast.Id = 2; sourceLast.IntervalName = "后来的间隔";
        sourceLast.VoltageLevel = "交流500kV"; sourceLast.DetectionPointId = "后测点";
        var missing = new ThermalRecord {
            Id = 99, IntervalName = "处理间隔", DeviceName = "设备A", DeviceId = "MISS-ID",
            VoltageLevel = "交流220kV", DetectionPointId = "新测点", MeasurementImage = "m.jpg",
            Thermal = 50, NormalCorrespondingPointTemperature = 40, Emissivity = 0.91,
            AmbientTemperature = 20, TemperatureRise = 30, Distance = 77, LoadCurrent = 8,
        };
        var orphan = TestRecords.Create("孤儿设备", "孤儿ID");

        var result = ThermalWorkflowService.FixMissingFields([sourceA, sourceLast], [missing, orphan]);

        Assert.AreEqual(1, result.Matched.Count);
        var merged = result.Matched[0];
        Assert.AreEqual(2d, merged.Id);
        Assert.AreEqual("后来的间隔", merged.IntervalName);
        Assert.AreEqual("设备A", merged.DeviceName);
        Assert.AreEqual("SRC-ID-2", merged.DeviceId);
        Assert.AreEqual("交流500kV", merged.VoltageLevel);
        Assert.AreEqual("后测点", merged.DetectionPointId);
        Assert.AreEqual("m.jpg", merged.MeasurementImage);
        Assert.AreEqual(50d, merged.Thermal);
        Assert.AreEqual(40d, merged.NormalCorrespondingPointTemperature);
        Assert.AreEqual(0.91, merged.Emissivity);
        Assert.AreEqual(20d, merged.AmbientTemperature);
        Assert.AreEqual(30d, merged.TemperatureRise);
        Assert.AreEqual(77d, merged.Distance, "fix_missing_field 本身不跑 Process");
        Assert.AreEqual(8d, merged.LoadCurrent);
        Assert.AreEqual(1, result.Unmatched.Count);
        Assert.AreEqual("孤儿设备", result.Unmatched[0].DeviceName);
        Assert.AreEqual(99d, missing.Id, "不得改入参");
    }

    [TestMethod]
    public void Rebuild_ProcessesAfterFixMissingFields() {
        var source = TestRecords.Create("设备A", "SRC-ID-1", voltageLevel: "交流1000kV");
        var missing = new ThermalRecord {
            DeviceName = "设备A", DeviceId = "MISS-ID", MeasurementImage = "m.jpg", Thermal = 50,
            NormalCorrespondingPointTemperature = ThermalRecord.MissingValue,
            AmbientTemperature = 20, TemperatureRise = ThermalRecord.MissingValue,
            Emissivity = ThermalRecord.MissingValue, Distance = 77, LoadCurrent = ThermalRecord.MissingValue,
        };

        var result = ThermalWorkflowService.Rebuild([source], [missing]);

        Assert.AreEqual(1, result.Matched.Count);
        Assert.AreEqual(9d, result.Matched[0].Distance);
        Assert.AreEqual(50d, result.Matched[0].NormalCorrespondingPointTemperature);
        Assert.AreEqual(30d, result.Matched[0].TemperatureRise);
        Assert.AreEqual(0.9, result.Matched[0].Emissivity);
        Assert.AreEqual(0d, result.Matched[0].LoadCurrent);
    }

    [TestMethod]
    public void Repatch_FindsFirstMatchingDeviceIdInLibrary_AndReportsStillMissing() {
        var oA = TestRecords.Create("设备A", "A");
        var oB = TestRecords.Create("设备B", "B"); oB.VoltageLevel = "交流500kV";
        var oC = TestRecords.Create("设备C", "C");
        var oD = TestRecords.Create("设备D", "D");
        var existingA = TestRecords.Create("设备A", "A", 11);
        var libB1 = TestRecords.Create("设备B", "B", 21); libB1.VoltageLevel = "交流500kV"; libB1.MeasurementImage = "b-first.jpg";
        var libB2 = TestRecords.Create("设备B", "B", 22);
        var libC = TestRecords.Create("设备C", "C", 31);

        var library = new List<ThermalDataset> {
            new() { ImagePath = "dir1", Records = [libB1] },
            new() { ImagePath = "dir2", Records = [libB2, libC] },
        };

        var result = ThermalWorkflowService.Repatch([oA, oB, oC, oD], [existingA], library);

        CollectionAssert.AreEqual(new[] { "A", "B", "C" }, result.Records.Select(r => r.DeviceId).ToArray());
        Assert.AreEqual(1, result.StillMissing.Count);
        Assert.AreEqual("D", result.StillMissing[0].DeviceId);
        Assert.AreEqual(2, result.Patches.Count);
        Assert.AreEqual("dir1", result.Patches[0].ImagePath);
        Assert.AreEqual("b-first.jpg", result.Patches[0].Record.MeasurementImage);
        Assert.AreEqual("dir2", result.Patches[1].ImagePath);
        Assert.AreEqual(6d, result.Records[1].Distance);
        Assert.AreEqual(21d, result.Records[1].Thermal);
        Assert.AreEqual(31d, result.Records[2].Thermal);
        Assert.AreEqual(ThermalRecord.MissingValue, oB.Distance);
        Assert.AreEqual("设备B.jpg", libB2.MeasurementImage, "不得修改库记录");
    }

    [TestMethod]
    public void CopyRepatchImages_CopiesFromEachDatasetImagePath() {
        using var temp = new TempDirectory();
        var dir1 = Path.Combine(temp.Path, "d1"); var dir2 = Path.Combine(temp.Path, "d2"); var target = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(dir1); Directory.CreateDirectory(dir2);
        File.WriteAllText(Path.Combine(dir1, "b.jpg"), "B-data");
        File.WriteAllText(Path.Combine(dir2, "c.jpg"), "C-data");
        var patches = new ThermalRepatchResult([], [], [
            new(new ThermalRecord { DeviceId = "B", MeasurementImage = "b.jpg" }, dir1),
            new(new ThermalRecord { DeviceId = "C", MeasurementImage = "c.jpg" }, dir2),
        ]);

        var copied = ThermalWorkflowService.CopyRepatchImages(patches, target);

        Assert.AreEqual(2, copied);
        Assert.AreEqual("B-data", File.ReadAllText(Path.Combine(target, "b.jpg")));
        Assert.AreEqual("C-data", File.ReadAllText(Path.Combine(target, "c.jpg")));
    }

    [TestMethod]
    public void Recompute_ReprocessesEveryRowWithoutMutatingInput() {
        var withThermal = TestRecords.Create("设备A", "A", 40); withThermal.VoltageLevel = "直流500kV";
        withThermal.AmbientTemperature = 20; withThermal.NormalCorrespondingPointTemperature = 5;
        withThermal.TemperatureRise = 1; withThermal.Emissivity = 0.8; withThermal.LoadCurrent = 3;
        var noThermal = TestRecords.Create("设备B", "B", ThermalRecord.MissingValue);
        noThermal.NormalCorrespondingPointTemperature = 5; noThermal.TemperatureRise = 1; noThermal.AmbientTemperature = 20;

        var result = ThermalWorkflowService.Recompute([withThermal, noThermal]);

        Assert.AreEqual(40d, result[0].NormalCorrespondingPointTemperature);
        Assert.AreEqual(20d, result[0].TemperatureRise);
        Assert.AreEqual(9d, result[0].Distance);
        Assert.AreEqual(0.8, result[0].Emissivity);
        Assert.AreEqual(3d, result[0].LoadCurrent);
        Assert.AreEqual(5d, result[1].NormalCorrespondingPointTemperature);
        Assert.AreEqual(1d, result[1].TemperatureRise);
        Assert.AreEqual(0.9, result[1].Emissivity);
        Assert.AreEqual(0d, result[1].LoadCurrent);
        Assert.AreEqual(5d, withThermal.NormalCorrespondingPointTemperature);
        Assert.AreEqual(1d, withThermal.TemperatureRise);
    }

    [TestMethod]
    public void Compare_ReportsNewMissingAndOldExtraByDeviceIdInSourceOrder() {
        var oldRows = new[] { TestRecords.Create("A", "A"), TestRecords.Create("B", "B"), TestRecords.Create("C", "C", voltageLevel: "交流500kV") };
        var newRows = new[] { TestRecords.Create("B", "B"), TestRecords.Create("D", "D"), TestRecords.Create("E", "E") };

        var result = ThermalWorkflowService.Compare(oldRows, newRows);

        CollectionAssert.AreEqual(new[] { "D", "E" }, result.Missing.Select(r => r.DeviceId).ToArray());
        CollectionAssert.AreEqual(new[] { "A", "C" }, result.Extra.Select(r => r.DeviceId).ToArray());
        Assert.AreEqual(6d, result.Extra[1].Distance);
        Assert.AreEqual(3d, result.Missing[0].Distance);
    }

    [TestMethod]
    public void GetRenameReferences_SanitizesOnlyFourChars_AndBuildsTargetFromDeviceName() {
        var record = TestRecords.Create("X/Y\\Z?W*:<>|", "A");
        record.MeasurementImage = "a/b\\c?d*e:f.jpg";

        var reference = ThermalWorkflowService.GetRenameReferences([record]).Single();

        Assert.AreEqual("abcde:f.jpg", reference.SourceImageName);
        Assert.AreEqual("XYZW:<>|.jpg", reference.TargetImageName);
        Assert.IsFalse(reference.IsSame);
        Assert.AreEqual("a/b\\c?d*e:f.jpg", record.MeasurementImage);
    }

    [TestMethod]
    public void ApplyRenameToRecords_UpdatesMeasurementImageOnly() {
        var record = TestRecords.Create("设备A", "A"); record.MeasurementImage = "old/x.jpg";

        var updated = ThermalWorkflowService.ApplyRenameToRecords([record]).Single();

        Assert.AreEqual("设备A.jpg", updated.MeasurementImage);
        Assert.AreEqual("old/x.jpg", record.MeasurementImage);
        Assert.AreEqual(record.Thermal, updated.Thermal);
        Assert.AreEqual(record.DeviceId, updated.DeviceId);
    }

    [TestMethod]
    public void RenameImages_CopiesFromSourceImageNameToDeviceName_AndUpdatesRows() {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "src"); var target = Path.Combine(temp.Path, "dst");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "old.jpg"), "image-bytes");
        var record = TestRecords.Create("新/名", "A"); record.MeasurementImage = "old.jpg";

        var updated = ThermalWorkflowService.RenameImages([record], source, target);

        Assert.AreEqual("新名.jpg", updated[0].MeasurementImage);
        Assert.AreEqual("image-bytes", File.ReadAllText(Path.Combine(target, "新名.jpg")));
        Assert.IsFalse(File.Exists(Path.Combine(target, "old.jpg")));
        Assert.AreEqual("old.jpg", record.MeasurementImage);
    }

    [TestMethod]
    public void ListImages_NaturalNumericOrder_NonRecursiveJpgAndJpegOnly() {
        using var temp = new TempDirectory();
        foreach (var name in new[] { "img10.jpeg", "img2.JPG", "img1.jpg", "img02.jpg", "note.png", "img3.JPEG" }) {
            File.WriteAllText(Path.Combine(temp.Path, name), name);
        }
        Directory.CreateDirectory(Path.Combine(temp.Path, "sub"));
        File.WriteAllText(Path.Combine(temp.Path, "sub", "img0.jpg"), "nested");

        var names = ThermalFileNames.ListImages(temp.Path).Select(Path.GetFileName).ToArray();

        CollectionAssert.AreEqual(new[] { "img1.jpg", "img02.jpg", "img2.JPG", "img3.JPEG", "img10.jpeg" }, names);
        Assert.ThrowsExactly<DirectoryNotFoundException>(() => ThermalFileNames.ListImages(Path.Combine(temp.Path, "missing")));
    }

    [TestMethod]
    public void Convert_CopiesPairsReadsTemperatureFillsAndWritesProcessedWorkbook() {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "src"); var target = Path.Combine(temp.Path, "dst");
        Directory.CreateDirectory(source);
        var img2 = Path.Combine(source, "img2.jpg"); var img10 = Path.Combine(source, "img10.jpg");
        File.WriteAllText(img2, "source-2"); File.WriteAllText(img10, "source-10");
        var sorted = ThermalFileNames.ListImages(source);

        var r1 = TestRecords.Create("设备1", "A", 10); r1.MeasurementImage = "target-1.jpg"; r1.NormalCorrespondingPointTemperature = ThermalRecord.MissingValue;
        var r2 = TestRecords.Create("设备2", "B", 12.5); r2.MeasurementImage = "target-2.jpg"; r2.VoltageLevel = "交流1000kV";

        var readPaths = new List<string>();
        ThermalReading Provider(string path) {
            readPaths.Add(path);
            return path == img2
                ? new ThermalReading(true, 36.789, ThermalReadingSource.Spot)
                : ThermalReading.Failed("no temperature");
        }

        var result = ThermalWorkflowService.Convert([r1, r2], sorted, target, Provider);

        CollectionAssert.AreEqual(sorted.ToArray(), readPaths);
        Assert.AreEqual("source-2", File.ReadAllText(Path.Combine(target, "target-1.jpg")));
        Assert.AreEqual("source-10", File.ReadAllText(Path.Combine(target, "target-2.jpg")));
        Assert.AreEqual(36.79, result.Records[0].Thermal);
        Assert.AreEqual(36.79, result.Records[0].NormalCorrespondingPointTemperature);
        Assert.AreEqual(3d, result.Records[0].Distance);
        Assert.AreEqual(12.5, result.Records[1].Thermal, "读取失败时保留原值");
        Assert.AreEqual(9d, result.Records[1].Distance);
        Assert.AreEqual(1, result.Failures.Count);
        Assert.AreEqual(img10, result.Failures[0].SourceImage);
        Assert.AreEqual("no temperature", result.Failures[0].ErrorMessage);
        Assert.AreEqual(Path.Combine(target, "表格数据.xlsx"), result.OutputPath);

        var written = ThermalExcelService.ReadRecords(result.OutputPath);
        Assert.AreEqual(2, written.Count);
        Assert.AreEqual(36.79, written[0].Thermal);
        Assert.AreEqual(36.79, written[0].NormalCorrespondingPointTemperature);
        Assert.AreEqual(12.5, written[1].Thermal);
        Assert.AreEqual(9d, written[1].Distance);
    }
    [TestMethod]
    public void Convert_CountMismatch_ThrowsLegacyWorkflowException() {
        using var temp = new TempDirectory();
        var ex = Assert.ThrowsExactly<ThermalWorkflowException>(() =>
            ThermalWorkflowService.Convert([TestRecords.Create()], [], temp.Path, _ => ThermalReading.Failed("x")));
        Assert.AreEqual("选择的文件数目不对应", ex.Message);
    }

    [TestMethod]
    public void ConvertByDeviceName_CopiesWithSanitizedDeviceNameUpdatesMeasurementImageAndFillsTemperature() {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "src"); var target = Path.Combine(temp.Path, "dst");
        Directory.CreateDirectory(source);
        var one = Path.Combine(source, "1.jpg"); var two = Path.Combine(source, "2.jpg");
        File.WriteAllText(one, "one"); File.WriteAllText(two, "two");
        var r1 = TestRecords.Create("设备/A", "A"); r1.MeasurementImage = "original-1.jpg";
        var r2 = TestRecords.Create("设备B", "B"); r2.MeasurementImage = "original-2.jpg";

        var result = ThermalWorkflowService.ConvertByDeviceName([r1, r2], [one, two], target,
            path => path == one ? new ThermalReading(true, 40.004, ThermalReadingSource.ImageMaximum) : new ThermalReading(true, 20.5, ThermalReadingSource.Spot));

        Assert.AreEqual("one", File.ReadAllText(Path.Combine(target, "设备A.jpg")));
        Assert.AreEqual("two", File.ReadAllText(Path.Combine(target, "设备B.jpg")));
        Assert.AreEqual("设备A.jpg", result.Records[0].MeasurementImage);
        Assert.AreEqual("设备B.jpg", result.Records[1].MeasurementImage);
        Assert.AreEqual(40d, result.Records[0].Thermal);
        Assert.AreEqual(20.5, result.Records[1].Thermal);
        Assert.AreEqual(0, result.Failures.Count);
        var written = ThermalExcelService.ReadRecords(result.OutputPath);
        Assert.AreEqual("设备A.jpg", written[0].MeasurementImage);
        Assert.AreEqual(40d, written[0].Thermal);
    }

    [TestMethod]
    public void ThermalStore_ImportData_AppendsAndUsesLegacySnakeCaseJsonSchema() {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "data.json");
        Assert.AreEqual(0, ThermalStore.Load(path).Datasets.Count);
        Assert.IsFalse(File.Exists(path));

        var first = TestRecords.Create("设备A", "A", 30);
        ThermalStore.ImportData("D:\\imgs1", [first], path);
        ThermalStore.ImportData("D:\\imgs2", [TestRecords.Create("设备B", "B", 40)], path);

        var store = ThermalStore.Load(path);
        Assert.AreEqual(2, store.Datasets.Count);
        Assert.AreEqual("D:\\imgs1", store.Datasets[0].ImagePath);
        Assert.AreEqual("设备A", store.Datasets[0].Records[0].DeviceName);
        Assert.AreEqual(30d, store.Datasets[0].Records[0].Thermal);

        var json = File.ReadAllText(path);
        StringAssert.Contains(json, "\"datas\"");
        StringAssert.Contains(json, "\"image_path\"");
        StringAssert.Contains(json, "\"excel_datas\"");
        StringAssert.Contains(json, "\"measurement_image\"");
        StringAssert.Contains(json, "\"normal_corresponding_point_temperature\"");
    }

    [TestMethod]
    public void ThermalStore_Load_ReadsLegacyDataJson() {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "old-data.json");
        File.WriteAllText(path, """
            {"datas":[{"image_path":"oldimgs","excel_datas":[{"id":1,"interval_name":"间隔","device_name":"设备","device_id":"OLD-1","voltage_level":"交流220kV","detection_point_id":"P","measurement_image":"a.jpg","thermal":30.0,"normal_corresponding_point_temperature":-99999.0,"emissivity":0.9,"ambient_temperature":20.0,"temperature_rise":10.0,"distance":3.0,"load_current":1.0}]}]}
            """);

        var store = ThermalStore.Load(path);

        Assert.AreEqual(1, store.Datasets.Count);
        Assert.AreEqual("OLD-1", store.Datasets[0].Records[0].DeviceId);
        Assert.AreEqual(30d, store.Datasets[0].Records[0].Thermal);
        Assert.AreEqual("间隔", store.Datasets[0].Records[0].IntervalName);
    }
}
