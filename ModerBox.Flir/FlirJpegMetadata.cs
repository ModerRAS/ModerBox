using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace ModerBox.Flir;

/// <summary>从 FLIR JPEG 的标准 EXIF APP1 段读取拍摄时间；不参与热像像素与测温解码。</summary>
internal static class FlirJpegMetadata {
    private const int TagDateTime = 0x0132;
    private const int TagExifIfd = 0x8769;
    private const int TagDateTimeOriginal = 0x9004;
    private const int TagDateTimeDigitized = 0x9003;
    private static readonly string[] DateFormats = ["yyyy:MM:dd HH:mm:ss"];

    public static DateTime? TryReadDateTaken(byte[] jpegBytes) {
        if (jpegBytes.Length < 4 || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8) return null;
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
                var payload = i + 4;
                var payloadLength = length - 2;
                if (payloadLength >= 6 &&
                    jpegBytes[payload] == 'E' && jpegBytes[payload + 1] == 'x' &&
                    jpegBytes[payload + 2] == 'i' && jpegBytes[payload + 3] == 'f' &&
                    jpegBytes[payload + 4] == 0 && jpegBytes[payload + 5] == 0) {
                    var date = TryReadExifDateTime(jpegBytes, payload + 6, payloadLength - 6);
                    if (date.HasValue) return date;
                }
            }
            i += 2 + length;
            if (marker == 0xDA) break;
        }
        return null;
    }

    private static DateTime? TryReadExifDateTime(byte[] data, int tiffStart, int tiffLength) {
        if (tiffLength < 8 || tiffStart < 0 || tiffStart + 8 > data.Length || tiffStart + tiffLength > data.Length) return null;
        bool little;
        if (data[tiffStart] == 'I' && data[tiffStart + 1] == 'I') little = true;
        else if (data[tiffStart] == 'M' && data[tiffStart + 1] == 'M') little = false;
        else return null;
        if (ReadU16(data, tiffStart + 2, little) != 42) return null;
        var ifd0Offset = ReadU32(data, tiffStart + 4, little);
        var ifd0 = ReadIfd(data, tiffStart, tiffLength, ifd0Offset, little);
        if (ifd0 is null) return null;

        var exifPointer = ifd0.FirstOrDefault(e => e.Tag == TagExifIfd && e.Type == 4 && e.Count == 1);
        if (exifPointer.Tag == TagExifIfd) {
            var exifOffset = ReadU32(data, tiffStart + exifPointer.ValueOffset, little);
            var exif = ReadIfd(data, tiffStart, tiffLength, exifOffset, little);
            if (exif is not null) {
                var date = ReadDateTag(data, tiffStart, tiffLength, little, exif,
                    TagDateTimeOriginal, TagDateTimeDigitized);
                if (date.HasValue) return date;
            }
        }
        return ReadDateTag(data, tiffStart, tiffLength, little, ifd0, TagDateTimeOriginal, TagDateTimeDigitized, TagDateTime);
    }

    private readonly record struct IfdEntry(ushort Tag, ushort Type, uint Count, int ValueOffset);

    private static List<IfdEntry>? ReadIfd(byte[] data, int tiffStart, int tiffLength, uint offset, bool little) {
        if (offset > int.MaxValue || offset > (uint)tiffLength - 2u) return null;
        var pos = tiffStart + (int)offset;
        var count = ReadU16(data, pos, little);
        if (count > 1024 || (long)count * 12 + 2 > (long)tiffLength - offset) return null;
        var entries = new List<IfdEntry>(count);
        for (var i = 0; i < count; i++) {
            var relative = (int)offset + 2 + i * 12;
            var entry = tiffStart + relative;
            entries.Add(new IfdEntry(ReadU16(data, entry, little), ReadU16(data, entry + 2, little),
                ReadU32(data, entry + 4, little), relative + 8));
        }
        return entries;
    }

    private static DateTime? ReadDateTag(byte[] data, int tiffStart, int tiffLength, bool little,
        List<IfdEntry> entries, params ushort[] tags) {
        foreach (var tag in tags) {
            var entry = entries.FirstOrDefault(e => e.Tag == tag && e.Type == 2 && e.Count > 0 && e.Count <= 64);
            if (entry.Tag != tag) continue;
            var valueField = entry.Count <= 4 ? entry.ValueOffset : checked((int)ReadU32(data, tiffStart + entry.ValueOffset, little));
            if (valueField < 0 || valueField > tiffLength - (int)entry.Count) continue;
            var raw = data.AsSpan(tiffStart + valueField, (int)entry.Count);
            var nul = raw.IndexOf((byte)0);
            if (nul >= 0) raw = raw[..nul];
            var text = Encoding.ASCII.GetString(raw).Trim();
            if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified);
        }
        return null;
    }

    private static ushort ReadU16(byte[] data, int offset, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
    private static uint ReadU32(byte[] data, int offset, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
}
