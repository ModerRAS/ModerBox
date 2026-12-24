using System;
using System.IO;
using System.Text;

namespace ModerBox.RoutingConverter.FlirBridge;

/// <summary>写出 MBTS（ModerBox Thermal Snapshot）中间格式，布局与核心库 ThermalSnapshotBinaryCodec 完全一致。</summary>
internal static class SnapshotFileWriter
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("MBTS");

    public static void Write(string path, SnapshotData snapshot)
    {
        if (snapshot == null) throw new ArgumentNullException("snapshot");
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Output path is empty.", "path");
        if (snapshot.Width <= 0 || snapshot.Height <= 0) throw new InvalidOperationException("Invalid image size.");
        if (snapshot.Temperatures == null) throw new InvalidOperationException("Temperatures are null.");
        long expected = (long)snapshot.Width * snapshot.Height;
        if (snapshot.Temperatures.LongLength != expected) throw new InvalidOperationException("Temperature count does not match image size.");
        if (snapshot.RawData == null) snapshot.RawData = new byte[0];
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        bool completed = false;
        try
        {
            using (var stream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(Magic);
                writer.Write(1);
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
                for (int i = 0; i < snapshot.Temperatures.Length; i++) writer.Write(snapshot.Temperatures[i]);
                int jpegLength = snapshot.VisualJpeg == null ? 0 : snapshot.VisualJpeg.Length;
                writer.Write(jpegLength);
                if (jpegLength > 0) writer.Write(snapshot.VisualJpeg);
                writer.Write(snapshot.RawData.Length);
                writer.Write(snapshot.RawData);
                writer.Flush();
            }
            completed = true;
        }
        finally
        {
            if (!completed)
            {
                try { if (File.Exists(fullPath)) File.Delete(fullPath); } catch { }
            }
        }
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}
