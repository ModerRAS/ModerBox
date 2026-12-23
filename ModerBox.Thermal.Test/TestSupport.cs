using ModerBox.Thermal.Models;

namespace ModerBox.Thermal.Test;

internal sealed class TempDirectory : IDisposable {
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ModerBox.Thermal.Test", Guid.NewGuid().ToString("N"));

    public TempDirectory() { Directory.CreateDirectory(Path); }

    public void Dispose() {
        try { Directory.Delete(Path, true); } catch { /* 测试清理尽力而为 */ }
    }
}

internal static class TestRecords {
    public static ThermalRecord Create(string deviceName = "设备A", string deviceId = "ID-1", double thermal = 42.5, string voltageLevel = "交流220kV") => new() {
        Id = 1,
        IntervalName = "间隔一",
        DeviceName = deviceName,
        DeviceId = deviceId,
        VoltageLevel = voltageLevel,
        DetectionPointId = "点-01",
        MeasurementImage = $"{deviceName}.jpg",
        Thermal = thermal,
        NormalCorrespondingPointTemperature = ThermalRecord.MissingValue,
        Emissivity = ThermalRecord.MissingValue,
        AmbientTemperature = 20,
        TemperatureRise = ThermalRecord.MissingValue,
        Distance = ThermalRecord.MissingValue,
        LoadCurrent = ThermalRecord.MissingValue,
    };
}
