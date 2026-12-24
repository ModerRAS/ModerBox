using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace ModerBox.Flir;

/// <summary>只解码 FLIR RawData 里会出现的 16 位灰度 PNG（非隔行）。返回 PNG 规范的大端数值。</summary>
internal static class FlirPngDecoder {
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool HasSignature(ReadOnlySpan<byte> data) =>
        data.Length >= Signature.Length && data[..Signature.Length].SequenceEqual(Signature);

    public static (int Width, int Height, ushort[] Samples) DecodeGray16(byte[] data) {
        if (!HasSignature(data)) throw new FlirFormatException("不是有效的 PNG 数据");

        var width = 0; var height = 0; var sawIhdr = false; var sawIend = false;
        using var idat = new MemoryStream();
        var position = Signature.Length;
        while (position + 12 <= data.Length) {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position, 4));
            if (length > int.MaxValue) throw new FlirFormatException("PNG 块长度非法");
            var chunkLength = (int)length;
            if (position + 12L + chunkLength > data.Length) throw new FlirFormatException("PNG 数据被截断");

            var chunkType = Encoding.ASCII.GetString(data, position + 4, 4);
            var payload = data.AsSpan(position + 8, chunkLength);
            switch (chunkType) {
                case "IHDR": {
                    if (chunkLength != 13) throw new FlirFormatException("PNG IHDR 长度非法");
                    width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload[..4]));
                    height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4)));
                    var bitDepth = payload[8];
                    var colorType = payload[9];
                    var compression = payload[10];
                    var filter = payload[11];
                    var interlace = payload[12];
                    if (width <= 0 || height <= 0) throw new FlirFormatException("PNG 尺寸非法");
                    if (bitDepth != 16 || colorType != 0) {
                        throw new FlirFormatException($"不支持的 FLIR 原始热图 PNG 格式: bitDepth={bitDepth}, colorType={colorType}（预期 16 位灰度）");
                    }
                    if (compression != 0 || filter != 0 || interlace != 0) {
                        throw new FlirFormatException("不支持压缩/隔行的 FLIR 原始热图 PNG");
                    }
                    sawIhdr = true;
                    break;
                }
                case "IDAT":
                    idat.Write(payload);
                    break;
                case "IEND":
                    sawIend = true;
                    break;
            }

            position += 12 + chunkLength;
            if (sawIend) break;
        }

        if (!sawIhdr || idat.Length == 0) throw new FlirFormatException("PNG 缺少 IHDR/IDAT");

        var stride = checked(width * 2);
        var expected = checked((stride + 1) * height);
        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress, leaveOpen: true);
        using var inflated = new MemoryStream(expected);
        zlib.CopyTo(inflated);
        var filtered = inflated.ToArray();
        if (filtered.Length < expected) throw new FlirFormatException("PNG 解压后的像素数据不足");

        var pixelBytes = new byte[height * stride];
        for (var y = 0; y < height; y++) {
            var rowStart = y * (stride + 1);
            var filterType = filtered[rowStart];
            var source = rowStart + 1;
            var destination = y * stride;
            for (var x = 0; x < stride; x++) {
                var raw = filtered[source + x];
                var left = x >= 2 ? pixelBytes[destination + x - 2] : 0;
                var up = y > 0 ? pixelBytes[destination - stride + x] : 0;
                var upLeft = y > 0 && x >= 2 ? pixelBytes[destination - stride + x - 2] : 0;
                var value = filterType switch {
                    0 => raw,
                    1 => raw + left,
                    2 => raw + up,
                    3 => raw + ((left + up) >> 1),
                    4 => raw + Paeth(left, up, upLeft),
                    _ => throw new FlirFormatException($"未知的 PNG 行过滤类型 {filterType}"),
                };
                pixelBytes[destination + x] = (byte)(value & 0xFF);
            }
        }

        var samples = new ushort[checked(width * height)];
        for (var i = 0; i < samples.Length; i++) {
            samples[i] = BinaryPrimitives.ReadUInt16BigEndian(pixelBytes.AsSpan(i * 2, 2));
        }

        return (width, height, samples);
    }

    private static int Paeth(int a, int b, int c) {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }
}
