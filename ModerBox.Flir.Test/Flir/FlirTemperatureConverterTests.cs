using ModerBox.Flir;

namespace ModerBox.Flir.Test;

[TestClass]
public sealed class FlirTemperatureConverterTests {
    private static FlirCameraInfo CreateCamera(double relativeHumidity = 0.5) => new() {
        Emissivity = 0.95,
        ObjectDistance = 1.0,
        AtmosphericTemperature = 293.15,
        ReflectedApparentTemperature = 293.15,
        IRWindowTemperature = 293.15,
        IRWindowTransmission = 1.0,
        RelativeHumidity = relativeHumidity,
        PlanckR1 = 17837.531,
        PlanckB = 1450.4,
        PlanckF = 1.0,
        PlanckO = -1143,
        PlanckR2 = 0.012332781,
    };

    [TestMethod]
    public void TryConvert_KnownCameraConstants_MatchesReferenceValuesAndIsMonotonic() {
        var camera = CreateCamera();

        Assert.IsTrue(FlirTemperatureConverter.TryConvertToCelsius(17000, camera, out var at17k));
        Assert.IsTrue(FlirTemperatureConverter.TryConvertToCelsius(12501, camera, out var low));
        Assert.IsTrue(FlirTemperatureConverter.TryConvertToCelsius(20042, camera, out var high));

        // 参考值：FlirImageExtractor / Thermimage raw2temp 公式（相机常量取自一张公开 FLIR 样例）的独立计算。
        Assert.AreEqual(48.939483, at17k, 0.01);
        Assert.AreEqual(25.948277, low, 0.01);
        Assert.AreEqual(62.320270, high, 0.01);
        Assert.IsTrue(low < at17k && at17k < high);
    }

    [TestMethod]
    public void TryConvert_RelativeHumidityInPercentOrFraction_IsEquivalent() {
        var fraction = CreateCamera(0.5);
        var percent = CreateCamera(50.0);

        Assert.IsTrue(FlirTemperatureConverter.TryConvertToCelsius(17000, fraction, out var a));
        Assert.IsTrue(FlirTemperatureConverter.TryConvertToCelsius(17000, percent, out var b));
        Assert.AreEqual(a, b, 1e-9);
    }

    [TestMethod]
    public void TryConvert_CameraMissingOptionalAtmosphereFields_UsesDefaultsAndStaysFinite() {
        var camera = new FlirCameraInfo {
            Emissivity = 0.95, PlanckR1 = 17837.531, PlanckB = 1450.4, PlanckF = 1.0, PlanckO = -1143, PlanckR2 = 0.012332781,
            // ObjectDistance / 大气参数 / 窗口透过率 / 湿度都为 0：由模型填默认值
        };

        Assert.IsTrue(FlirTemperatureConverter.TryConvertToCelsius(17000, camera, out var temperature));
        Assert.IsTrue(double.IsFinite(temperature));
        Assert.AreEqual(48.939483, temperature, 0.05);
    }

    [TestMethod]
    public void TryConvert_InvalidPlanckOrRaw_ReturnsFalseAndNaN() {
        var invalid = new FlirCameraInfo { Emissivity = 0.95, PlanckR1 = 0, PlanckB = 1450.4, PlanckF = 1, PlanckO = -1143, PlanckR2 = 0.01 };
        Assert.IsNull(FlirRadiometricModel.TryCreate(invalid));
        Assert.IsFalse(FlirTemperatureConverter.TryConvertToCelsius(17000, invalid, out var invalidResult));
        Assert.IsTrue(double.IsNaN(invalidResult));

        var valid = CreateCamera();
        Assert.IsFalse(FlirTemperatureConverter.TryConvertToCelsius(double.NaN, valid, out var nanResult));
        Assert.IsTrue(double.IsNaN(nanResult));
    }
}
