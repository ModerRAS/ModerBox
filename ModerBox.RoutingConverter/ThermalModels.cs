using System;

namespace ModerBox.RoutingConverter;

/// <summary>
/// 一幅已读取热像图的纯数据快照，是 .dat 合成的唯一热像输入。
/// 可以直接构造（合成快照）用于测试，也可以由 <see cref="FlirBridgeThermalImageReader"/> 从 FLIR SDK 读出，或由纯托管 <see cref="FlirManagedThermalImageReader"/> 读出。
/// Temperatures 为已转换为 float32 的摄氏度温度，行优先（row-major），长度必须等于 Width*Height。
/// </summary>
public sealed class ThermalImageSnapshot
{
    /// <summary>图像宽度（像素）。</summary>
    public int Width { get; set; }

    /// <summary>图像高度（像素）。</summary>
    public int Height { get; set; }

    /// <summary>摄氏度温度数组，行优先，长度 Width*Height；每个值按 float32 写入 .dat 温度数组。</summary>
    public float[] Temperatures { get; set; } = Array.Empty<float>();

    /// <summary>热像拍摄时间 DateTaken（按 yyyyMMddHHmmssfff 写入 .dat 内层头）。</summary>
    public DateTime DateTaken { get; set; }

    /// <summary>相机型号 CameraInformation.Model（UTF-16LE 写入外层头）。</summary>
    public string CameraModel { get; set; } = string.Empty;

    /// <summary>相机序列号 CameraInformation.SerialNumber（ASCII 写入外层头）。</summary>
    public string CameraSerialNumber { get; set; } = string.Empty;

    /// <summary>发射率 ThermalParameters.Emissivity（float32 写入内层头）。</summary>
    public double Emissivity { get; set; }

    /// <summary>距离 ThermalParameters.Distance（float32 写入内层头）。</summary>
    public double Distance { get; set; }

    /// <summary>大气温度 ThermalParameters.AtmosphericTemperature（float32 写入内层头）。</summary>
    public double AtmosphericTemperature { get; set; }

    /// <summary>相对湿度比例 ThermalParameters.RelativeHumidity（0.5 表示 50%；写入内层头时截断取整为 ×100 的字节）。</summary>
    public double RelativeHumidity { get; set; }

    /// <summary>反射温度 ThermalParameters.ReflectedTemperature（float32 写入内层头）。</summary>
    public double ReflectedTemperature { get; set; }

    /// <summary>全图最高温度 Statistics.Max.Value（float32 写入内层头）。</summary>
    public double MaxTemperature { get; set; }

    /// <summary>全图最低温度 Statistics.Min.Value（float32 写入内层头）。</summary>
    public double MinTemperature { get; set; }

    /// <summary>Fusion.VisualImage 已按 JPEG 质量 95 编码后的字节；null 或空表示无融合可见光图（长度字段 0）。</summary>
    public byte[]? VisualJpeg { get; set; }

    /// <summary>FLIR 原始负载（非 null）：原生桥为 SDK GetData() 返回的完整字节；纯托管回退为大端重建 FFF 的 SDK 风格归一化字节（小端源以及无法确认布局时原样返回）。</summary>
    public byte[] RawData { get; set; } = Array.Empty<byte>();
}

/// <summary>热像读取器抽象：传入源热像图路径，返回可合成的快照；失败时抛 <see cref="ThermalImageReadException"/> 或任意异常。</summary>
public interface IThermalImageReader
{
    /// <summary>读取指定路径的热像图并返回快照。</summary>
    ThermalImageSnapshot Read(string thermalImagePath);
}

/// <summary>热像图无法读取（无 SDK、SDK 位数不匹配、进程桥失败、托管解码/换算失败、文件损坏或格式不支持）时抛出的异常。</summary>
public class ThermalImageReadException : Exception
{
    public ThermalImageReadException(string message) : base(message) { }
    public ThermalImageReadException(string message, Exception innerException) : base(message, innerException) { }
}
