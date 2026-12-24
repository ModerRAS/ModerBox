using System;
using System.Buffers.Binary;

namespace ModerBox.RoutingConverter.Internal;

/// <summary>
/// 为回退到纯托管 FLIR 读取的 .dat 合成提供与已采样原生 SDK GetData() 内存表示一致的原始负载。
/// 仅转换大端 FFF（版本字 0x14 按大端解释为 100..199）；小端 FFF 原样返回，避免未经验证的字节重排。
/// 头部/目录字节序与尾部对齐按本次实测的 FLIR SDK 2.0.14266.1000 + FLIR SC660 大端样例推导；不保证其它 SDK/相机内部表示。
/// </summary>
internal static class FlirSdkRawDataCompatibility
{
    private const int FffHeaderLength = 0x200;
    private const int DirectoryEndLimit = 10_000;

    public static byte[] FromReconstructedFff(byte[] rawFffData, byte[] jpegBytes)
    {
        if (rawFffData == null || rawFffData.Length < 0x40) return (byte[])(rawFffData ?? Array.Empty<byte>()).Clone();
        if (rawFffData[0] != (byte)'F' || rawFffData[1] != (byte)'F' || rawFffData[2] != (byte)'F' || rawFffData[3] != 0)
            return (byte[])rawFffData.Clone();
        var versionBigEndian = BinaryPrimitives.ReadUInt32BigEndian(rawFffData.AsSpan(0x14, 4));
        if (versionBigEndian is < 100 or >= 200) return (byte[])rawFffData.Clone();

        var directoryOffset = BinaryPrimitives.ReadUInt32BigEndian(rawFffData.AsSpan(0x18, 4));
        var recordCount = BinaryPrimitives.ReadUInt32BigEndian(rawFffData.AsSpan(0x1c, 4));
        if (recordCount > DirectoryEndLimit) return (byte[])rawFffData.Clone();
        var directoryEnd = directoryOffset + recordCount * 0x20UL;
        if (directoryOffset < 0x40 || directoryEnd > (ulong)rawFffData.Length) return (byte[])rawFffData.Clone();

        var segmentCount = CountFlirAppSegments(jpegBytes);
        if (segmentCount <= 0) return (byte[])rawFffData.Clone();

        var headerLength = Math.Max(FffHeaderLength, (int)directoryEnd);
        var result = new byte[checked(rawFffData.Length + segmentCount * 8)];
        rawFffData.AsSpan(0, headerLength).CopyTo(result);
        // 0x000..0x003：'FFF\0' 不变；0x004..0x03f：每个 u32 按小端内存表示反转；0x024 是 SDK 写入的 LE 1。
        for (var offset = 4; offset < 0x40; offset += 4)
            result.AsSpan(offset, 4).Reverse();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0x24, 4), 1);

        // 目录项：前两个 u16 分别转小端，其余字段按 u32 转小端；记录数据负载保持原文件中的编码。
        for (var i = 0; i < (int)recordCount; i++)
        {
            var entry = (int)directoryOffset + i * 0x20;
            (result[entry], result[entry + 1]) = (result[entry + 1], result[entry]);
            (result[entry + 2], result[entry + 3]) = (result[entry + 3], result[entry + 2]);
            for (var offset = 4; offset < 0x20; offset += 4)
                result.AsSpan(entry + offset, 4).Reverse();
        }

        rawFffData.AsSpan(headerLength).CopyTo(result.AsSpan(headerLength));
        // 尾部 segmentCount 个 8 字节槽位保持全零：已采样 SDK 的 GetData() 每个 APP1 分片多出 8 字节。
        return result;
    }

    internal static int CountFlirAppSegments(byte[] jpegBytes)
    {
        if (jpegBytes == null || jpegBytes.Length < 4 || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8) return 0;
        var count = 0;
        var i = 2;
        while (i + 4 <= jpegBytes.Length)
        {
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
                if (payloadLength >= 8 &&
                    jpegBytes[payload] == (byte)'F' && jpegBytes[payload + 1] == (byte)'L' &&
                    jpegBytes[payload + 2] == (byte)'I' && jpegBytes[payload + 3] == (byte)'R' && jpegBytes[payload + 4] == 0)
                    count++;
            }
            i += 2 + length;
            if (marker == 0xDA) break;
        }
        return count;
    }
}
