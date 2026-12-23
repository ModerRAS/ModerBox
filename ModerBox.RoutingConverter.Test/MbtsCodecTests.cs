using System.Buffers.Binary;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("Mbts")]
public sealed class MbtsCodecTests
{
    private static ThermalImageSnapshot Sample() => new()
    {
        Width = 2,
        Height = 2,
        Temperatures = new[] { 1.5f, -0.0f, float.NaN, 123.456f },
        DateTaken = new DateTime(2026, 12, 23, 16, 45, 54, 321, DateTimeKind.Utc),
        CameraModel = "FLIR T540 中文",
        CameraSerialNumber = "SN-123456",
        Emissivity = 0.95,
        Distance = 12.345,
        AtmosphericTemperature = -10.5,
        RelativeHumidity = 0.456,
        ReflectedTemperature = 22.75,
        MaxTemperature = 57.125,
        MinTemperature = -3.5,
        VisualJpeg = new byte[] { 0xFF, 0xD8, 0x00, 0x7F, 0x80, 0xFF, 0xD9 },
        RawData = new byte[] { 0x00, 0xDE, 0xAD, 0xBE, 0xEF, 0x7F },
    };

    private static byte[] WriteBytes(ThermalImageSnapshot snapshot)
    {
        using var ms = new MemoryStream();
        ThermalSnapshotBinaryCodec.WriteTo(ms, snapshot);
        return ms.ToArray();
    }

    private static ThermalImageSnapshot ReadBytes(byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        return ThermalSnapshotBinaryCodec.ReadFrom(ms);
    }

    private static void ExpectException<T>(Action action, string? contains = null) where T : Exception
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Assert.IsInstanceOfType(ex, typeof(T), $"Expected {typeof(T).Name}, got {ex.GetType().Name}: {ex.Message}");
            if (contains != null) StringAssert.Contains(ex.Message, contains);
            return;
        }
        Assert.Fail($"Expected {typeof(T).Name} but no exception was thrown.");
    }

    [TestMethod]
    public void WriteTo_ThenReadFrom_RoundTripsEveryFieldAndLeavesStreamOpen()
    {
        var source = Sample();
        byte[] bytes = WriteBytes(source);

        using var stream = new MemoryStream();
        ThermalSnapshotBinaryCodec.WriteTo(stream, source);
        Assert.IsTrue(stream.CanRead && stream.CanWrite && stream.CanSeek, "WriteTo must not close the caller stream");
        Assert.AreEqual(bytes.Length, stream.Length);
        Assert.AreEqual(bytes.Length, stream.Position);
        stream.Position = 0;
        var read = ThermalSnapshotBinaryCodec.ReadFrom(stream);
        Assert.IsTrue(stream.CanRead && stream.CanWrite && stream.CanSeek, "ReadFrom must not close the caller stream");

        Assert.AreEqual(source.Width, read.Width);
        Assert.AreEqual(source.Height, read.Height);
        Assert.AreEqual(source.Temperatures.Length, read.Temperatures.Length);
        for (int i = 0; i < source.Temperatures.Length; i++)
            Assert.AreEqual(BitConverter.SingleToInt32Bits(source.Temperatures[i]), BitConverter.SingleToInt32Bits(read.Temperatures[i]), $"temp bits [{i}]");
        Assert.AreEqual(source.DateTaken, read.DateTaken);
        Assert.AreEqual(source.DateTaken.Kind, read.DateTaken.Kind);
        Assert.AreEqual(source.CameraModel, read.CameraModel);
        Assert.AreEqual(source.CameraSerialNumber, read.CameraSerialNumber);
        AssertFloat64Bits(source.Emissivity, read.Emissivity, "Emissivity");
        AssertFloat64Bits(source.Distance, read.Distance, "Distance");
        AssertFloat64Bits(source.AtmosphericTemperature, read.AtmosphericTemperature, "AtmosphericTemperature");
        AssertFloat64Bits(source.RelativeHumidity, read.RelativeHumidity, "RelativeHumidity");
        AssertFloat64Bits(source.ReflectedTemperature, read.ReflectedTemperature, "ReflectedTemperature");
        AssertFloat64Bits(source.MaxTemperature, read.MaxTemperature, "MaxTemperature");
        AssertFloat64Bits(source.MinTemperature, read.MinTemperature, "MinTemperature");
        CollectionAssert.AreEqual(source.VisualJpeg, read.VisualJpeg);
        CollectionAssert.AreEqual(source.RawData, read.RawData);
    }

    private static void AssertFloat64Bits(double expected, double actual, string name)
    {
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual), name);
    }

    [TestMethod]
    public void WriteTo_FollowsDocumentedLittleEndianMbtsWireLayout()
    {
        var s = Sample();
        byte[] b = WriteBytes(s);

        Bits.EqualBytes("MBTS"u8.ToArray(), b.AsSpan(0, 4), "magic");
        Assert.AreEqual(1, Bits.I32(b, 4), "version");
        Assert.AreEqual(2, Bits.I32(b, 8), "width");
        Assert.AreEqual(2, Bits.I32(b, 12), "height");
        Assert.AreEqual(s.DateTaken.Ticks, Bits.I64(b, 16), "ticks");
        Assert.AreEqual((int)DateTimeKind.Utc, Bits.I32(b, 24), "datetime kind enum");
        int offset = 28;
        offset = AssertLString(b, offset, s.CameraModel);
        offset = AssertLString(b, offset, s.CameraSerialNumber);
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.Emissivity), Bits.I64(b, offset)); offset += 8;
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.Distance), Bits.I64(b, offset)); offset += 8;
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.AtmosphericTemperature), Bits.I64(b, offset)); offset += 8;
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.RelativeHumidity), Bits.I64(b, offset)); offset += 8;
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.ReflectedTemperature), Bits.I64(b, offset)); offset += 8;
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.MaxTemperature), Bits.I64(b, offset)); offset += 8;
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.MinTemperature), Bits.I64(b, offset)); offset += 8;
        Assert.AreEqual(4, Bits.I32(b, offset), "temperatureCount"); offset += 4;
        for (int i = 0; i < s.Temperatures.Length; i++)
        {
            Assert.AreEqual(BitConverter.SingleToInt32Bits(s.Temperatures[i]), Bits.I32(b, offset), $"temperature[{i}]");
            offset += 4;
        }
        Assert.AreEqual(s.VisualJpeg!.Length, Bits.I32(b, offset), "jpegByteLength"); offset += 4;
        Bits.EqualBytes(s.VisualJpeg, b.AsSpan(offset, s.VisualJpeg.Length), "jpeg bytes"); offset += s.VisualJpeg.Length;
        Assert.AreEqual(s.RawData.Length, Bits.I32(b, offset), "rawByteLength"); offset += 4;
        Bits.EqualBytes(s.RawData, b.AsSpan(offset, s.RawData.Length), "raw bytes"); offset += s.RawData.Length;
        Assert.AreEqual(b.Length, offset, "wire layout consumed all bytes");
    }

    private static int AssertLString(byte[] b, int offset, string expected)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(expected);
        Assert.AreEqual(utf8.Length, Bits.I32(b, offset), "LString length");
        offset += 4;
        Bits.EqualBytes(utf8, b.AsSpan(offset, utf8.Length), "LString UTF-8 content");
        return offset + utf8.Length;
    }

    [TestMethod]
    public void WriteTo_EmptyOptionalFields_RoundTripNullsAndKinds()
    {
        foreach (var kind in new[] { DateTimeKind.Unspecified, DateTimeKind.Utc, DateTimeKind.Local })
        {
            var s = Sample();
            s.VisualJpeg = null;
            s.RawData = Array.Empty<byte>();
            s.CameraModel = null!;
            s.CameraSerialNumber = "";
            s.DateTaken = new DateTime(2020, 1, 2, 3, 4, 5, 6, kind);
            var read = ReadBytes(WriteBytes(s));
            Assert.IsNull(read.VisualJpeg, "zero jpeg length reads back as null");
            Assert.IsNotNull(read.RawData);
            Assert.AreEqual(0, read.RawData.Length, "empty raw stays empty");
            Assert.AreEqual("", read.CameraModel, "null LString reads back as empty");
            Assert.AreEqual("", read.CameraSerialNumber);
            Assert.AreEqual(kind, read.DateTaken.Kind);
            Assert.AreEqual(s.DateTaken, read.DateTaken);
        }

        var withEmptyJpeg = Sample();
        withEmptyJpeg.VisualJpeg = Array.Empty<byte>();
        Assert.IsNull(ReadBytes(WriteBytes(withEmptyJpeg)).VisualJpeg);
    }

    [TestMethod]
    public void WriteTo_PreservesSpecialFloatDoubleBits()
    {
        var s = Sample();
        s.Temperatures = new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -0.0f };
        s.Emissivity = double.NaN;
        s.Distance = double.PositiveInfinity;
        s.AtmosphericTemperature = double.NegativeInfinity;
        s.RelativeHumidity = -0.0;
        s.ReflectedTemperature = double.MaxValue;
        s.MaxTemperature = double.Epsilon;
        s.MinTemperature = double.NaN;
        var read = ReadBytes(WriteBytes(s));
        Assert.AreEqual(BitConverter.SingleToInt32Bits(s.Temperatures[0]), BitConverter.SingleToInt32Bits(read.Temperatures[0]));
        Assert.AreEqual(BitConverter.SingleToInt32Bits(s.Temperatures[1]), BitConverter.SingleToInt32Bits(read.Temperatures[1]));
        Assert.AreEqual(BitConverter.SingleToInt32Bits(s.Temperatures[2]), BitConverter.SingleToInt32Bits(read.Temperatures[2]));
        Assert.AreEqual(BitConverter.SingleToInt32Bits(s.Temperatures[3]), BitConverter.SingleToInt32Bits(read.Temperatures[3]));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.Emissivity), BitConverter.DoubleToInt64Bits(read.Emissivity));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.Distance), BitConverter.DoubleToInt64Bits(read.Distance));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.AtmosphericTemperature), BitConverter.DoubleToInt64Bits(read.AtmosphericTemperature));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.RelativeHumidity), BitConverter.DoubleToInt64Bits(read.RelativeHumidity));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.ReflectedTemperature), BitConverter.DoubleToInt64Bits(read.ReflectedTemperature));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.MaxTemperature), BitConverter.DoubleToInt64Bits(read.MaxTemperature));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(s.MinTemperature), BitConverter.DoubleToInt64Bits(read.MinTemperature));
    }

    [TestMethod]
    public void WriteTo_InvalidSnapshots_ThrowArgumentException()
    {
        using var ms = new MemoryStream();
        ExpectException<ArgumentException>(() => ThermalSnapshotBinaryCodec.WriteTo(ms, null!));
        void Bad(Action<ThermalImageSnapshot> mutate, string why)
        {
            var s = Sample();
            mutate(s);
            try
            {
                using var target = new MemoryStream();
                ThermalSnapshotBinaryCodec.WriteTo(target, s);
                Assert.Fail($"Expected ArgumentException for {why}");
            }
            catch (ArgumentException)
            {
            }
        }
        Bad(s => s.Width = 0, "width 0");
        Bad(s => s.Height = 0, "height 0");
        Bad(s => s.Width = -1, "width negative");
        Bad(s => s.Height = -2, "height negative");
        Bad(s => s.Temperatures = null!, "temperatures null");
        Bad(s => s.Temperatures = new float[3], "temperature count mismatch");
        Bad(s => s.RawData = null!, "raw null");
    }

    [TestMethod]
    public void ReadFrom_EveryProperPrefix_ThrowsInvalidDataException()
    {
        byte[] valid = WriteBytes(Sample());
        for (int len = 0; len < valid.Length; len++)
        {
            byte[] prefix = valid.AsSpan(0, len).ToArray();
            try
            {
                using var ms = new MemoryStream(prefix, writable: false);
                ThermalSnapshotBinaryCodec.ReadFrom(ms);
                Assert.Fail($"Truncated stream of length {len}/{valid.Length} was accepted");
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    [TestMethod]
    public void ReadFrom_BadMagicVersionAndSizes_ThrowInvalidDataException()
    {
        void MutateAndExpect(int offset, int value, string why)
        {
            byte[] b = WriteBytes(Sample());
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(offset, 4), value);
            ExpectException<InvalidDataException>(() => ReadBytes(b), null);
            // preserve why in assertion output
            _ = why;
        }
        byte[] magic = WriteBytes(Sample());
        magic[0] = (byte)'X';
        ExpectException<InvalidDataException>(() => ReadBytes(magic));
        MutateAndExpect(4, 2, "version");
        MutateAndExpect(4, 0, "version zero");
        MutateAndExpect(8, 0, "width zero");
        MutateAndExpect(8, -1, "width negative");
        MutateAndExpect(12, 0, "height zero");
        MutateAndExpect(12, -1, "height negative");
    }

    [TestMethod]
    public void ReadFrom_InvalidTicks_ThrowInvalidDataException()
    {
        byte[] negativeTicks = WriteBytes(Sample());
        BinaryPrimitives.WriteInt64LittleEndian(negativeTicks.AsSpan(16, 8), -1);
        ExpectException<InvalidDataException>(() => ReadBytes(negativeTicks));

        byte[] tooLargeTicks = WriteBytes(Sample());
        BinaryPrimitives.WriteInt64LittleEndian(tooLargeTicks.AsSpan(16, 8), DateTime.MaxValue.Ticks + 1);
        ExpectException<InvalidDataException>(() => ReadBytes(tooLargeTicks));

    }

    [TestMethod]
    public void ReadFrom_MalformedLengths_ThrowInvalidDataException()
    {
        // Minimal valid buffer: Width=2 Height=1, empty strings, 2 temps, no jpeg, empty raw.
        var s = new ThermalImageSnapshot
        {
            Width = 2, Height = 1, Temperatures = new[] { 1f, 2f }, RawData = Array.Empty<byte>(),
            DateTaken = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
        };
        byte[] valid = WriteBytes(s);
        Assert.AreEqual(112, valid.Length);

        void Mutate(int offset, int value, string why)
        {
            byte[] b = (byte[])valid.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(offset, 4), value);
            try
            {
                ReadBytes(b);
                Assert.Fail($"Expected InvalidDataException: {why}");
            }
            catch (InvalidDataException)
            {
            }
        }

        // offset 28: CameraModel LString length; offset 92: temperatureCount; 104: jpeg length; 108: raw length.
        Mutate(28, -1, "negative camera string length");
        Mutate(28, 16 * 1024 * 1024 + 1, "camera string length above 16MB cap");
        Mutate(28, 1_000_000, "camera string length beyond available bytes");
        Mutate(92, -1, "negative temperature count");
        Mutate(92, 1, "temperature count not Width*Height");
        Mutate(104, -1, "negative jpeg length");
        Mutate(104, 1_000_000, "jpeg length beyond available bytes");
        Mutate(108, -1, "negative raw length");
        Mutate(108, 1_000_000, "raw length beyond available bytes");
    }

    [TestMethod]
    public void WriteToFile_CreatesParentsReplacesAtomicallyAndReadsBack()
    {
        using var tmp = TempDirectory.Create("mbts-file");
        string path = tmp.Combine("nested", "a", "snapshot.mbts");
        var first = Sample();
        ThermalSnapshotBinaryCodec.WriteToFile(path, first);
        CollectionAssert.AreEqual(WriteBytes(first), File.ReadAllBytes(path));
        Assert.AreEqual(1, Directory.GetFiles(tmp.Combine("nested", "a")).Length, "no temp residue");
        var read = ThermalSnapshotBinaryCodec.ReadFromFile(path);
        Assert.AreEqual(first.Width, read.Width);
        Assert.AreEqual(first.CameraModel, read.CameraModel);
        CollectionAssert.AreEqual(first.VisualJpeg, read.VisualJpeg);

        var second = Sample();
        second.Width = 1;
        second.Height = 1;
        second.Temperatures = new[] { 42f };
        second.CameraModel = "second";
        ThermalSnapshotBinaryCodec.WriteToFile(path, second);
        CollectionAssert.AreEqual(WriteBytes(second), File.ReadAllBytes(path));
        Assert.AreEqual(1, Directory.GetFiles(tmp.Combine("nested", "a")).Length, "replace leaves no temp residue");
        Assert.AreEqual("second", ThermalSnapshotBinaryCodec.ReadFromFile(path).CameraModel);
    }

    [TestMethod]
    public void WriteToFile_InvalidSnapshot_DoesNotReplaceExistingFile()
    {
        using var tmp = TempDirectory.Create("mbts-file-fail");
        string path = tmp.Combine("existing.mbts");
        byte[] original = WriteBytes(Sample());
        File.WriteAllBytes(path, original);
        var bad = Sample();
        bad.Width = 3;
        bad.Temperatures = new float[2];
        ExpectException<ArgumentException>(() => ThermalSnapshotBinaryCodec.WriteToFile(path, bad));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path), "existing file untouched after validation failure");
        Assert.AreEqual(1, Directory.GetFiles(tmp.Path).Length, "no temp residue after failure");
    }

    [TestMethod]
    public void ReadFromFile_MissingFilePropagatesIo_AndCorruptFileThrowsInvalidData()
    {
        using var tmp = TempDirectory.Create("mbts-read");
        ExpectException<FileNotFoundException>(() => ThermalSnapshotBinaryCodec.ReadFromFile(tmp.Combine("missing.mbts")));
        string bad = tmp.Combine("bad.mbts");
        File.WriteAllBytes(bad, new byte[] { 1, 2, 3, 4, 5 });
        ExpectException<InvalidDataException>(() => ThermalSnapshotBinaryCodec.ReadFromFile(bad));
    }
}
