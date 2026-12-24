using ModerBox.RoutingConverter;

namespace ModerBox.RoutingConverter.Test;

/// <summary>Deterministic in-memory thermal reader injected through the public IThermalImageReader boundary.</summary>
internal sealed class FakeThermalReader : IThermalImageReader
{
    public List<string> Calls { get; } = new();
    public HashSet<string> ThrowFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> NullFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> InvalidSnapshotFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Func<string, ThermalImageSnapshot>? SnapshotFactory { get; set; }

    public static ThermalImageSnapshot MakeSnapshot() => new()
    {
        Width = 2,
        Height = 2,
        Temperatures = new[] { 1.5f, 2.5f, 3.5f, 4.5f },
        DateTaken = new DateTime(2026, 11, 22, 10, 20, 30, 456, DateTimeKind.Unspecified),
        CameraModel = "FLIR T540",
        CameraSerialNumber = "SN-001",
        Emissivity = 0.95,
        Distance = 12.5,
        AtmosphericTemperature = 20.0,
        RelativeHumidity = 0.5,
        ReflectedTemperature = 20.0,
        MaxTemperature = 45.5,
        MinTemperature = 12.25,
        VisualJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x7F, 0x80, 0xFF, 0xD9 },
        RawData = new byte[] { 0x10, 0x20, 0x30, 0x40, 0x50 },
    };

    public ThermalImageSnapshot Read(string thermalImagePath)
    {
        Calls.Add(thermalImagePath);
        string name = Path.GetFileName(thermalImagePath);
        if (ThrowFileNames.Contains(name) || ThrowFileNames.Contains(thermalImagePath))
            throw new ThermalImageReadException("模拟热像读取失败: " + thermalImagePath);
        if (NullFileNames.Contains(name) || NullFileNames.Contains(thermalImagePath))
            return null!;
        if (InvalidSnapshotFileNames.Contains(name) || InvalidSnapshotFileNames.Contains(thermalImagePath))
            return new ThermalImageSnapshot { Width = 0, Height = 1, Temperatures = Array.Empty<float>(), RawData = Array.Empty<byte>() };
        return SnapshotFactory != null ? SnapshotFactory(thermalImagePath) : MakeSnapshot();
    }
}
