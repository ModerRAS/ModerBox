using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using ModerBox.RoutingConverter.Internal;

namespace ModerBox.RoutingConverter;

/// <summary>
/// .dat 合成的业务元数据请求。热像数据由 <see cref="ThermalImage"/> 提供（通常来自 <see cref="IThermalImageReader"/> 或手工合成快照）。
/// 字段含义与 .dat 内层头偏移的对应关系见实现文档；DeviceId/OriginalDeviceName/OriginalMeasurementPart/MeasurementPointId 都来自被匹配的原始 Excel 行（原始显示文本，不 Trim），
/// DeviceName/Measurepoint/AbnormalImageName 来自 route.xml 的 Device 属性。
/// </summary>
public sealed class DatCompositionRequest
{
    /// <summary>变电站名（route.xml Substation/@name），写入外层头偏移 16（UTF-16LE，128B）。</summary>
    public string SubstationName { get; set; } = string.Empty;

    /// <summary>变电站 ID（工作簿 D5 显示文本），写入外层头偏移 144（ASCII，32B）。</summary>
    public string SubstationId { get; set; } = string.Empty;

    /// <summary>设备名（route.xml Device/@name，即 C 列 Trim 后），写入内层头偏移 14（UTF-16LE，128B）。</summary>
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>原始 Excel 行 D 列（设备 ID）的显示文本，写入内层头偏移 142（ASCII，32B）。</summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>原始 Excel 行 C 列（设备名）的显示文本；用于与 OriginalMeasurementPart 拼成内层头偏移 174 的标签。</summary>
    public string OriginalDeviceName { get; set; } = string.Empty;

    /// <summary>原始 Excel 行 J 列的显示文本；用于与 OriginalDeviceName 拼成内层头偏移 174 的标签（C + 一个空格 + J）。</summary>
    public string OriginalMeasurementPart { get; set; } = string.Empty;

    /// <summary>原始 Excel 行 H 列（测量点 ID）的显示文本，写入内层头偏移 302（ASCII，32B）。</summary>
    public string MeasurementPointId { get; set; } = string.Empty;

    /// <summary>route.xml Device/@measurepoint（J 列 Trim 后）；仅用于记录类别判断（Trim 后包含“三相”→5）。</summary>
    public string Measurepoint { get; set; } = string.Empty;

    /// <summary>route.xml Device/@abnormalimage（N 列 Trim 后）；非空时记录类别为 4。非空按 Length &gt; 0 判断（不 Trim）。</summary>
    public string AbnormalImageName { get; set; } = string.Empty;

    /// <summary>热像快照（不可为 null；尺寸/温度数组/原始数据会被校验）。</summary>
    public ThermalImageSnapshot? ThermalImage { get; set; }
}

/// <summary>
/// .dat 纯字节合成器（无文件系统依赖）。布局：外层头(512B) | 内层图像记录头(512B) | 温度数组(float32 LE × W×H) | 可见光 JPEG（可选） | FLIR 原始数据 | 尾部(32B 零 + uint32 CRC)。
/// CRC 为反射 CRC-32（多项式 0xEDB88320，初值 0xFFFFFFFF，不做最终异或），覆盖 CRC 之前的全部已写字节（含 32 个零字节）。
/// </summary>
public static class DatFileComposer
{
    /// <summary>外层头长度（字节）。</summary>
    public const int OuterHeaderSize = 512;
    /// <summary>内层图像记录头长度（字节）。</summary>
    public const int InnerHeaderSize = 512;
    /// <summary>尾部长度（字节）：32 个零 + 4 字节 CRC。</summary>
    public const int TrailerSize = 36;

    /// <summary>合成完整 .dat 字节。generatedAt 为 null 时使用本地当前时间做“生成时刻”。
    /// request 为 null 抛 ArgumentNullException；快照无效/过大抛 ArgumentException。</summary>
    public static byte[] Compose(DatCompositionRequest request, DateTime? generatedAt = null)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        ThermalImageSnapshot snapshot = request.ThermalImage ?? throw new ArgumentException("ThermalImage 不能为 null。", nameof(request.ThermalImage));
        ThermalSnapshotGuard.Validate(snapshot, nameof(request.ThermalImage));
        DateTime generated = generatedAt ?? DateTime.Now;

        string substationName = request.SubstationName ?? string.Empty;
        string substationId = request.SubstationId ?? string.Empty;
        string deviceName = request.DeviceName ?? string.Empty;
        string deviceId = request.DeviceId ?? string.Empty;
        string originalDeviceName = request.OriginalDeviceName ?? string.Empty;
        string originalMeasurementPart = request.OriginalMeasurementPart ?? string.Empty;
        string measurementPointId = request.MeasurementPointId ?? string.Empty;
        string measurepoint = request.Measurepoint ?? string.Empty;
        string abnormalImageName = request.AbnormalImageName ?? string.Empty;
        byte[] jpeg = snapshot.VisualJpeg ?? Array.Empty<byte>();
        byte[] raw = snapshot.RawData;

        long temperatureCount = (long)snapshot.Width * snapshot.Height;
        long temperatureBytesLong = checked(temperatureCount * 4);
        long innerLengthLong = checked((long)InnerHeaderSize + temperatureBytesLong + jpeg.LongLength + raw.LongLength);
        long totalLengthLong = checked((long)OuterHeaderSize + innerLengthLong + TrailerSize);
        if (temperatureBytesLong > int.MaxValue || innerLengthLong > int.MaxValue || totalLengthLong > int.MaxValue)
            throw new ArgumentException("热像数据过大，超出 .dat 32 位长度字段可表示范围。", nameof(request));
        int temperatureBytes = (int)temperatureBytesLong;
        int innerLength = (int)innerLengthLong;
        int totalLength = (int)totalLengthLong;

        byte[] file = new byte[totalLength];

        // ---- 外层 512 字节 ----
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0), totalLength);
        // 4..7 = 0
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(8), FormatDecimalTimestamp(generated));
        WriteUtf16Fixed(file, 16, 128, substationName);
        WriteAsciiFixed(file, 144, 32, substationId);
        file[176] = 0xFF;
        WriteSingle(file, 177, 4294967296.0f);
        file[181] = 0;
        WriteUtf16Fixed(file, 182, 32, "FLIR");
        WriteUtf16Fixed(file, 214, 32, snapshot.CameraModel);
        // 246..249 = 0
        WriteAsciiFixed(file, 250, 32, snapshot.CameraSerialNumber);
        WriteSingle(file, 282, 9.0f);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(286), 1);
        // 288..511 = 0

        // ---- 内层 512 字节 ----
        const int inner = OuterHeaderSize;
        file[inner + 0] = 0x71;
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(inner + 1), innerLength);
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(inner + 5), FormatDecimalTimestamp(snapshot.DateTaken));
        file[inner + 13] = ResolveCategory(abnormalImageName, measurepoint);
        WriteUtf16Fixed(file, inner + 14, 128, deviceName);
        WriteAsciiFixed(file, inner + 142, 32, deviceId);
        WriteUtf16Fixed(file, inner + 174, 128, originalDeviceName + " " + originalMeasurementPart);
        WriteAsciiFixed(file, inner + 302, 32, measurementPointId);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(inner + 334), 65535);
        file[inner + 336] = 6;
        file[inner + 337] = 17;
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(inner + 338), snapshot.Width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(inner + 342), snapshot.Height);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(inner + 346), jpeg.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(inner + 350), raw.Length);
        WriteSingle(file, inner + 354, (float)snapshot.Emissivity);
        WriteSingle(file, inner + 358, (float)snapshot.Distance);
        WriteSingle(file, inner + 362, (float)snapshot.AtmosphericTemperature);
        file[inner + 366] = ResolveHumidityByte(snapshot.RelativeHumidity);
        WriteSingle(file, inner + 367, (float)snapshot.ReflectedTemperature);
        WriteSingle(file, inner + 371, (float)snapshot.MaxTemperature);
        WriteSingle(file, inner + 375, (float)snapshot.MinTemperature);
        // 379..511 = 0

        // ---- 负载 ----
        int payload = OuterHeaderSize + InnerHeaderSize;
        int offset = payload;
        for (int i = 0; i < snapshot.Temperatures.Length; i++)
        {
            WriteSingle(file, offset, snapshot.Temperatures[i]);
            offset += 4;
        }
        if (jpeg.Length > 0)
        {
            Buffer.BlockCopy(jpeg, 0, file, offset, jpeg.Length);
            offset += jpeg.Length;
        }
        if (raw.Length > 0)
        {
            Buffer.BlockCopy(raw, 0, file, offset, raw.Length);
            offset += raw.Length;
        }

        // ---- 尾部：32 个零（数组初始化时已为零）+ CRC（不含自身） ----
        int trailer = payload + temperatureBytes + jpeg.Length + raw.Length;
        if (trailer + TrailerSize != totalLength) throw new InvalidOperationException("内部长度计算不一致。");
        uint crc = ComputeCrc32(file.AsSpan(0, trailer + 32));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(trailer + 32), crc);
        return file;
    }

    /// <summary>合成并覆盖写入 outputPath（同目录临时文件 + 原子替换，失败不会留下半个 .dat）。
    /// 参数/快照无效时抛 ArgumentException；IO 错误原样抛出。</summary>
    public static void Write(DatCompositionRequest request, string outputPath, DateTime? generatedAt = null)
    {
        if (outputPath == null) throw new ArgumentNullException(nameof(outputPath));
        if (outputPath.Length == 0) throw new ArgumentException("输出路径不能为空。", nameof(outputPath));
        byte[] bytes = Compose(request, generatedAt);
        string fullPath = Path.GetFullPath(outputPath);
        string temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, fullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    /// <summary>反射 CRC-32：多项式 0xEDB88320，初值 0xFFFFFFFF，结果不再异或 0xFFFFFFFF（与 .dat 尾部一致）。</summary>
    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc;
    }

    /// <summary>把时间格式化为 yyyyMMddHHmmssfff 的十进制整数（用于 .dat 的生成时刻与拍摄时间字段）。</summary>
    internal static long FormatDecimalTimestamp(DateTime value)
        => long.Parse(value.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture);

    private static byte ResolveCategory(string abnormalImageName, string measurepoint)
    {
        if (!string.IsNullOrEmpty(abnormalImageName)) return 4;
        if (measurepoint.Trim().Contains("三相", StringComparison.Ordinal)) return 5;
        return 3;
    }

    private static byte ResolveHumidityByte(double relativeHumidity)
    {
        double percent = relativeHumidity * 100.0;
        if (double.IsNaN(percent) || percent <= 0) return 0;
        if (percent >= 255) return 255;
        return (byte)(int)Math.Truncate(percent);
    }

    private static void WriteSingle(byte[] buffer, int offset, float value)
        => BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset), BitConverter.SingleToInt32Bits(value));

    /// <summary>UTF-16LE 定长缓冲：写入至多 (size/2 - 1) 个字符，末尾至少保留 2 字节零终止；超长取前部。</summary>
    private static void WriteUtf16Fixed(byte[] buffer, int offset, int size, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        byte[] bytes = Encoding.Unicode.GetBytes(value);
        int maxBytes = size - 2;
        int count = Math.Min(bytes.Length, maxBytes);
        count &= ~1;
        if (count > 0) Buffer.BlockCopy(bytes, 0, buffer, offset, count);
    }

    /// <summary>ASCII 定长缓冲：不可表示字符编码为 '?'；写入至多 (size - 1) 字节，末尾至少保留 1 字节零终止；超长取前部。</summary>
    private static void WriteAsciiFixed(byte[] buffer, int offset, int size, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        int count = Math.Min(bytes.Length, size - 1);
        if (count > 0) Buffer.BlockCopy(bytes, 0, buffer, offset, count);
    }
}
