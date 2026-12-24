using System;
using System.IO;
using ModerBox.Flir;
using ModerBox.RoutingConverter.Internal;

namespace ModerBox.RoutingConverter;

/// <summary>
/// 复用上游纯托管 <see cref="FlirThermalImage"/> 的读取器：不依赖 Windows、COM 或 FLIR SDK，可读取其支持的辐射 JPEG/FFF。
/// 原始值经 <see cref="FlirRadiometricModel"/> 逐像素换算为摄氏度；相机参数取 <see cref="FlirCameraInfo"/> 的 K 值换算并按模型规则归一。
/// 拍摄时间取 JPEG EXIF（缺失为 <see cref="DateTime.MinValue"/>），无可见光 Fusion JPEG；大端源 FFF 的原始负载按实测 SDK 风格归一化，小端源原样保留重建 FFF。
/// 这些结果不保证与原生 SDK 的浮点/GetData 内部表示逐字节相同；默认读取器仅在原生桥不可用时回退到此实现。
/// </summary>
public sealed class FlirManagedThermalImageReader : IThermalImageReader
{
    /// <summary>读取热像图；格式不支持、相机参数无法换算、原始值数量不符或输出非有限温度时抛 <see cref="ThermalImageReadException"/>。</summary>
    public ThermalImageSnapshot Read(string thermalImagePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(thermalImagePath)) throw new ArgumentException("热像图路径不能为空", nameof(thermalImagePath));
            var image = FlirThermalImage.Load(thermalImagePath);
            if (image.Width <= 0 || image.Height <= 0) throw new InvalidOperationException($"热像图尺寸无效：{image.Width}x{image.Height}");
            long expected = (long)image.Width * image.Height;
            if (image.RawValues.Length != expected || expected > int.MaxValue)
                throw new InvalidOperationException($"原始热图数组长度 {image.RawValues.Length} 与尺寸 {image.Width}x{image.Height} 不一致");
            var model = FlirRadiometricModel.TryCreate(image.CameraInfo)
                ?? throw new InvalidOperationException("FLIR 相机参数无法建立辐射换算模型");

            var temperatures = new float[(int)expected];
            var max = float.NegativeInfinity;
            var min = float.PositiveInfinity;
            for (var i = 0; i < temperatures.Length; i++)
            {
                if (!model.TryConvert(image.RawValues[i], out var celsius) || !double.IsFinite(celsius))
                    throw new InvalidOperationException($"原始值索引 {i} 无法换算为有限摄氏温度");
                var temperature = (float)celsius;
                if (!float.IsFinite(temperature)) throw new InvalidOperationException($"原始值索引 {i} 换算结果超出 float32 范围");
                temperatures[i] = temperature;
                if (temperature > max) max = temperature;
                if (temperature < min) min = temperature;
            }

            var camera = image.CameraInfo;
            var jpegBytes = File.ReadAllBytes(thermalImagePath);
            return new ThermalImageSnapshot
            {
                Width = image.Width,
                Height = image.Height,
                Temperatures = temperatures,
                DateTaken = image.DateTaken ?? DateTime.MinValue,
                CameraModel = camera.CameraModel,
                CameraSerialNumber = camera.SerialNumber,
                Emissivity = NormalizeEmissivity(camera.Emissivity),
                Distance = NormalizeDistance(camera.ObjectDistance),
                AtmosphericTemperature = KelvinToCelsiusOrDefault(camera.AtmosphericTemperature, 20d),
                RelativeHumidity = NormalizeHumidity(camera.RelativeHumidity),
                ReflectedTemperature = KelvinToCelsiusOrDefault(camera.ReflectedApparentTemperature, 20d),
                MaxTemperature = max,
                MinTemperature = min,
                VisualJpeg = null,
                RawData = FlirSdkRawDataCompatibility.FromReconstructedFff(image.RawFffData, jpegBytes),
            };
        }
        catch (ThermalImageReadException) { throw; }
        catch (Exception ex)
        {
            throw new ThermalImageReadException($"纯托管 FLIR 读取失败：{ex.Message}", ex);
        }
    }

    private static double NormalizeEmissivity(double value) => double.IsFinite(value) && value > 0 && value <= 1 ? value : 1d;
    private static double NormalizeDistance(double value) => double.IsFinite(value) && value > 0 ? value : 1d;
    private static double KelvinToCelsiusOrDefault(double kelvin, double fallbackCelsius) =>
        double.IsFinite(kelvin) && kelvin > 1 ? kelvin - 273.15 : fallbackCelsius;
    private static double NormalizeHumidity(double value)
    {
        if (!double.IsFinite(value)) return 0.5d;
        var fraction = value > 2 ? value / 100d : value;
        return fraction > 0 ? fraction : 0.5d;
    }
}
