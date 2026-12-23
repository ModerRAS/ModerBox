using System.Buffers.Binary;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("Dat")]
public sealed class DatFileComposerTests
{
    private static readonly DateTime GeneratedAt = new(2026, 12, 23, 16, 45, 54, 321, DateTimeKind.Unspecified);

    private static ThermalImageSnapshot OnePixel() => new()
    {
        Width = 1,
        Height = 1,
        Temperatures = new[] { 21.25f },
        DateTaken = new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Unspecified),
        CameraModel = "FLIR",
        CameraSerialNumber = "SN",
        Emissivity = 0.95,
        Distance = 1.0,
        AtmosphericTemperature = 20.0,
        RelativeHumidity = 0.5,
        ReflectedTemperature = 20.0,
        MaxTemperature = 30.0,
        MinTemperature = 10.0,
        VisualJpeg = null,
        RawData = Array.Empty<byte>(),
    };

    private static DatCompositionRequest CreateRequest(ThermalImageSnapshot snapshot) => new()
    {
        SubstationName = "变电站",
        SubstationId = "SUB01",
        DeviceName = "设备",
        DeviceId = "DEV01",
        OriginalDeviceName = "原设备",
        OriginalMeasurementPart = "接头",
        MeasurementPointId = "MP01",
        Measurepoint = "A相",
        AbnormalImageName = "",
        ThermalImage = snapshot,
    };

    private static T Expect<T>(Action action, params string[] allowedParams) where T : Exception
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Assert.IsInstanceOfType(ex, typeof(T), $"Expected exactly {typeof(T).Name}, got {ex.GetType().Name}: {ex.Message}");
            if (allowedParams.Length > 0)
            {
                string? p = (ex as ArgumentException)?.ParamName;
                Assert.IsTrue(allowedParams.Contains(p), $"Unexpected ParamName '{p}'; allowed: {string.Join(",", allowedParams)}");
            }
            return (T)ex;
        }
        Assert.Fail($"Expected {typeof(T).Name} but no exception was thrown.");
        throw new InvalidOperationException();
    }

    private static void ExpectThrows(Type expectedType, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Assert.AreEqual(expectedType, ex.GetType(), $"Expected {expectedType.Name}, got {ex.GetType().Name}: {ex.Message}");
            return;
        }
        Assert.Fail($"Expected {expectedType.Name} but no exception was thrown.");
    }

    [TestMethod]
    public void Constants_Are_512_512_36()
    {
        Assert.AreEqual(512, DatFileComposer.OuterHeaderSize);
        Assert.AreEqual(512, DatFileComposer.InnerHeaderSize);
        Assert.AreEqual(36, DatFileComposer.TrailerSize);
    }

    [TestMethod]
    public void ComputeCrc32_KnownVectorsAndRandomData_MatchIndependentImplementation()
    {
        byte[] known = Encoding.ASCII.GetBytes("123456789");
        byte[] copy = (byte[])known.Clone();
        Assert.AreEqual(0x340BC6D9u, DatFileComposer.ComputeCrc32(known));
        CollectionAssert.AreEqual(copy, known, "ComputeCrc32 must not mutate its input");
        Assert.AreEqual(0xFFFFFFFFu, DatFileComposer.ComputeCrc32(ReadOnlySpan<byte>.Empty));
        Assert.AreEqual(IndependentCrc32.Compute(new byte[] { 0, 0, 0, 0, 0 }), DatFileComposer.ComputeCrc32(new byte[] { 0, 0, 0, 0, 0 }), "zero bytes must match the contracted algorithm, not a guessed constant");

        byte[] data = new byte[1031];
        new Random(20261223).NextBytes(data);
        Assert.AreEqual(IndependentCrc32.Compute(data), DatFileComposer.ComputeCrc32(data));
        Assert.AreEqual(IndependentCrc32.Compute(data.AsSpan(0, 127)), DatFileComposer.ComputeCrc32(data.AsSpan(0, 127)));
    }

    [TestMethod]
    public void Compose_FullSnapshot_WritesFrozen512_512_36LayoutAndAllFields()
    {
        float[] temps = { 1.5f, -0.0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 123.456f };
        byte[] jpeg = { 0x01, 0x02, 0x03, 0x7F, 0x80, 0xFE, 0xFD, 0xFC };
        byte[] raw = { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x7F, 0x80 };
        var snapshot = new ThermalImageSnapshot
        {
            Width = 3,
            Height = 2,
            Temperatures = temps,
            DateTaken = new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc),
            CameraModel = "FLIR T540",
            CameraSerialNumber = "12345678",
            Emissivity = 0.95,
            Distance = 12.5,
            AtmosphericTemperature = 20.25,
            RelativeHumidity = 0.456,
            ReflectedTemperature = 22.5,
            MaxTemperature = 57.125,
            MinTemperature = -3.5,
            VisualJpeg = jpeg,
            RawData = raw,
        };
        var request = new DatCompositionRequest
        {
            SubstationName = "测试站A",
            SubstationId = "SUB-001",
            DeviceName = "主变压器",
            DeviceId = "DEV-01",
            OriginalDeviceName = "原设备",
            OriginalMeasurementPart = "接头",
            MeasurementPointId = "MP-101",
            Measurepoint = "B相接头",
            AbnormalImageName = "",
            ThermalImage = snapshot,
        };

        byte[] dat = DatFileComposer.Compose(request, GeneratedAt);

        int tempBytes = temps.Length * 4;
        int innerLen = 512 + tempBytes + jpeg.Length + raw.Length;
        int total = 512 + innerLen + 36;
        Assert.AreEqual(total, dat.Length, "file length");
        Assert.AreEqual(total, Bits.I32(dat, 0), "outer total length field");
        Assert.AreEqual(0, Bits.I32(dat, 4));
        Assert.AreEqual(20261223164554321L, Bits.I64(dat, 8));
        Bits.EqualBytes(Bits.Utf16Buffer("测试站A", 128), dat.AsSpan(16, 128), "outer substation name");
        Bits.EqualBytes(Bits.AsciiBuffer("SUB-001", 32), dat.AsSpan(144, 32), "outer substation id");
        Assert.AreEqual(0xFF, dat[176]);
        Assert.AreEqual(4294967296.0f, Bits.F32(dat, 177));
        Assert.AreEqual(0, dat[181]);
        Bits.EqualBytes(Bits.Utf16Buffer("FLIR", 32), dat.AsSpan(182, 32), "outer FLIR marker");
        Bits.EqualBytes(Bits.Utf16Buffer("FLIR T540", 32), dat.AsSpan(214, 32), "camera model");
        Bits.EqualBytes(new byte[4], dat.AsSpan(246, 4), "outer 246..249");
        Bits.EqualBytes(Bits.AsciiBuffer("12345678", 32), dat.AsSpan(250, 32), "camera serial");
        Assert.AreEqual(9.0f, Bits.F32(dat, 282));
        Assert.AreEqual((short)1, Bits.I16(dat, 286));
        Bits.EqualBytes(new byte[224], dat.AsSpan(288, 224), "outer 288..511 zero fill");

        Assert.AreEqual(0x71, dat[512], "inner first byte");
        Assert.AreEqual(innerLen, Bits.I32(dat, 513), "inner block length");
        Assert.AreEqual(20260102030405678L, Bits.I64(dat, 517), "inner DateTaken");
        Assert.AreEqual((byte)3, dat[525], "category");
        Bits.EqualBytes(Bits.Utf16Buffer("主变压器", 128), dat.AsSpan(526, 128), "inner device name");
        Bits.EqualBytes(Bits.AsciiBuffer("DEV-01", 32), dat.AsSpan(654, 32), "inner device id");
        Bits.EqualBytes(Bits.Utf16Buffer("原设备 接头", 128), dat.AsSpan(686, 128), "inner original label");
        Bits.EqualBytes(Bits.AsciiBuffer("MP-101", 32), dat.AsSpan(814, 32), "inner measurement point id");
        Assert.AreEqual((ushort)65535, Bits.U16(dat, 846));
        Assert.AreEqual((byte)6, dat[848]);
        Assert.AreEqual((byte)17, dat[849]);
        Assert.AreEqual(3, Bits.I32(dat, 850), "width");
        Assert.AreEqual(2, Bits.I32(dat, 854), "height");
        Assert.AreEqual(jpeg.Length, Bits.I32(dat, 858), "jpeg length");
        Assert.AreEqual(raw.Length, Bits.I32(dat, 862), "raw length");
        Assert.AreEqual(BitConverter.SingleToInt32Bits((float)0.95), Bits.I32(dat, 866), "emissivity");
        Assert.AreEqual(BitConverter.SingleToInt32Bits((float)12.5), Bits.I32(dat, 870), "distance");
        Assert.AreEqual(BitConverter.SingleToInt32Bits((float)20.25), Bits.I32(dat, 874), "atmospheric temperature");
        Assert.AreEqual((byte)45, dat[878], "relative humidity");
        Assert.AreEqual(BitConverter.SingleToInt32Bits((float)22.5), Bits.I32(dat, 879), "reflected temperature");
        Assert.AreEqual(BitConverter.SingleToInt32Bits((float)57.125), Bits.I32(dat, 883), "max temperature");
        Assert.AreEqual(BitConverter.SingleToInt32Bits((float)-3.5), Bits.I32(dat, 887), "min temperature");
        Bits.EqualBytes(new byte[133], dat.AsSpan(891, 133), "inner 379..511 zero fill");

        int payload = 1024;
        for (int i = 0; i < temps.Length; i++)
        {
            Assert.AreEqual(BitConverter.SingleToInt32Bits(temps[i]), Bits.I32(dat, payload + i * 4), $"temperature[{i}] bits");
        }
        int jpegStart = payload + tempBytes;
        int rawStart = jpegStart + jpeg.Length;
        int trailerStart = rawStart + raw.Length;
        Bits.EqualBytes(jpeg, dat.AsSpan(jpegStart, jpeg.Length), "visual jpeg payload");
        Bits.EqualBytes(raw, dat.AsSpan(rawStart, raw.Length), "raw payload");
        Assert.AreEqual(total - 36, trailerStart, "trailer starts after all payloads");
        Bits.EqualBytes(new byte[32], dat.AsSpan(trailerStart, 32), "trailer 32-byte zero prefix");
        uint stored = Bits.U32(dat, dat.Length - 4);
        uint independentlyComputed = IndependentCrc32.Compute(dat.AsSpan(0, dat.Length - 4));
        Assert.AreEqual(independentlyComputed, stored, "file last 4 bytes must be little-endian CRC32 of [0, len-4)");
        Assert.AreEqual(IndependentCrc32.Compute(dat.AsSpan(0, dat.Length - 4)), DatFileComposer.ComputeCrc32(dat.AsSpan(0, dat.Length - 4)));
        Assert.AreEqual(total, 1024 + tempBytes + jpeg.Length + raw.Length + 36);
    }

    [TestMethod]
    public void Compose_OnePixelMinimalPayload_ShapesShortestFile_AndNullOrEmptyJpegAreEquivalent()
    {
        var snapshot = new ThermalImageSnapshot
        {
            Width = 1,
            Height = 1,
            Temperatures = new[] { -1.25f },
            DateTaken = new DateTime(2024, 2, 29, 23, 59, 59, 999, DateTimeKind.Local),
            RawData = Array.Empty<byte>(),
            VisualJpeg = null,
        };
        var request = new DatCompositionRequest
        {
            SubstationName = "",
            SubstationId = "",
            DeviceName = "",
            DeviceId = "",
            OriginalDeviceName = "",
            OriginalMeasurementPart = "",
            MeasurementPointId = "",
            Measurepoint = "",
            AbnormalImageName = "",
            ThermalImage = snapshot,
        };

        byte[] withNullJpeg = DatFileComposer.Compose(request, GeneratedAt);
        snapshot.VisualJpeg = Array.Empty<byte>();
        byte[] withEmptyJpeg = DatFileComposer.Compose(request, GeneratedAt);

        CollectionAssert.AreEqual(withNullJpeg, withEmptyJpeg, "null and empty VisualJpeg must both mean no JPEG");
        Assert.AreEqual(1024 + 4 + 36, withNullJpeg.Length);
        Assert.AreEqual(withNullJpeg.Length, Bits.I32(withNullJpeg, 0));
        Assert.AreEqual(512 + 4, Bits.I32(withNullJpeg, 513));
        Assert.AreEqual(1, Bits.I32(withNullJpeg, 850));
        Assert.AreEqual(1, Bits.I32(withNullJpeg, 854));
        Assert.AreEqual(0, Bits.I32(withNullJpeg, 858));
        Assert.AreEqual(0, Bits.I32(withNullJpeg, 862));
        Assert.AreEqual(0, withNullJpeg[878]);
        Bits.EqualBytes(new byte[128], withNullJpeg.AsSpan(16, 128), "outer substation name");
        Bits.EqualBytes(new byte[32], withNullJpeg.AsSpan(144, 32), "outer substation id");
        Bits.EqualBytes(Bits.Utf16Buffer("FLIR", 32), withNullJpeg.AsSpan(182, 32), "FLIR marker");
        Bits.EqualBytes(new byte[32], withNullJpeg.AsSpan(214, 32), "camera model zero fill");
        Bits.EqualBytes(new byte[32], withNullJpeg.AsSpan(250, 32), "camera serial zero fill");
        Bits.EqualBytes(new byte[128], withNullJpeg.AsSpan(526, 128), "device name zero fill");
        Bits.EqualBytes(new byte[32], withNullJpeg.AsSpan(654, 32), "device id zero fill");
        // Contract: label = OriginalDeviceName + " " + OriginalMeasurementPart even when both are empty.
        Bits.EqualBytes(Bits.Utf16Buffer(" ", 128), withNullJpeg.AsSpan(686, 128), "label of empty originals is one space");
        Bits.EqualBytes(new byte[32], withNullJpeg.AsSpan(814, 32), "measurement point id zero fill");
        Bits.EqualBytes(new byte[133], withNullJpeg.AsSpan(891, 133), "inner zero tail");
        Assert.AreEqual(BitConverter.SingleToInt32Bits(-1.25f), Bits.I32(withNullJpeg, 1024));
        Assert.AreEqual(withNullJpeg.Length - 36, 1024 + 4);
        Assert.AreEqual(IndependentCrc32.Compute(withNullJpeg.AsSpan(0, withNullJpeg.Length - 4)), Bits.U32(withNullJpeg, withNullJpeg.Length - 4));
        Assert.AreEqual(20240229235959999L, Bits.I64(withNullJpeg, 517));
        Bits.EqualBytes(new byte[32], withNullJpeg.AsSpan(1028, 32), "trailer zeros");
    }

    [TestMethod]
    public void Compose_StringBuffers_TruncateFrontKeepTrailingZeroPadAndPreserveSpaces()
    {
        var snapshot = new ThermalImageSnapshot
        {
            Width = 1,
            Height = 1,
            Temperatures = new[] { 0f },
            DateTaken = new DateTime(2026, 5, 6, 7, 8, 9, 10),
            CameraModel = new string('M', 20),
            CameraSerialNumber = "A中Bé",
            RawData = Array.Empty<byte>(),
        };
        var request = new DatCompositionRequest
        {
            SubstationName = new string('中', 70),
            SubstationId = new string('S', 40),
            DeviceName = new string('设', 70),
            DeviceId = new string('D', 40),
            OriginalDeviceName = " 原设备 ",
            OriginalMeasurementPart = " 接头 ",
            MeasurementPointId = "测点",
            Measurepoint = new string('P', 40),
            AbnormalImageName = "",
            ThermalImage = snapshot,
        };

        byte[] dat = DatFileComposer.Compose(request, GeneratedAt);
        int dataLen = dat.Length - 1024 - 36;
        Assert.AreEqual(4, dataLen, "one float payload");

        Bits.EqualBytes(Bits.Utf16Buffer(new string('中', 63), 128), dat.AsSpan(16, 128), "substation name truncated to 63 UTF-16 units");
        Bits.EqualBytes(Bits.AsciiBuffer(new string('S', 31), 32), dat.AsSpan(144, 32), "substation id truncated to 31 ASCII bytes");
        Bits.EqualBytes(Bits.Utf16Buffer(new string('设', 63), 128), dat.AsSpan(526, 128), "device name truncated to 63 UTF-16 units");
        Bits.EqualBytes(Bits.AsciiBuffer(new string('D', 31), 32), dat.AsSpan(654, 32), "device id truncated to 31 ASCII bytes");
        Bits.EqualBytes(Bits.Utf16Buffer(" 原设备 " + " " + " 接头 ", 128), dat.AsSpan(686, 128), "label joins with one space and preserves original edge spaces (three consecutive spaces here)");
        Bits.EqualBytes(Bits.AsciiBuffer("??", 32), dat.AsSpan(814, 32), "non-ASCII measurement point id maps to ?");
        Bits.EqualBytes(Bits.Utf16Buffer(new string('M', 15), 32), dat.AsSpan(214, 32), "camera model capped at 15 UTF-16 units");
        Bits.EqualBytes(Bits.AsciiBuffer("A?B?", 32), dat.AsSpan(250, 32), "camera serial non-ASCII maps to ?");
        Assert.AreEqual(0, dat[16 + 126]);
        Assert.AreEqual(0, dat[16 + 127]);
        Assert.AreEqual(0, dat[526 + 126]);
        Assert.AreEqual(0, dat[526 + 127]);
        Assert.AreEqual(0, dat[144 + 31]);
        Assert.AreEqual(0, dat[654 + 31]);
        Assert.AreEqual(0, dat[814 + 31]);
        Assert.AreEqual(0, dat[214 + 30]);
        Assert.AreEqual(0, dat[214 + 31]);
    }

    [TestMethod]
    public void Compose_Utf16Truncation_SplitsSurrogatePairAtCodeUnitBoundaryAsContracted()
    {
        var snapshot = new ThermalImageSnapshot
        {
            Width = 1,
            Height = 1,
            Temperatures = new[] { 0f },
            RawData = Array.Empty<byte>(),
        };
        var request = CreateRequest(snapshot);
        request.DeviceName = new string('A', 62) + "\U0001F600" + "B";
        byte[] dat = DatFileComposer.Compose(request, GeneratedAt);
        const int start = 526;
        Assert.AreEqual((ushort)'A', Bits.U16(dat, start + 61 * 2));
        Assert.AreEqual((ushort)0xD83D, Bits.U16(dat, start + 62 * 2), "63rd UTF-16 code unit is the lone high surrogate");
        Assert.AreEqual((ushort)0, Bits.U16(dat, start + 63 * 2), "remaining units zero");
        Assert.AreEqual((ushort)0, Bits.U16(dat, start + 127 * 2));
    }

    [TestMethod]
    public void Compose_CategoryRules_AbnormalNonEmptyWinsThenTrimmedThreePhaseThenThree()
    {
        var cases = new (string Abnormal, string Measurepoint, byte Expected)[]
        {
            (" ", "三相", 4),
            ("x", "", 4),
            ("异常", "三相", 4),
            ("\t", "", 4),
            ("", " 三相 ", 5),
            ("", "A三相B", 5),
            ("", "三相", 5),
            ("", "三 相", 3),
            ("", "abc", 3),
            ("", "", 3),
            ("", "   ", 3),
            ("", "两相", 3),
        };
        foreach (var (abnormal, measurepoint, expected) in cases)
        {
            var req = CreateRequest(OnePixel());
            req.AbnormalImageName = abnormal;
            req.Measurepoint = measurepoint;
            byte[] dat = DatFileComposer.Compose(req, GeneratedAt);
            Assert.AreEqual(expected, dat[525], $"AbnormalImageName={Show(abnormal)}, Measurepoint={Show(measurepoint)}");
        }
    }

    private static string Show(string s) => "\"" + s.Replace("\t", "\\t") + "\"";

    [TestMethod]
    public void Compose_RelativeHumidity_IsTruncatedScaledAndClampedToByte()
    {
        (double Value, byte? Exact)[] cases =
        {
            (double.NaN, 0),
            (double.NegativeInfinity, 0),
            (-0.5, 0),
            (-0.0, 0),
            (0.0, 0),
            (0.0001, 0),
            (0.02, 2),
            (0.456, 45),
            (0.5, 50),
            (1.0, 100),
            (2.54, 254),
            (2.56, 255),
            (3.0, 255),
            (double.PositiveInfinity, 255),
            (1e9, 255),
        };
        foreach (var (value, exact) in cases)
        {
            var snapshot = OnePixel();
            snapshot.RelativeHumidity = value;
            byte[] dat = DatFileComposer.Compose(CreateRequest(snapshot), GeneratedAt);
            byte actual = dat[878];
            if (exact.HasValue) Assert.AreEqual(exact.Value, actual, $"humidity for {value:R}");
            Assert.AreEqual(ExpectedHumidity(value), actual, $"humidity formula for {value:R}");
        }
    }

    private static byte ExpectedHumidity(double humidity)
    {
        double x = humidity * 100;
        if (double.IsNaN(x) || x <= 0) return 0;
        if (x >= 255) return 255;
        return (byte)(int)Math.Truncate(x);
    }

    [TestMethod]
    public void Compose_SixFloatParameters_AreIeee754LittleEndianCastsOfDoubleValues()
    {
        var a = OnePixel();
        a.Emissivity = 0.95;
        a.Distance = 12.345;
        a.AtmosphericTemperature = -40.125;
        a.ReflectedTemperature = 22.5;
        a.MaxTemperature = 1e38;
        a.MinTemperature = -1e38;
        byte[] first = DatFileComposer.Compose(CreateRequest(a), GeneratedAt);
        AssertFloatAt(first, 866, (float)0.95, "emissivity");
        AssertFloatAt(first, 870, (float)12.345, "distance");
        AssertFloatAt(first, 874, (float)-40.125, "atmospheric");
        AssertFloatAt(first, 879, (float)22.5, "reflected");
        AssertFloatAt(first, 883, (float)1e38, "max");
        AssertFloatAt(first, 887, (float)-1e38, "min");

        var b = OnePixel();
        b.Emissivity = double.NaN;
        b.Distance = double.PositiveInfinity;
        b.AtmosphericTemperature = double.NegativeInfinity;
        b.ReflectedTemperature = -0.0;
        b.MaxTemperature = double.MaxValue;
        b.MinTemperature = double.Epsilon;
        byte[] second = DatFileComposer.Compose(CreateRequest(b), GeneratedAt);
        AssertFloatAt(second, 866, (float)double.NaN, "NaN emissivity");
        AssertFloatAt(second, 870, float.PositiveInfinity, "infinite distance");
        AssertFloatAt(second, 874, float.NegativeInfinity, "atmospheric -inf");
        AssertFloatAt(second, 879, -0.0f, "reflected negative zero");
        AssertFloatAt(second, 883, float.PositiveInfinity, "double max overflow to float inf");
        AssertFloatAt(second, 887, 0.0f, "double epsilon underflow to float zero");
    }

    private static void AssertFloatAt(byte[] dat, int offset, float expected, string name)
    {
        Assert.AreEqual(BitConverter.SingleToInt32Bits(expected), Bits.I32(dat, offset), $"{name} bits at offset {offset}");
    }

    [TestMethod]
    public void Compose_InvalidRequestsAndSnapshots_ThrowArgumentExceptionWithoutSideEffects()
    {
        Expect<ArgumentNullException>(() => DatFileComposer.Compose(null!, GeneratedAt));

        var req = CreateRequest(OnePixel());
        req.ThermalImage = null;
        Expect<ArgumentException>(() => DatFileComposer.Compose(req, GeneratedAt), "ThermalImage", "request");

        void Bad(Action<ThermalImageSnapshot> mutate, string why)
        {
            var snapshot = OnePixel();
            mutate(snapshot);
            var r = CreateRequest(snapshot);
            Expect<ArgumentException>(() => DatFileComposer.Compose(r, GeneratedAt), "ThermalImage", "request");
        }

        Bad(s => s.Width = 0, "width zero");
        Bad(s => s.Height = 0, "height zero");
        Bad(s => s.Width = -1, "width negative");
        Bad(s => s.Height = -2, "height negative");
        Bad(s => s.Temperatures = null!, "temperatures null");
        Bad(s => s.Temperatures = Array.Empty<float>(), "temperatures length mismatch");
        Bad(s => s.Temperatures = new float[5], "temperatures too long");
        Bad(s => s.RawData = null!, "raw data null");

        var overflow = OnePixel();
        overflow.Width = int.MaxValue;
        overflow.Height = 2;
        overflow.Temperatures = new float[1];
        Expect<ArgumentException>(() => DatFileComposer.Compose(CreateRequest(overflow), GeneratedAt), "ThermalImage", "request");

        var huge = OnePixel();
        huge.Width = 100_000;
        huge.Height = 100_000;
        huge.Temperatures = new float[1];
        Expect<ArgumentException>(() => DatFileComposer.Compose(CreateRequest(huge), GeneratedAt), "ThermalImage", "request");
    }

    [TestMethod]
    public void Compose_GeneratedAtAndDateTaken_UseDecimalLocalClockFormattingIgnoringKind()
    {
        var req = CreateRequest(OnePixel());
        req.ThermalImage!.DateTaken = new DateTime(2026, 1, 2, 3, 4, 5, 7, DateTimeKind.Unspecified);
        byte[] unspecified = DatFileComposer.Compose(req, new DateTime(2026, 12, 23, 16, 45, 54, 321, DateTimeKind.Unspecified));
        req.ThermalImage.DateTaken = new DateTime(2026, 1, 2, 3, 4, 5, 7, DateTimeKind.Utc);
        byte[] utcTaken = DatFileComposer.Compose(req, new DateTime(2026, 12, 23, 16, 45, 54, 321, DateTimeKind.Utc));
        req.ThermalImage.DateTaken = new DateTime(2026, 1, 2, 3, 4, 5, 7, DateTimeKind.Local);
        byte[] localTaken = DatFileComposer.Compose(req, new DateTime(2026, 12, 23, 16, 45, 54, 321, DateTimeKind.Local));
        CollectionAssert.AreEqual(unspecified, utcTaken);
        CollectionAssert.AreEqual(unspecified, localTaken);
        Assert.AreEqual(20261223164554321L, Bits.I64(unspecified, 8));
        Assert.AreEqual(20260102030405007L, Bits.I64(unspecified, 517), "7 milliseconds must format as 007");
        Assert.AreEqual(long.Parse("20261223164554321"), Bits.I64(unspecified, 8));

        var edge = CreateRequest(OnePixel());
        edge.ThermalImage!.DateTaken = new DateTime(1999, 12, 31, 23, 59, 59, 9, DateTimeKind.Utc);
        byte[] edgeDat = DatFileComposer.Compose(edge, new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc));
        Assert.AreEqual(long.Parse("20000101000000000"), Bits.I64(edgeDat, 8));
        Assert.AreEqual(long.Parse("19991231235959009"), Bits.I64(edgeDat, 517));
    }

    [TestMethod]
    public void Compose_WithNullGeneratedAt_UsesCurrentLocalDateTime()
    {
        var req = CreateRequest(OnePixel());
        DateTime before = DateTime.Now;
        byte[] dat = DatFileComposer.Compose(req, generatedAt: null);
        DateTime after = DateTime.Now;
        long actual = Bits.I64(dat, 8);
        Assert.IsTrue(actual >= Bits.DateNumber(before) && actual <= Bits.DateNumber(after),
            $"generated-at {actual} not between {Bits.DateNumber(before)} and {Bits.DateNumber(after)}");
    }

    [TestMethod]
    public void Write_ProducesSameBytesAsCompose_ReplacesExistingFile_AndLeavesNoTempFiles()
    {
        using var tmp = TempDirectory.Create("write-ok");
        string output = tmp.Combine("out.dat");
        File.WriteAllBytes(output, new byte[] { 1, 2, 3, 4, 5 });
        var req = CreateRequest(OnePixel());
        byte[] expected = DatFileComposer.Compose(req, GeneratedAt);

        DatFileComposer.Write(req, output, GeneratedAt);

        CollectionAssert.AreEqual(expected, File.ReadAllBytes(output), "written file bytes");
        string[] entries = Directory.GetFileSystemEntries(tmp.Path);
        Assert.AreEqual(1, entries.Length, "no temporary sidecar files should remain: " + string.Join("; ", entries));
        Assert.AreEqual(output, entries[0]);
        Assert.IsTrue(Path.IsPathFullyQualified(output));
    }

    [TestMethod]
    public void Write_InvalidArguments_FollowContractedExceptionTypes()
    {
        using var tmp = TempDirectory.Create("write-args");
        string output = tmp.Combine("valid.dat");
        var req = CreateRequest(OnePixel());

        Expect<ArgumentNullException>(() => DatFileComposer.Write(req, null!, GeneratedAt));
        Expect<ArgumentException>(() => DatFileComposer.Write(req, "", GeneratedAt));

        // A failed compose must not create or truncate the requested output.
        File.WriteAllBytes(output, new byte[] { 9, 8, 7 });
        var bad = CreateRequest(OnePixel());
        bad.ThermalImage = null;
        Expect<ArgumentException>(() => DatFileComposer.Write(bad, output, GeneratedAt), "ThermalImage", "request");
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, File.ReadAllBytes(output), "pre-existing output must be intact after compose failure");
        Assert.AreEqual(1, Directory.GetFileSystemEntries(tmp.Path).Length, "no temp files after failed compose");

        // Missing parent directory: failure must not create anything.
        string missingParent = tmp.Combine("missing-dir", "out.dat");
        try
        {
            DatFileComposer.Write(req, missingParent, GeneratedAt);
            Assert.Fail("Expected an IO failure for a missing parent directory");
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException)
        {
        }
        Assert.IsFalse(File.Exists(missingParent));
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(missingParent)!));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(tmp.Path).Length, "no temp files after missing-directory failure");
    }

    [TestMethod]
    public void Write_TargetIsExistingDirectory_FailsAndLeavesNoTempFile()
    {
        using var tmp = TempDirectory.Create("write-dir");
        string directoryTarget = tmp.Combine("a-directory");
        Directory.CreateDirectory(directoryTarget);
        var req = CreateRequest(OnePixel());

        try
        {
            DatFileComposer.Write(req, directoryTarget, GeneratedAt);
            Assert.Fail("Expected an IOException/UnauthorizedAccessException when target is an existing directory");
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        Assert.IsTrue(Directory.Exists(directoryTarget), "target directory must still exist");
        Assert.AreEqual(0, Directory.GetFiles(directoryTarget).Length);
        var entries = Directory.GetFileSystemEntries(tmp.Path);
        Assert.AreEqual(1, entries.Length, "no temporary files should remain: " + string.Join("; ", entries));
    }
}
