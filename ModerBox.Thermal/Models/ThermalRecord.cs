using System.Text.Json.Serialization;

namespace ModerBox.Thermal.Models;

/// <summary>
/// ITMPC 台账中的一行（旧项目 ExcelData）。字段名通过 JsonPropertyName 保持与旧版
/// data.json / excel_datas 的 snake_case 格式兼容。
/// </summary>
public sealed class ThermalRecord {
    /// <summary>旧代码用来表示“未填”的哨兵值。</summary>
    public const double MissingValue = -99999d;

    [JsonPropertyName("id")] public double Id { get; set; }
    [JsonPropertyName("interval_name")] public string IntervalName { get; set; } = string.Empty;
    [JsonPropertyName("device_name")] public string DeviceName { get; set; } = string.Empty;
    [JsonPropertyName("device_id")] public string DeviceId { get; set; } = string.Empty;
    [JsonPropertyName("voltage_level")] public string VoltageLevel { get; set; } = string.Empty;
    [JsonPropertyName("detection_point_id")] public string DetectionPointId { get; set; } = string.Empty;
    [JsonPropertyName("measurement_image")] public string MeasurementImage { get; set; } = string.Empty;
    [JsonPropertyName("thermal")] public double Thermal { get; set; } = MissingValue;
    [JsonPropertyName("normal_corresponding_point_temperature")] public double NormalCorrespondingPointTemperature { get; set; } = MissingValue;
    [JsonPropertyName("emissivity")] public double Emissivity { get; set; } = MissingValue;
    [JsonPropertyName("ambient_temperature")] public double AmbientTemperature { get; set; } = MissingValue;
    [JsonPropertyName("temperature_rise")] public double TemperatureRise { get; set; } = MissingValue;
    [JsonPropertyName("distance")] public double Distance { get; set; } = MissingValue;
    [JsonPropertyName("load_current")] public double LoadCurrent { get; set; } = MissingValue;

    public ThermalRecord Clone() => (ThermalRecord)MemberwiseClone();
}
