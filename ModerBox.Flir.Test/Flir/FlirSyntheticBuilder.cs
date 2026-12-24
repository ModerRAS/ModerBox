using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ModerBox.Flir;

namespace ModerBox.Flir.Test;

/// <summary>
/// 自造的 FLIR 辐射 JPEG 夹具（只有本研究解析器需要的 APP1/FFF 记录 + EOI，不是可直接显示的图片）。
/// 结构与真实文件一致：APP1 'FLIR\0'+3 字节前缀 + FFF；FFF 目录项 +0x0c 偏移 / +0x10 长度。
/// 这样测试不依赖第三方图片的版权。
/// </summary>
internal static class FlirSyntheticBuilder {
    public static byte[] BuildCameraInfo(string model = "TESTCAM", string? serialNumber = null) {
        var data = new byte[0x340];
        data[0] = 0x02; data[1] = 0x00; // little-endian marker 0x0002 (父 FFF 是大端，所以需切换)

        void F(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);
        F(0x20, 0.95f); F(0x24, 1.0f); F(0x28, 293.15f); F(0x2C, 293.15f); F(0x30, 293.15f); F(0x34, 1.0f); F(0x3C, 0.5f);
        F(0x58, 17837.531f); F(0x5C, 1450.4f); F(0x60, 1.0f);
        F(0x70, 0.006569f); F(0x74, 0.01262f); F(0x78, -0.002276f); F(0x7C, -0.00667f); F(0x80, 1.9f);
        F(0x90, 393.15f); F(0x94, 233.15f);
        Encoding.ASCII.GetBytes(model).CopyTo(data.AsSpan(0xD4));
        if (serialNumber is not null) Encoding.ASCII.GetBytes(serialNumber).CopyTo(data.AsSpan(0x104));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0x308), -1143);
        F(0x30C, 0.012332781f);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x310), 2748);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x312), 49673);
        return data;
    }

    public static byte[] BuildJpeg(byte[] rawData, byte[]? measurementInfo = null, int? embeddedWidth = null,
        int? embeddedHeight = null, int chunkSize = 0, byte[]? cameraInfo = null, string? exifDateTaken = null) {
        var records = new List<(ushort Type, byte[] Data)> {
            (0x20, cameraInfo ?? BuildCameraInfo()),
            (0x01, rawData),
        };
        if (measurementInfo is not null) records.Add((0x21, measurementInfo));
        if (embeddedWidth is > 0 && embeddedHeight is > 0) records.Add((0x0E, BuildEmbeddedDims(embeddedWidth.Value, embeddedHeight.Value)));

        var fff = BuildFff(records);
        if (chunkSize <= 0) chunkSize = fff.Length;

        using var jpeg = new MemoryStream();
        jpeg.Write([0xFF, 0xD8]);
        if (exifDateTaken is not null) {
            var tiff = BuildExifDateTimeTiff(exifDateTaken);
            jpeg.WriteByte(0xFF); jpeg.WriteByte(0xE1);
            var payloadLength = 6 + tiff.Length;
            jpeg.WriteByte((byte)((payloadLength + 2) >> 8)); jpeg.WriteByte((byte)(payloadLength + 2));
            jpeg.Write("Exif\0\0"u8);
            jpeg.Write(tiff);
        }
        for (var offset = 0; offset < fff.Length; offset += chunkSize) {
            var count = Math.Min(chunkSize, fff.Length - offset);
            var payloadLength = 8 + count;
            jpeg.WriteByte(0xFF); jpeg.WriteByte(0xE1);
            jpeg.WriteByte((byte)((payloadLength + 2) >> 8)); jpeg.WriteByte((byte)(payloadLength + 2));
            jpeg.Write("FLIR\0"u8);
            jpeg.Write([0x00, 0x01, 0x00]); // FLIR 前缀后 3 字节填充（真实文件里是版本标记）
            jpeg.Write(fff.AsSpan(offset, count));
        }
        jpeg.Write([0xFF, 0xD9]);
        return jpeg.ToArray();
    }

    private static byte[] BuildExifDateTimeTiff(string text) {
        var ascii = Encoding.ASCII.GetBytes(text + "\0");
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
        return tiff;
    }

    private static byte[] BuildFff(List<(ushort Type, byte[] Data)> records) {
        const int dirOffset = 0x40;
        var headerSize = dirOffset + records.Count * 0x20;
        var total = headerSize + records.Sum(r => r.Data.Length);
        var fff = new byte[total];
        fff[0] = (byte)'F'; fff[1] = (byte)'F'; fff[2] = (byte)'F'; fff[3] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(0x14), 100);
        BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(0x18), dirOffset);
        BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(0x1C), (uint)records.Count);

        var cursor = headerSize;
        for (var i = 0; i < records.Count; i++) {
            var entry = dirOffset + i * 0x20;
            BinaryPrimitives.WriteUInt16BigEndian(fff.AsSpan(entry), records[i].Type);
            BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(entry + 0x0C), (uint)cursor);
            BinaryPrimitives.WriteUInt32BigEndian(fff.AsSpan(entry + 0x10), (uint)records[i].Data.Length);
            records[i].Data.CopyTo(fff.AsSpan(cursor));
            cursor += records[i].Data.Length;
        }
        return fff;
    }

    public static byte[] BuildEmbeddedDims(int width, int height) {
        var data = new byte[0x20];
        data[0] = 0x03; data[1] = 0x00; // 小端标记 3 → 父级大端读为 0x0300，需要切换
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)height);
        return data;
    }

    public static byte[] BuildRawDataPng(ushort[] values, int width, int height, int[]? rowFilters = null) {
        CheckValues(values, width, height);
        var png = EncodeGray16Png(values, width, height, rowFilters);
        var data = new byte[0x20 + png.Length];
        WriteRawHeader(data, width, height);
        png.CopyTo(data.AsSpan(0x20));
        return data;
    }

    public static byte[] BuildRawDataTiff(ushort[] values, int width, int height) {
        CheckValues(values, width, height);
        const int count = 10;
        const int ifdOffset = 8;
        var dataOffset = ifdOffset + 2 + count * 12 + 4;
        var tiff = new byte[dataOffset + values.Length * 2];
        tiff[0] = (byte)'I'; tiff[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), ifdOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(ifdOffset), count);

        var entry = ifdOffset + 2;
        void AddEntry(ushort tag, ushort type, uint n, uint value) {
            BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry), tag);
            BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry + 2), type);
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(entry + 4), n);
            if (type == 3) BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry + 8), (ushort)value);
            else BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(entry + 8), value);
            entry += 12;
        }
        AddEntry(256, 4, 1, (uint)width);
        AddEntry(257, 4, 1, (uint)height);
        AddEntry(258, 3, 1, 16);
        AddEntry(259, 3, 1, 1);
        AddEntry(262, 3, 1, 1);
        AddEntry(273, 4, 1, (uint)dataOffset);
        AddEntry(277, 3, 1, 1);
        AddEntry(278, 4, 1, (uint)height);
        AddEntry(279, 4, 1, (uint)(values.Length * 2));
        AddEntry(339, 3, 1, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(entry), 0);
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(dataOffset + i * 2), values[i]);

        var data = new byte[0x20 + tiff.Length];
        WriteRawHeader(data, width, height);
        tiff.CopyTo(data.AsSpan(0x20));
        return data;
    }

    public static byte[] BuildRawDataRaw(ushort[] values, int width, int height) {
        CheckValues(values, width, height);
        var data = new byte[0x20 + values.Length * 2];
        WriteRawHeader(data, width, height);
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x20 + i * 2), values[i]);
        return data;
    }

    public static byte[] BuildMeasurementInfo(params (ushort Type, ushort[] Parameters, string Label)[] measurements) {
        using var stream = new MemoryStream();
        var header = new byte[12];
        header[0] = 0x02; header[1] = 0x00; // 小端
        stream.Write(header);
        foreach (var measurement in measurements) {
            var coordinateLength = measurement.Parameters.Length * 2;
            var recordLength = 0x24 + coordinateLength + measurement.Label.Length * 2;
            if (recordLength < 0x28) recordLength = 0x28;
            var record = new byte[recordLength];
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0), (ushort)recordLength);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)coordinateLength);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x0A), measurement.Type);
            for (var i = 0; i < measurement.Parameters.Length; i++) {
                BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x24 + i * 2), measurement.Parameters[i]);
            }
            for (var i = 0; i < measurement.Label.Length; i++) {
                BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x24 + coordinateLength + i * 2), measurement.Label[i]);
            }
            stream.Write(record);
        }
        return stream.ToArray();
    }

    /// <summary>
    /// FLIR T660 实测的紧凑 MeasurementInfo：Area=60 字节（几何 X,Y,W,H），Spot=56 字节（X,Y）。
    /// 字节模板与用户提供的真实 T660 图片中的 0x21 记录一致，仅替换末尾几何字段。
    /// </summary>
    public static byte[] BuildT660CompactMeasurement(bool area, ushort x, ushort y, ushort width = 0, ushort height = 0) {
        const string areaHex = "01000c0024000000000000000000000108000400000002000100000001000c0002008000000000000000000000000000d400a400d600960031000000";
        const string spotHex = "01000c0024000000000000000000000104000400000001000100000001000202010080000000000000000000000000003101f70031000000";
        var data = Convert.FromHexString(area ? areaHex : spotHex);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(48), x);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(50), y);
        if (area) {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(52), width);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(54), height);
        }
        return data;
    }

    /// <summary>
    /// FLIR T660 实测的多区域详细 MeasurementInfo：12 字节头 + 每区域 84 字节块（与第一代记录同布局）+ 40 字节尾。
    /// </summary>
    public static byte[] BuildT660DetailedAreaMeasurements(params (string Label, ushort X, ushort Y, ushort Width, ushort Height)[] areas) {
        using var stream = new MemoryStream();
        var header = Convert.FromHexString("01000c002400000000000000");
        stream.Write(header);
        foreach (var area in areas) {
            var block = new byte[84];
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(0), 84);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4), 8);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(0x0A), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(0x24), area.X);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(0x26), area.Y);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(0x28), area.Width);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(0x2A), area.Height);
            for (var i = 0; i < area.Label.Length; i++) {
                BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(0x2C + i * 2), area.Label[i]);
            }
            stream.Write(block);
        }
        stream.Write(new byte[40]);
        return stream.ToArray();
    }

    private static void CheckValues(ushort[] values, int width, int height) {
        if (width <= 0 || height <= 0 || values.Length != width * height) throw new ArgumentException("尺寸与像素数不一致");
    }

    private static void WriteRawHeader(byte[] data, int width, int height) {
        data[0] = 0x02; data[1] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)height);
    }

    private static byte[] EncodeGray16Png(ushort[] values, int width, int height, int[]? rowFilters) {
        var stride = width * 2;
        var rawRows = new byte[height][];
        for (var y = 0; y < height; y++) {
            var row = new byte[stride];
            for (var x = 0; x < width; x++) {
                var value = values[y * width + x];
                // PNG 规范按大端存样本：写 value 的小端字节序，解码器读成大端再交换后得到 value。
                row[x * 2] = (byte)(value & 0xFF);
                row[x * 2 + 1] = (byte)(value >> 8);
            }
            rawRows[y] = row;
        }

        var filtered = new byte[height * (stride + 1)];
        for (var y = 0; y < height; y++) {
            var filter = rowFilters is { Length: > 0 } ? rowFilters[y % rowFilters.Length] : 0;
            var rowStart = y * (stride + 1);
            filtered[rowStart] = (byte)filter;
            var row = rawRows[y];
            for (var x = 0; x < stride; x++) {
                var left = x >= 2 ? row[x - 2] : 0;
                var up = y > 0 ? rawRows[y - 1][x] : 0;
                var upLeft = y > 0 && x >= 2 ? rawRows[y - 1][x - 2] : 0;
                var predictor = filter switch {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) >> 1,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new ArgumentOutOfRangeException(nameof(rowFilters), $"非法 PNG 过滤器 {filter}"),
                };
                filtered[rowStart + 1 + x] = (byte)((row[x] - predictor) & 0xFF);
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(filtered);

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 16; ihdr[9] = 0; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(png, "IHDR", ihdr);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static int Paeth(int a, int b, int c) {
        var p = a + b - c; var pa = Math.Abs(p - a); var pb = Math.Abs(p - b); var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream stream, string type, byte[] data) {
        var length = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length); stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type); stream.Write(typeBytes); stream.Write(data);
        var crcInput = new byte[typeBytes.Length + data.Length];
        typeBytes.CopyTo(crcInput, 0); data.CopyTo(crcInput, typeBytes.Length);
        var crc = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(crcInput)); stream.Write(crc);
    }

    private static uint Crc32(byte[] data) {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
