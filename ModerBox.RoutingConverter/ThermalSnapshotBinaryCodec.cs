using System;
using System.IO;
using System.Text;
using ModerBox.RoutingConverter.Internal;

namespace ModerBox.RoutingConverter;

/// <summary>
/// FLIR 桥中间格式 "MBTS"（ModerBox Thermal Snapshot）二进制读写器。
/// 文件全部为小端；布局：
/// 4B ASCII "MBTS" | int32 version(=1) | int32 width | int32 height | int64 DateTaken.Ticks | int32 DateTimeKind |
/// LString CameraModel | LString CameraSerialNumber | 7×double (Emissivity, Distance, AtmosphericTemperature, RelativeHumidity, ReflectedTemperature, MaxTemperature, MinTemperature) |
/// int32 temperatureCount | temperatureCount×float32 | int32 visualJpegByteLength | visualJpeg | int32 rawDataByteLength | rawData。
/// LString = int32 UTF-8 字节数 + 该字节序列。
/// </summary>
public static class ThermalSnapshotBinaryCodec
{
    private static readonly byte[] Magic = { (byte)'M', (byte)'B', (byte)'T', (byte)'S' };
    private const int CurrentVersion = 1;
    private const int MaxStringBytes = 16 * 1024 * 1024;

    /// <summary>把快照写入流（不关闭流）。布局见类型说明；快照无效时抛 ArgumentException。</summary>
    public static void WriteTo(Stream stream, ThermalImageSnapshot snapshot)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        ThermalSnapshotGuard.Validate(snapshot, nameof(snapshot));

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(CurrentVersion);
        writer.Write(snapshot.Width);
        writer.Write(snapshot.Height);
        writer.Write(snapshot.DateTaken.Ticks);
        writer.Write((int)snapshot.DateTaken.Kind);
        WriteString(writer, snapshot.CameraModel);
        WriteString(writer, snapshot.CameraSerialNumber);
        writer.Write(snapshot.Emissivity);
        writer.Write(snapshot.Distance);
        writer.Write(snapshot.AtmosphericTemperature);
        writer.Write(snapshot.RelativeHumidity);
        writer.Write(snapshot.ReflectedTemperature);
        writer.Write(snapshot.MaxTemperature);
        writer.Write(snapshot.MinTemperature);
        writer.Write(snapshot.Temperatures.Length);
        foreach (float temperature in snapshot.Temperatures) writer.Write(temperature);
        byte[]? jpeg = snapshot.VisualJpeg;
        writer.Write(jpeg == null ? 0 : jpeg.Length);
        if (jpeg != null) writer.Write(jpeg);
        writer.Write(snapshot.RawData.Length);
        writer.Write(snapshot.RawData);
        writer.Flush();
    }

    /// <summary>写入文件（覆盖已有文件）。快照无效时抛 ArgumentException。</summary>
    public static void WriteToFile(string path, ThermalImageSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temp = fullPath + "." + System.Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                WriteTo(fs, snapshot);
            File.Move(temp, fullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    /// <summary>从流读取快照（不关闭流）。格式错误、版本不支持、数据截断均抛 InvalidDataException。</summary>
    public static ThermalImageSnapshot ReadFrom(Stream stream)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        try
        {
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            byte[] magic = ReadExact(reader, 4);
            for (int i = 0; i < Magic.Length; i++)
                if (magic[i] != Magic[i]) throw new InvalidDataException("不是有效的 MBTS 热像快照中间文件（魔数不匹配）。");
            int version = reader.ReadInt32();
            if (version != CurrentVersion) throw new InvalidDataException($"不支持的 MBTS 版本：{version}（仅支持 1）。");
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            long ticks = reader.ReadInt64();
            int kind = reader.ReadInt32();
            string model = ReadString(reader);
            string serial = ReadString(reader);
            double emissivity = reader.ReadDouble();
            double distance = reader.ReadDouble();
            double atmospheric = reader.ReadDouble();
            double humidity = reader.ReadDouble();
            double reflected = reader.ReadDouble();
            double max = reader.ReadDouble();
            double min = reader.ReadDouble();
            if (width <= 0 || height <= 0) throw new InvalidDataException($"MBTS 尺寸无效：{width}×{height}。");
            long expected = (long)width * height;
            if (expected > int.MaxValue) throw new InvalidDataException("MBTS 温度数组过大。");
            int count = reader.ReadInt32();
            if (count != (int)expected) throw new InvalidDataException($"MBTS 温度数组长度 {count} 与尺寸 {width}×{height} 不一致。");
            float[] temperatures = new float[count];
            byte[] temperatureBytes = ReadExact(reader, checked(count * 4));
            for (int i = 0; i < count; i++)
                temperatures[i] = BitConverter.ToSingle(temperatureBytes, i * 4);
            int jpegLength = reader.ReadInt32();
            if (jpegLength < 0) throw new InvalidDataException("MBTS 可见光 JPEG 长度无效。");
            byte[]? jpeg = jpegLength == 0 ? null : ReadExact(reader, jpegLength);
            int rawLength = reader.ReadInt32();
            if (rawLength < 0) throw new InvalidDataException("MBTS 原始数据长度无效。");
            byte[] raw = ReadExact(reader, rawLength);
            if (kind < 0 || kind > 2) kind = (int)DateTimeKind.Unspecified;
            DateTime dateTaken;
            try { dateTaken = new DateTime(ticks, (DateTimeKind)kind); }
            catch (ArgumentOutOfRangeException ex) { throw new InvalidDataException("MBTS DateTaken ticks 无效。", ex); }
            return new ThermalImageSnapshot
            {
                Width = width,
                Height = height,
                DateTaken = dateTaken,
                CameraModel = model,
                CameraSerialNumber = serial,
                Emissivity = emissivity,
                Distance = distance,
                AtmosphericTemperature = atmospheric,
                RelativeHumidity = humidity,
                ReflectedTemperature = reflected,
                MaxTemperature = max,
                MinTemperature = min,
                Temperatures = temperatures,
                VisualJpeg = jpeg,
                RawData = raw
            };
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("MBTS 中间文件被截断。", ex);
        }
    }

    /// <summary>读取 MBTS 中间文件。格式错误抛 InvalidDataException，IO 错误原样抛出。</summary>
    public static ThermalImageSnapshot ReadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        using var fs = new FileStream(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadFrom(fs);
    }

    private static void WriteString(BinaryWriter writer, string? value)
    {
        string text = value ?? string.Empty;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadString(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length < 0 || length > MaxStringBytes) throw new InvalidDataException("MBTS 字符串长度无效。");
        byte[] bytes = ReadExact(reader, length);
        return Encoding.UTF8.GetString(bytes);
    }

    private static byte[] ReadExact(BinaryReader reader, int length)
    {
        if (length < 0) throw new InvalidDataException("MBTS 长度字段为负。");
        byte[] buffer = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int read = reader.Read(buffer, offset, length - offset);
            if (read <= 0) throw new EndOfStreamException();
            offset += read;
        }
        return buffer;
    }
}
