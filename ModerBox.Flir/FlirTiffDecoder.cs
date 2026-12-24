using System.Buffers.Binary;

namespace ModerBox.Flir;

/// <summary>
/// 最小 TIFF 读取器，只处理 DJI/FLIR RawData 中常见的未压缩、16 位灰度、单条带/多条带 TIFF。
/// （如 zenmuse_xtr.jpg 的 640×512 原始热图。）
/// </summary>
internal static class FlirTiffDecoder {
    public static bool HasSignature(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && ((data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0) ||
                             (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42));

    public static (int Width, int Height, ushort[] Samples) DecodeGray16(byte[] data) {
        if (!HasSignature(data)) throw new FlirFormatException("不是有效的 TIFF 数据");
        var little = data[0] == 'I';

        ushort U16(int offset) => little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
        uint U32(int offset) => little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));

        if (U16(2) != 42) throw new FlirFormatException("TIFF 魔数非法");
        var ifdOffset = checked((int)U32(4));
        if (ifdOffset < 0 || ifdOffset + 2 > data.Length) throw new FlirFormatException("TIFF IFD 偏移越界");
        var count = U16(ifdOffset);
        if (ifdOffset + 2 + count * 12 > data.Length) throw new FlirFormatException("TIFF IFD 被截断");

        var entries = new Dictionary<ushort, long[]>();
        for (var i = 0; i < count; i++) {
            var entry = ifdOffset + 2 + i * 12;
            var tag = U16(entry);
            var type = U16(entry + 2);
            var valueCount = U32(entry + 4);
            var size = type switch { 1 => 1, 3 => 2, 4 => 4, _ => 0 };
            if (size == 0) continue;
            var total = (long)valueCount * size;
            if (total > int.MaxValue) throw new FlirFormatException($"TIFF 标签 {tag} 数据过大");
            var valueOffset = total <= 4 ? entry + 8 : checked((int)U32(entry + 8));
            if (valueOffset < 0 || valueOffset + total > data.Length) continue;
            var values = new long[valueCount];
            for (var j = 0; j < valueCount; j++) {
                values[j] = type switch {
                    1 => data[valueOffset + j],
                    3 => U16(valueOffset + j * 2),
                    4 => U32(valueOffset + j * 4),
                    _ => 0,
                };
            }
            entries[tag] = values;
        }

        long First(ushort tag, long fallback = 0) => entries.TryGetValue(tag, out var v) && v.Length > 0 ? v[0] : fallback;
        var width = checked((int)First(256));
        var height = checked((int)First(257));
        if (width <= 0 || height <= 0) throw new FlirFormatException("TIFF 尺寸缺失");

        if (entries.TryGetValue(258, out var bits) && bits.Any(b => b != 16)) {
            throw new FlirFormatException("不支持的 TIFF 位深（仅支持 16 位灰度）");
        }
        var compression = First(259, 1);
        if (compression != 1) throw new FlirFormatException($"不支持的 TIFF 压缩方式 {compression}（仅支持未压缩）");
        if (First(277, 1) != 1) throw new FlirFormatException("不支持的 TIFF：仅支持单通道灰度");
        if (First(317, 1) != 1) throw new FlirFormatException("不支持的 TIFF 预测器");
        if (First(284, 1) != 1) throw new FlirFormatException("不支持的 TIFF 平面排列");
        if (entries.TryGetValue(339, out var sampleFormats) && sampleFormats.Any(f => f != 1 && f != 0)) {
            throw new FlirFormatException("不支持的 TIFF 采样格式（仅支持无符号整数）");
        }

        if (!entries.TryGetValue(273, out var offsets) || !entries.TryGetValue(279, out var byteCounts)) {
            throw new FlirFormatException("TIFF 缺少 StripOffsets/StripByteCounts");
        }
        if (offsets.Length != byteCounts.Length) throw new FlirFormatException("TIFF 条带表长度不一致");

        var totalBytes = checked(width * height * 2);
        var rawBytes = new byte[totalBytes];
        var written = 0;
        for (var i = 0; i < offsets.Length; i++) {
            var offset = checked((int)offsets[i]);
            var byteCount = checked((int)byteCounts[i]);
            if (offset < 0 || byteCount < 0 || offset + byteCount > data.Length) throw new FlirFormatException("TIFF 条带越界");
            var take = Math.Min(byteCount, totalBytes - written);
            Buffer.BlockCopy(data, offset, rawBytes, written, take);
            written += take;
        }
        if (written < totalBytes) throw new FlirFormatException("TIFF 像素数据不足");

        var samples = new ushort[checked(width * height)];
        for (var i = 0; i < samples.Length; i++) {
            samples[i] = little
                ? BinaryPrimitives.ReadUInt16LittleEndian(rawBytes.AsSpan(i * 2, 2))
                : BinaryPrimitives.ReadUInt16BigEndian(rawBytes.AsSpan(i * 2, 2));
        }
        return (width, height, samples);
    }
}
