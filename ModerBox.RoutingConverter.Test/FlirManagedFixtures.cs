using System.Buffers.Binary;
using System.Text;

namespace ModerBox.RoutingConverter.Test;

/// <summary>Independent synthetic FLIR JPEG fixture for managed-reader adapter tests; no real camera sample is committed.</summary>
internal static class FlirManagedFixtures
{
    public static ushort[] Values => [12000, 13000, 14000, 15000, 16000, 17000, 18000, 19000];

    public static byte[] BuildCameraInfo(string model = "FLIR SC660", string serialNumber = "404003980")
    {
        var data = new byte[0x340];
        BinaryPrimitives.WriteUInt16LittleEndian(data, 2); // sub-record marker switches from parent big-endian
        void F(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);
        F(0x20, 0.95f); F(0x24, 1.0f); F(0x28, 293.15f); F(0x2C, 293.15f); F(0x30, 293.15f); F(0x34, 1.0f); F(0x3C, 0.5f);
        F(0x58, 17837.531f); F(0x5C, 1450.4f); F(0x60, 1.0f);
        F(0x70, 0.006569f); F(0x74, 0.01262f); F(0x78, -0.002276f); F(0x7C, -0.00667f); F(0x80, 1.9f);
        F(0x90, 393.15f); F(0x94, 233.15f);
        Encoding.ASCII.GetBytes(model).CopyTo(data.AsSpan(0xD4));
        Encoding.ASCII.GetBytes(serialNumber).CopyTo(data.AsSpan(0x104));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0x308), -1143);
        F(0x30C, 0.012332781f);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x310), 2748);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x312), 49673);
        return data;
    }

    public static byte[] BuildRawData(ushort[] values, int width, int height)
    {
        if (values.Length != width * height) throw new ArgumentException("pixel count");
        var data = new byte[0x20 + values.Length * 2];
        BinaryPrimitives.WriteUInt16LittleEndian(data, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)height);
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x20 + i * 2), values[i]);
        return data;
    }

    public static byte[] BuildJpeg(ushort[] values, int width, int height, string? exifDate = "2013:05:09 20:22:23", int chunkSize = 37)
    {
        var records = new List<(ushort Type, byte[] Data)> { (0x20, BuildCameraInfo()), (0x01, BuildRawData(values, width, height)) };
        var fff = BuildFff(records);
        using var jpeg = new MemoryStream();
        jpeg.Write([0xFF, 0xD8]);
        if (exifDate is not null)
        {
            var ascii = Encoding.ASCII.GetBytes(exifDate + "\0");
            var tiff = new byte[26 + ascii.Length];
            tiff[0] = (byte)'M'; tiff[1] = (byte)'M';
            BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(2), 42);
            BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(4), 8);
            BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(8), 1);
            BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(10), 0x0132);
            BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(12), 2);
            BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(14), (uint)ascii.Length);
            BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(18), 26);
            ascii.CopyTo(tiff.AsSpan(26));
            var payloadLength = 6 + tiff.Length;
            jpeg.WriteByte(0xFF); jpeg.WriteByte(0xE1);
            jpeg.WriteByte((byte)((payloadLength + 2) >> 8)); jpeg.WriteByte((byte)(payloadLength + 2));
            jpeg.Write("Exif\0\0"u8); jpeg.Write(tiff);
        }
        for (var offset = 0; offset < fff.Length; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, fff.Length - offset);
            var payloadLength = 8 + count;
            jpeg.WriteByte(0xFF); jpeg.WriteByte(0xE1);
            jpeg.WriteByte((byte)((payloadLength + 2) >> 8)); jpeg.WriteByte((byte)(payloadLength + 2));
            jpeg.Write("FLIR\0"u8);
            jpeg.Write([0x00, 0x01, 0x00]);
            jpeg.Write(fff.AsSpan(offset, count));
        }
        jpeg.Write([0xFF, 0xD9]);
        return jpeg.ToArray();
    }

    private static byte[] BuildFff(List<(ushort Type, byte[] Data)> records)
    {
        const int dirOffset = 0x40;
        var headerSize = dirOffset + records.Count * 0x20;
        var fff = new byte[headerSize + records.Sum(r => r.Data.Length)];
        fff[0] = (byte)'F'; fff[1] = (byte)'F'; fff[2] = (byte)'F';
        BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(0x14), 100);
        BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(0x18), dirOffset);
        BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(0x1C), (uint)records.Count);
        var cursor = headerSize;
        for (var i = 0; i < records.Count; i++)
        {
            var entry = dirOffset + i * 0x20;
            BinaryPrimitives.WriteUInt16BigEndian(fff.AsSpan(entry), records[i].Type);
            BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(entry + 0x0C), (uint)cursor);
            BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(entry + 0x10), (uint)records[i].Data.Length);
            records[i].Data.CopyTo(fff.AsSpan(cursor));
            cursor += records[i].Data.Length;
        }
        return fff;
    }

    public static byte[] ExtractFlirPayload(byte[] jpeg)
    {
        using var fff = new MemoryStream();
        var i = 2;
        while (i + 4 <= jpeg.Length)
        {
            if (jpeg[i] != 0xFF) { i++; continue; }
            var marker = jpeg[i + 1];
            var length = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (marker == 0xE1)
            {
                var payload = i + 4;
                var payloadLength = length - 2;
                if (payloadLength >= 8 && jpeg.AsSpan(payload, 5).SequenceEqual("FLIR\0"u8)) fff.Write(jpeg, payload + 8, payloadLength - 8);
            }
            i += 2 + length;
            if (marker == 0xDA || marker == 0xD9) break;
        }
        return fff.ToArray();
    }
}
