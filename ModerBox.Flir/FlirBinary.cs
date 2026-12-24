using System.Buffers.Binary;
using System.Text;

namespace ModerBox.Flir;

internal static class FlirBinary {
    /// <summary>
    /// FLIR 子记录（CameraInfo / RawData / MeasInfo / EmbeddedImage）自带字节序约定：
    /// 先按父级 FFF 的字节序读开头的 u16；若 &gt;= 0x100 则切换字节序（与 ExifTool 的 ToggleByteOrder 一致）。
    /// </summary>
    public static bool DetectSubLittleEndian(ReadOnlySpan<byte> data, bool parentLittleEndian) {
        if (data.Length < 2) return parentLittleEndian;
        var valueInParentOrder = parentLittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);
        return valueInParentOrder >= 0x100 ? !parentLittleEndian : parentLittleEndian;
    }

    public static ushort ReadU16(ReadOnlySpan<byte> data, int offset, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)) : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));

    public static uint ReadU32(ReadOnlySpan<byte> data, int offset, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4)) : BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));

    public static float ReadSingle(ReadOnlySpan<byte> data, int offset, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4)) : BinaryPrimitives.ReadSingleBigEndian(data.Slice(offset, 4));

    public static string ReadAscii(ReadOnlySpan<byte> data, int offset, int maxLength) {
        if (offset >= data.Length) return string.Empty;
        var length = Math.Min(maxLength, data.Length - offset);
        var text = Encoding.ASCII.GetString(data.Slice(offset, length));
        var zero = text.IndexOf('\0');
        if (zero >= 0) text = text[..zero];
        return text.Trim();
    }
}
