using ModerBox.Thermal.Models;

namespace ModerBox.Thermal.Services;

/// <summary>
/// 旧项目 excel.rs 中 process_excel_data / reprocess_excel_data 的逐条移植。
/// 所有方法都返回新对象，不修改入参（旧 Rust 同样按值返回）。
/// </summary>
public static class ThermalRecordRules {
    public static bool IsMissing(double value) => value == ThermalRecord.MissingValue;

    public static double DeriveDistance(string? voltageLevel) {
        voltageLevel ??= string.Empty;
        if (voltageLevel.StartsWith("直流", StringComparison.Ordinal)) return 9d;
        return voltageLevel switch {
            "交流1000kV" => 9d,
            "交流500kV" => 6d,
            _ => 3d,
        };
    }

    /// <summary>写入台账前的统一默认值处理（对应旧 write_to_excel 内部的 process_excel_data）。</summary>
    public static ThermalRecord Process(this ThermalRecord record) {
        ArgumentNullException.ThrowIfNull(record);
        var r = record.Clone();
        r.Distance = DeriveDistance(r.VoltageLevel);

        if (IsMissing(r.NormalCorrespondingPointTemperature) && !IsMissing(r.Thermal)) {
            r.NormalCorrespondingPointTemperature = r.Thermal;
        }

        if (IsMissing(r.TemperatureRise) && !IsMissing(r.AmbientTemperature) && !IsMissing(r.Thermal)) {
            r.TemperatureRise = r.Thermal - r.AmbientTemperature;
        }

        if (IsMissing(r.Emissivity)) r.Emissivity = 0.9d;
        if (IsMissing(r.LoadCurrent)) r.LoadCurrent = 0d;
        return r;
    }

    /// <summary>“重算数据”：只要 thermal / ambient 有效就强制覆盖对应温度与温升。</summary>
    public static ThermalRecord Reprocess(this ThermalRecord record) {
        ArgumentNullException.ThrowIfNull(record);
        var r = record.Clone();
        r.Distance = DeriveDistance(r.VoltageLevel);

        if (!IsMissing(r.Thermal)) {
            r.NormalCorrespondingPointTemperature = r.Thermal;
        }

        if (!IsMissing(r.AmbientTemperature) && !IsMissing(r.Thermal)) {
            r.TemperatureRise = r.Thermal - r.AmbientTemperature;
        }

        if (IsMissing(r.Emissivity)) r.Emissivity = 0.9d;
        if (IsMissing(r.LoadCurrent)) r.LoadCurrent = 0d;
        return r;
    }
}
