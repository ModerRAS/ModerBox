namespace ModerBox.Flir;

/// <summary>FLIR FFF CameraInfo（记录类型 0x20）的测温相关字段。温度为开尔文（与文件一致）。</summary>
public sealed class FlirCameraInfo {
    public double Emissivity { get; init; }
    public double ObjectDistance { get; init; }
    public double ReflectedApparentTemperature { get; init; }
    public double AtmosphericTemperature { get; init; }
    public double IRWindowTemperature { get; init; }
    public double IRWindowTransmission { get; init; }
    public double RelativeHumidity { get; init; }

    public double PlanckR1 { get; init; }
    public double PlanckB { get; init; }
    public double PlanckF { get; init; }
    public double PlanckO { get; init; }
    public double PlanckR2 { get; init; }

    public double AtmosphericTransAlpha1 { get; init; }
    public double AtmosphericTransAlpha2 { get; init; }
    public double AtmosphericTransBeta1 { get; init; }
    public double AtmosphericTransBeta2 { get; init; }
    public double AtmosphericTransX { get; init; }

    public double CameraTemperatureRangeMax { get; init; }
    public double CameraTemperatureRangeMin { get; init; }
    public string CameraModel { get; init; } = string.Empty;
    /// <summary>相机序列号（CameraInfo 偏移 0x104 的 ASCII 字段；缺失或未填时为空字符串）。</summary>
    public string SerialNumber { get; init; } = string.Empty;
    public int RawValueRangeMin { get; init; }
    public int RawValueRangeMax { get; init; }

    public const int MinimumLength = 0x310;

    internal static FlirCameraInfo Parse(byte[] data, bool fffLittleEndian) {
        if (data.Length < MinimumLength) {
            throw new FlirFormatException($"FLIR CameraInfo 记录过短（{data.Length} 字节，至少需要 {MinimumLength} 字节）");
        }

        var little = FlirBinary.DetectSubLittleEndian(data, fffLittleEndian);
        double F(int offset) => FlirBinary.ReadSingle(data, offset, little);
        double U16(int offset) => FlirBinary.ReadU16(data, offset, little);
        var planckO = little
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0x308, 4))
            : System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(0x308, 4));

        return new FlirCameraInfo {
            Emissivity = F(0x20),
            ObjectDistance = F(0x24),
            ReflectedApparentTemperature = F(0x28),
            AtmosphericTemperature = F(0x2C),
            IRWindowTemperature = F(0x30),
            IRWindowTransmission = F(0x34),
            RelativeHumidity = F(0x3C),
            PlanckR1 = F(0x58),
            PlanckB = F(0x5C),
            PlanckF = F(0x60),
            AtmosphericTransAlpha1 = F(0x70),
            AtmosphericTransAlpha2 = F(0x74),
            AtmosphericTransBeta1 = F(0x78),
            AtmosphericTransBeta2 = F(0x7C),
            AtmosphericTransX = F(0x80),
            CameraTemperatureRangeMax = F(0x90),
            CameraTemperatureRangeMin = F(0x94),
            CameraModel = FlirBinary.ReadAscii(data, 0xD4, 32),
            SerialNumber = FlirBinary.ReadAscii(data, 0x104, 16),
            PlanckO = planckO,
            PlanckR2 = F(0x30C),
            RawValueRangeMin = data.Length >= 0x314 ? (int)U16(0x310) : 0,
            RawValueRangeMax = data.Length >= 0x314 ? (int)U16(0x312) : 0,
        };
    }
}
