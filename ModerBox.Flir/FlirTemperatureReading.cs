namespace ModerBox.Flir;

/// <summary>FLIR 测温读数来源。</summary>
public enum FlirTemperatureSource {
    None = 0,
    /// <summary>MeasurementInfo 的 Spot 测量点所在像素。</summary>
    Spot = 1,
    /// <summary>没有可用的测量工具时，取整幅辐射热图换算后的最大值（尽力而为的兜底）。</summary>
    ImageMaximum = 2,
    /// <summary>MeasurementInfo 的 Area 测温区域内的最高温度，对应屏显的“最高/Max”。</summary>
    AreaMaximum = 3,
}

/// <summary>一次 FLIR 图片测温的结果，不依赖 ModerBox.Thermal 的台账模型。</summary>
public sealed record FlirTemperatureReading(bool Success, double TemperatureCelsius, FlirTemperatureSource Source, string? ErrorMessage = null) {
    public static FlirTemperatureReading Failed(string errorMessage) =>
        new(false, double.NaN, FlirTemperatureSource.None, errorMessage);
}
