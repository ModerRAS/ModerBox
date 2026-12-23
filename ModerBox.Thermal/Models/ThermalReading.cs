namespace ModerBox.Thermal.Models;

/// <summary>测温值来源。Spot=元数据测量点；AreaMaximum=元数据测温区域内的最高温；ImageMaximum=无可用测量工具时整幅热图的最高温。</summary>
public enum ThermalReadingSource {
    None = 0,
    Spot = 1,
    ImageMaximum = 2,
    AreaMaximum = 3,
}

public sealed record ThermalReading(bool Success, double TemperatureCelsius, ThermalReadingSource Source, string? ErrorMessage = null) {
    public static ThermalReading Failed(string errorMessage) =>
        new(false, double.NaN, ThermalReadingSource.None, errorMessage);
}
