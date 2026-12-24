using ModerBox.Thermal.Models;
using ModerBox.Thermal.Services;

namespace ModerBox.Thermal.Test;

[TestClass]
public sealed class ThermalRecordRulesTests {
    [DataTestMethod]
    [DataRow("直流500kV", 9d)]
    [DataRow("交流1000kV", 9d)]
    [DataRow("交流500kV", 6d)]
    [DataRow("交流220kV", 3d)]
    [DataRow("其它", 3d)]
    [DataRow("", 3d)]
    public void DeriveDistance_VoltageLevels_MatchesLegacyRules(string voltage, double expected) {
        Assert.AreEqual(expected, ThermalRecordRules.DeriveDistance(voltage));
    }

    [TestMethod]
    public void Process_FillsDefaultsAndLeavesOriginalUntouched() {
        var input = TestRecords.Create(thermal: 42.5);
        input.Distance = 123; input.TemperatureRise = ThermalRecord.MissingValue;

        var result = input.Process();

        Assert.AreEqual(3d, result.Distance); // 无论原值多少，都按电压等级覆写
        Assert.AreEqual(42.5, result.NormalCorrespondingPointTemperature);
        Assert.AreEqual(22.5, result.TemperatureRise);
        Assert.AreEqual(0.9, result.Emissivity);
        Assert.AreEqual(0d, result.LoadCurrent);
        Assert.AreEqual(123d, input.Distance, "Process 不得修改入参");
        Assert.AreEqual(ThermalRecord.MissingValue, input.NormalCorrespondingPointTemperature);
    }

    [TestMethod]
    public void Process_KeepsExistingValuesAndDoesNotDeriveWithoutThermal() {
        var input = TestRecords.Create(thermal: ThermalRecord.MissingValue);
        input.NormalCorrespondingPointTemperature = 30;
        input.TemperatureRise = 7;
        input.Emissivity = 0.95;
        input.LoadCurrent = 12;

        var result = input.Process();

        Assert.AreEqual(30d, result.NormalCorrespondingPointTemperature);
        Assert.AreEqual(7d, result.TemperatureRise);
        Assert.AreEqual(0.95, result.Emissivity);
        Assert.AreEqual(12d, result.LoadCurrent);
    }

    [TestMethod]
    public void Process_DoesNotDeriveRiseWithoutAmbient() {
        var input = TestRecords.Create(thermal: 42.5);
        input.AmbientTemperature = ThermalRecord.MissingValue;

        var result = input.Process();

        Assert.AreEqual(ThermalRecord.MissingValue, result.TemperatureRise);
    }

    [TestMethod]
    public void Reprocess_ForceOverridesNormalAndRise() {
        var input = TestRecords.Create(thermal: 42.5);
        input.NormalCorrespondingPointTemperature = 10;
        input.TemperatureRise = 1;
        input.AmbientTemperature = 20;
        input.Emissivity = 0.8;
        input.LoadCurrent = 5;

        var result = input.Reprocess();

        Assert.AreEqual(42.5, result.NormalCorrespondingPointTemperature);
        Assert.AreEqual(22.5, result.TemperatureRise);
        Assert.AreEqual(0.8, result.Emissivity);
        Assert.AreEqual(5d, result.LoadCurrent);
        Assert.AreEqual(3d, result.Distance);
        Assert.AreEqual(1d, input.TemperatureRise, "Reprocess 不得修改入参");
    }

    [TestMethod]
    public void Reprocess_WithMissingThermal_KeepsExistingValues() {
        var input = TestRecords.Create(thermal: ThermalRecord.MissingValue);
        input.NormalCorrespondingPointTemperature = 10;
        input.TemperatureRise = 1;

        var result = input.Reprocess();

        Assert.AreEqual(10d, result.NormalCorrespondingPointTemperature);
        Assert.AreEqual(1d, result.TemperatureRise);
        Assert.AreEqual(0.9, result.Emissivity);
        Assert.AreEqual(0d, result.LoadCurrent);
    }
}
