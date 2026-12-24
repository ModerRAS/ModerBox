namespace ModerBox.Flir;

/// <summary>
/// FLIR 原始值 → 摄氏度：移植自 FlirImageExtractor/raw2temp（源头为 R Thermimage）。
/// 输入的温度参数是摄氏度（相机记录里是开尔文，构造时已转换）。
/// </summary>
public sealed class FlirRadiometricModel {
    private readonly double _e;
    private readonly double _pr1, _pb, _pf, _po, _pr2;
    private readonly double _rawReflAttn, _rawAtm1Attn, _rawAtm2Attn, _rawWindAttn;
    private readonly double _tau1;
    private readonly double _irt;

    private FlirRadiometricModel(double e, double pr1, double pb, double pf, double po, double pr2,
        double rawReflAttn, double rawAtm1Attn, double rawAtm2Attn, double rawWindAttn, double tau1, double irt) {
        _e = e; _pr1 = pr1; _pb = pb; _pf = pf; _po = po; _pr2 = pr2;
        _rawReflAttn = rawReflAttn; _rawAtm1Attn = rawAtm1Attn; _rawAtm2Attn = rawAtm2Attn;
        _rawWindAttn = rawWindAttn; _tau1 = tau1; _irt = irt;
    }

    private static double OrDefault(double value, double fallback) =>
        double.IsFinite(value) && value != 0 ? value : fallback;

    private static double KelvinToCelsiusOrDefault(double kelvin, double fallbackCelsius) =>
        double.IsFinite(kelvin) && kelvin > 1 ? kelvin - 273.15 : fallbackCelsius;

    public static FlirRadiometricModel? TryCreate(FlirCameraInfo camera) {
        ArgumentNullException.ThrowIfNull(camera);

        var pr1 = camera.PlanckR1; var pb = camera.PlanckB; var pf = camera.PlanckF;
        var po = camera.PlanckO; var pr2 = camera.PlanckR2;
        if (!(pr1 > 0) || !(pb > 0) || !(pr2 > 0) || !double.IsFinite(pf) || !double.IsFinite(po)) return null;

        var e = camera.Emissivity; if (!(e > 0 && e <= 1)) e = 1d;
        var od = camera.ObjectDistance; if (!(od > 0)) od = 1d;
        var atemp = KelvinToCelsiusOrDefault(camera.AtmosphericTemperature, 20d);
        var rtemp = KelvinToCelsiusOrDefault(camera.ReflectedApparentTemperature, 20d);
        var irwtemp = KelvinToCelsiusOrDefault(camera.IRWindowTemperature, 20d);
        var irt = camera.IRWindowTransmission; if (!(irt > 0 && irt <= 1)) irt = 1d;
        var rhRaw = camera.RelativeHumidity;
        var rhFraction = rhRaw > 2 ? rhRaw / 100d : rhRaw;
        if (!(rhFraction > 0)) rhFraction = 0.5d; // 0/缺失时沿用默认 50% 相对湿度

        var ata1 = OrDefault(camera.AtmosphericTransAlpha1, 0.006569d);
        var ata2 = OrDefault(camera.AtmosphericTransAlpha2, 0.01262d);
        var atb1 = OrDefault(camera.AtmosphericTransBeta1, -0.002276d);
        var atb2 = OrDefault(camera.AtmosphericTransBeta2, -0.00667d);
        var atx = OrDefault(camera.AtmosphericTransX, 1.9d);

        var h2o = rhFraction * Math.Exp(1.5587d + 0.06939d * atemp - 0.00027816d * atemp * atemp + 0.00000068455d * atemp * atemp * atemp);
        if (!(h2o >= 0) || double.IsNaN(h2o)) h2o = 0;
        var sqrtH2O = Math.Sqrt(h2o);
        var sqrtHalfOd = Math.Sqrt(od / 2d);
        var tau1 = atx * Math.Exp(-sqrtHalfOd * (ata1 + atb1 * sqrtH2O))
                   + (1d - atx) * Math.Exp(-sqrtHalfOd * (ata2 + atb2 * sqrtH2O));
        var tau2 = tau1;
        if (!(tau1 > 0) || !(tau2 > 0)) return null;

        double RawOf(double tempCelsius) =>
            pr1 / (pr2 * (Math.Exp(pb / (tempCelsius + 273.15d)) - pf)) - po;

        var rawRefl1 = RawOf(rtemp);
        var rawAtm1 = RawOf(atemp);
        var rawWind = RawOf(irwtemp);

        var rawRefl1Attn = (1d - e) / e * rawRefl1;
        var rawAtm1Attn = (1d - tau1) / e / tau1 * rawAtm1;
        var rawWindAttn = (1d - irt) / e / tau1 / irt * rawWind;
        var rawAtm2Attn = (1d - tau2) / e / tau1 / irt / tau2 * rawAtm1;

        if (!double.IsFinite(rawRefl1Attn) || !double.IsFinite(rawAtm1Attn) || !double.IsFinite(rawWindAttn) || !double.IsFinite(rawAtm2Attn)) {
            return null;
        }

        return new FlirRadiometricModel(e, pr1, pb, pf, po, pr2, rawRefl1Attn, rawAtm1Attn, rawAtm2Attn, rawWindAttn, tau1, irt);
    }

    public bool TryConvert(double raw, out double temperatureCelsius) {
        temperatureCelsius = double.NaN;
        try {
            var obj = raw / _e / _tau1 / _irt / _tau1 - _rawAtm1Attn - _rawAtm2Attn - _rawWindAttn - _rawReflAttn;
            var denominator = _pr2 * (obj + _po);
            if (double.IsNaN(denominator) || double.IsInfinity(denominator)) return false;
            var ratio = _pr1 / denominator;
            var arg = ratio + _pf;
            if (!(arg > 0)) return false;
            var value = _pb / Math.Log(arg) - 273.15;
            if (!double.IsFinite(value)) return false;
            temperatureCelsius = value;
            return true;
        } catch (OverflowException) {
            return false;
        }
    }
}

public static class FlirTemperatureConverter {
    public static bool TryConvertToCelsius(double raw, FlirCameraInfo camera, out double temperatureCelsius) {
        temperatureCelsius = double.NaN;
        var model = FlirRadiometricModel.TryCreate(camera);
        return model is not null && model.TryConvert(raw, out temperatureCelsius);
    }
}
