using System.Buffers.Binary;

namespace ModerBox.Flir;

internal sealed class FlirRecord {
    public ushort Type { get; init; }
    public byte[] Data { get; init; } = [];
}

internal sealed class FlirFrame {
    public bool LittleEndian { get; init; }
    public List<FlirRecord> Records { get; init; } = [];
    /// <summary>去掉 JPEG APP1 封装后拼接的原始 FFF 字节（保持文件自身字节序，不含 8 字节 FLIR 段头）。</summary>
    public byte[] RawFffBytes { get; set; } = [];
    /// <summary>图像 EXIF 中的拍摄时间；缺失或无法解析时为 null。</summary>
    public DateTime? DateTaken { get; set; }
}

/// <summary>
/// 从 JPEG APP1 “FLIR\0” 段读出 FFF 记录目录并切出记录。
/// APP1 负载结构："FLIR\0"（5 字节）+ 3 字节 + FFF 数据（可跨多个 APP1 段，后段同样带 8 字节前缀）。
/// FFF 目录项 0x20 字节：+0 u16 类型、+0x0c u32 数据偏移、+0x10 u32 数据长度。
/// </summary>
internal static class FlirFffReader {
    public static FlirFrame ReadFromFile(string path) {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("FLIR 图片路径不能为空", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException($"图片不存在: {path}", path);
        var bytes = File.ReadAllBytes(path);
        return TryReadFromJpeg(bytes) ?? throw new FlirFormatException("不是 FLIR 辐射 JPEG（未找到 APP1 FLIR 段）");
    }

    public static FlirFrame? TryReadFromJpeg(byte[] jpegBytes) {
        if (jpegBytes.Length < 4 || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8) return null;

        using var fff = new MemoryStream();
        var i = 2;
        while (i + 4 <= jpegBytes.Length) {
            if (jpegBytes[i] != 0xFF) { i++; continue; }
            var marker = jpegBytes[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { i += 2; continue; }
            if (marker == 0xD9) break;

            var length = (jpegBytes[i + 2] << 8) | jpegBytes[i + 3];
            if (length < 2 || i + 2L + length > jpegBytes.Length) break;

            if (marker == 0xE1) {
                var payloadStart = i + 4;
                var payloadLength = length - 2;
                if (payloadLength >= 8 &&
                    jpegBytes[payloadStart] == 'F' && jpegBytes[payloadStart + 1] == 'L' &&
                    jpegBytes[payloadStart + 2] == 'I' && jpegBytes[payloadStart + 3] == 'R' &&
                    jpegBytes[payloadStart + 4] == 0) {
                    fff.Write(jpegBytes, payloadStart + 8, payloadLength - 8);
                }
            }

            i += 2 + length;
            if (marker == 0xDA) break;
        }

        if (fff.Length < 0x40) return null;
        var rawFff = fff.ToArray();
        var frame = ParseFff(rawFff);
        frame.RawFffBytes = rawFff;
        frame.DateTaken = FlirJpegMetadata.TryReadDateTaken(jpegBytes);
        return frame;
    }

    public static FlirFrame ParseFff(byte[] fff) {
        if (fff.Length < 0x40) throw new FlirFormatException("FFF 数据不足 0x40 字节");
        if (!(fff[3] == 0 && (fff[0] == 'F' || fff[0] == 'A') && fff[1] == 'F' && fff[2] == 'F')) {
            throw new FlirFormatException("FFF 魔数非法");
        }

        var versionBig = BinaryPrimitives.ReadUInt32BigEndian(fff.AsSpan(0x14, 4));
        var versionLittle = BinaryPrimitives.ReadUInt32LittleEndian(fff.AsSpan(0x14, 4));
        bool little;
        if (versionBig is >= 100 and < 200) little = false;
        else if (versionLittle is >= 100 and < 200) little = true;
        else throw new FlirFormatException($"不支持的 FLIR FFF 版本 (BE={versionBig}, LE={versionLittle})");

        var directoryOffset = FlirBinary.ReadU32(fff, 0x18, little);
        var count = FlirBinary.ReadU32(fff, 0x1c, little);
        if (count > 10000 || directoryOffset + (ulong)count * 0x20 > (ulong)fff.Length) {
            throw new FlirFormatException("FLIR FFF 记录目录越界");
        }

        var records = new List<FlirRecord>();
        for (var i = 0u; i < count; i++) {
            var entry = checked((int)directoryOffset + (int)i * 0x20);
            var type = FlirBinary.ReadU16(fff, entry, little);
            var dataOffset = FlirBinary.ReadU32(fff, entry + 0x0c, little);
            var dataLength = FlirBinary.ReadU32(fff, entry + 0x10, little);
            if (type == 0 || dataLength == 0) continue;
            if ((ulong)dataOffset + dataLength > (ulong)fff.Length) {
                throw new FlirFormatException($"FLIR 记录 0x{type:X2} 越界");
            }
            var data = new byte[dataLength];
            Buffer.BlockCopy(fff, (int)dataOffset, data, 0, (int)dataLength);
            records.Add(new FlirRecord { Type = type, Data = data });
        }

        return new FlirFrame { LittleEndian = little, Records = records, RawFffBytes = fff };
    }
}
