using System.Buffers.Binary;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ModerBox.RoutingConverter.Test;

/// <summary>Independent bit-level helpers. Nothing here calls the implementation under test.</summary>
internal static class Bits
{
    public static int I32(ReadOnlySpan<byte> b, int offset) => BinaryPrimitives.ReadInt32LittleEndian(b.Slice(offset, 4));
    public static short I16(ReadOnlySpan<byte> b, int offset) => BinaryPrimitives.ReadInt16LittleEndian(b.Slice(offset, 2));
    public static ushort U16(ReadOnlySpan<byte> b, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(offset, 2));
    public static long I64(ReadOnlySpan<byte> b, int offset) => BinaryPrimitives.ReadInt64LittleEndian(b.Slice(offset, 8));
    public static uint U32(ReadOnlySpan<byte> b, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(offset, 4));
    public static float F32(ReadOnlySpan<byte> b, int offset) => BitConverter.Int32BitsToSingle(I32(b, offset));

    public static void EqualBytes(byte[] expected, ReadOnlySpan<byte> actual, string what)
    {
        if (expected.Length != actual.Length)
        {
            Assert.Fail($"{what}: length expected {expected.Length}, actual {actual.Length}");
        }
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] != actual[i])
            {
                Assert.Fail($"{what}: first differing byte at relative offset {i}: expected 0x{expected[i]:X2}, actual 0x{actual[i]:X2}");
            }
        }
    }

    public static byte[] Utf16Buffer(string text, int size)
    {
        byte[] raw = Encoding.Unicode.GetBytes(text);
        int take = Math.Min(raw.Length, size - 2) & ~1;
        byte[] buffer = new byte[size];
        Array.Copy(raw, 0, buffer, 0, take);
        return buffer;
    }

    public static byte[] AsciiBuffer(string text, int size)
    {
        byte[] raw = Encoding.ASCII.GetBytes(text);
        int take = Math.Min(raw.Length, size - 1);
        byte[] buffer = new byte[size];
        Array.Copy(raw, 0, buffer, 0, take);
        return buffer;
    }

    public static long DateNumber(DateTime value) =>
        long.Parse(value.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Independent reflected CRC-32 (poly 0xEDB88320, init 0xFFFFFFFF, no final xor).</summary>
internal static class IndependentCrc32
{
    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }
        return crc;
    }
}

/// <summary>Creates a uniquely named scratch directory under the OS temp folder and removes it on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public string Path { get; }

    private TempDirectory(string path) => Path = path;

    public static TempDirectory Create(string label = "case")
    {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "moderbox-routing-validator-tests", label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new TempDirectory(root);
    }

    public string Combine(params string[] parts)
    {
        var all = new string[parts.Length + 1];
        all[0] = Path;
        Array.Copy(parts, 0, all, 1, parts.Length);
        return System.IO.Path.Combine(all);
    }

    public void Dispose()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
