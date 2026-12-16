using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.Comtrade;
using ModerBox.Comtrade.FilterWaveform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace ModerBox.Comtrade.FilterWaveform.Test;

[TestClass]
public class ChannelNameMatchingTests
{
    [TestMethod]
    public void GetACFilterAnalog_ChannelNameSlashVsSpace_ReturnsMatchingChannel()
    {
        var analog = new AnalogInfo { Name = "T611ACF(HP12 24)高压侧A相电流(滤波器)ACF1_1_T1_L1" };
        var channels = new List<AnalogInfo> { analog };

        var result = channels.GetACFilterAnalog("T611ACF(HP12/24)高压侧A相电流(滤波器)ACF1_1_T1_L1");

        Assert.AreSame(analog, result);
    }

    [TestMethod]
    public void GetACFilterDigital_ChannelNameWhitespaceVariant_ReturnsMatchingChannel()
    {
        var digital = new DigitalInfo { Name = "T611 断路器A相合位" };
        var channels = new List<DigitalInfo> { digital };

        var result = channels.GetACFilterDigital("T611断路器A相合位");

        Assert.AreSame(digital, result);
    }

    [TestMethod]
    public void ACFilterPlotter_GetPhase_ChannelNameSlashVsSpace_ReturnsPhaseA()
    {
        var filter = new ACFilter {
            PhaseACurrentWave = "T611ACF(HP12/24)高压侧A相电流(滤波器)ACF1_1_T1_L1"
        };
        var plotter = new ACFilterPlotter(new List<ACFilter> { filter });

        var phase = plotter.GetPhase("T611ACF(HP12 24)高压侧A相电流(滤波器)ACF1_1_T1_L1");

        Assert.AreEqual(Phase.A, phase);
    }

    [TestMethod]
    public async Task ParsePerComtrade_ChannelNamesDifferOnlyByWhitespaceOrSlash_StillProducesResult()
    {
        var testRoot = Path.Combine(Path.GetTempPath(), $"filterwaveform_channel_match_{Guid.NewGuid():N}");
        var sourceFolder = Path.Combine(testRoot, "source");
        Directory.CreateDirectory(sourceFolder);
        var testDataFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TestData");

        try
        {
            File.Copy(Path.Combine(testDataFolder, "滤波器分闸波形.dat"), Path.Combine(sourceFolder, "wave.dat"));
            var cfgLines = File.ReadAllLines(Path.Combine(testDataFolder, "滤波器分闸波形.cfg"));

            var analogNames = new[] {
                "#61M交流系统A相电压Uac_L1",
                "#61M交流系统B相电压Uac_L2",
                "#61M交流系统C相电压Uac_L3",
                "T611ACF(HP12 24)高压侧A相电流(滤波器)ACF1_1_T1_L1",
                "T611ACF(HP12 24)高压侧B相电流(滤波器)ACF1_1_T1_L2",
                "T611ACF(HP12 24)高压侧C相电流(滤波器)ACF1_1_T1_L3"
            };
            for (var i = 0; i < analogNames.Length; i++) {
                cfgLines[2 + i] = ReplaceChannelName(cfgLines[2 + i], analogNames[i]);
            }

            var digitalNames = new[] {
                "T611断路器A相分位",
                "T611断路器B相分位",
                "T611断路器C相分位",
                "T611断路器A相合位",
                "T611断路器B相合位",
                "T611断路器C相合位"
            };
            for (var i = 0; i < digitalNames.Length; i++) {
                cfgLines[8 + i] = ReplaceChannelName(cfgLines[8 + i], digitalNames[i]);
            }

            var cfgPath = Path.Combine(sourceFolder, "wave.cfg");
            File.WriteAllLines(cfgPath, cfgLines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var parser = new ACFilterParser(sourceFolder, useSlidingWindowAlgorithm: true, ioWorkerCount: 1, processWorkerCount: 1);
            await parser.GetFilterData();
            var plotter = new ACFilterPlotter(parser.ACFilterData);

            var result = await parser.ParsePerComtrade(cfgPath, plotter);

            Assert.IsNotNull(result);
            Assert.AreEqual("T611", result.Name);
            Assert.AreEqual(SwitchType.Open, result.SwitchType);
            Assert.AreEqual(WorkType.Ok, result.WorkType);
        }
        finally
        {
            if (Directory.Exists(testRoot)) {
                Directory.Delete(testRoot, true);
            }
        }
    }

    private static string ReplaceChannelName(string line, string channelName)
    {
        var parts = line.Split(',');
        parts[1] = channelName;
        return string.Join(",", parts);
    }
}
