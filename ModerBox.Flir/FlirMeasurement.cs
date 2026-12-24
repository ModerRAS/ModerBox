namespace ModerBox.Flir;

/// <summary>MeasurementInfo（记录类型 0x21）中的测量工具类型，编号与 ExifTool 的 MeasType 一致。</summary>
public enum FlirMeasurementKind : ushort {
    Unknown = 0,
    Spot = 1,
    Area = 2,
    Ellipse = 3,
    Line = 4,
    Endpoint = 5,
    Alarm = 6,
    Unused = 7,
    Difference = 8,
}

/// <summary>一个 FLIR 测量工具。Spot 的 Parameters 为 [X,Y]；Area 为 [X,Y,Width,Height]。</summary>
public sealed class FlirMeasurement {
    public ushort RawType { get; init; }
    public ushort[] Parameters { get; init; } = [];
    public string Label { get; init; } = string.Empty;

    public FlirMeasurementKind Kind => RawType <= (ushort)FlirMeasurementKind.Difference ? (FlirMeasurementKind)RawType : FlirMeasurementKind.Unknown;
    public bool IsSpot => Kind == FlirMeasurementKind.Spot && Parameters.Length >= 2;
    public bool IsArea => Kind == FlirMeasurementKind.Area && Parameters.Length >= 4;

    public bool TryGetSpot(out int x, out int y) {
        if (!IsSpot) { x = 0; y = 0; return false; }
        x = Parameters[0]; y = Parameters[1]; return true;
    }

    public bool TryGetArea(out int x, out int y, out int width, out int height) {
        if (!IsArea) { x = 0; y = 0; width = 0; height = 0; return false; }
        x = Parameters[0]; y = Parameters[1]; width = Parameters[2]; height = Parameters[3];
        return width > 0 && height > 0;
    }
}
