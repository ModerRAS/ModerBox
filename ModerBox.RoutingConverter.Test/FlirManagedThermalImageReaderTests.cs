using System.Buffers.Binary;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.Flir;
using ModerBox.RoutingConverter;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
public sealed class FlirManagedThermalImageReaderTests
{
    private static string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), "moderbox-managed-reader-" + Guid.NewGuid().ToString("N") + ".jpg");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static int CountFlirSegments(byte[] jpeg)
    {
        var count = 0;
        var i = 2;
        while (i + 4 <= jpeg.Length)
        {
            if (jpeg[i] != 0xFF) { i++; continue; }
            var marker = jpeg[i + 1];
            var length = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (marker == 0xE1 && jpeg.AsSpan(i + 4, 5).SequenceEqual("FLIR\0"u8)) count++;
            i += 2 + length;
            if (marker == 0xDA || marker == 0xD9) break;
        }
        return count;
    }

    [TestMethod]
    public void Read_SyntheticBigEndianRadiometricJpeg_MapsUpstreamLibraryToSnapshot()
    {
        ushort[] values = FlirManagedFixtures.Values;
        var jpeg = FlirManagedFixtures.BuildJpeg(values, 4, 2);
        var rawFff = FlirManagedFixtures.ExtractFlirPayload(jpeg);
        var segments = CountFlirSegments(jpeg);
        Assert.IsTrue(segments > 1, "fixture spans multiple APP1 FLIR segments");
        var path = WriteTemp(jpeg);
        try
        {
            var snapshot = new FlirManagedThermalImageReader().Read(path);
            var upstream = FlirThermalImage.Load(path);
            var model = FlirRadiometricModel.TryCreate(upstream.CameraInfo)!;
            Assert.AreEqual(4, snapshot.Width);
            Assert.AreEqual(2, snapshot.Height);
            Assert.AreEqual(values.Length, snapshot.Temperatures.Length);
            for (var i = 0; i < values.Length; i++)
            {
                Assert.IsTrue(model.TryConvert(values[i], out var celsius));
                Assert.AreEqual((float)celsius, snapshot.Temperatures[i], "managed temperatures use upstream radiometric conversion");
                Assert.IsTrue(float.IsFinite(snapshot.Temperatures[i]));
            }
            Assert.AreEqual(snapshot.Temperatures.Max(), snapshot.MaxTemperature);
            Assert.AreEqual(snapshot.Temperatures.Min(), snapshot.MinTemperature);

            Assert.AreEqual("FLIR SC660", snapshot.CameraModel);
            Assert.AreEqual("404003980", snapshot.CameraSerialNumber);
            Assert.AreEqual(new DateTime(2013, 5, 9, 20, 22, 23), snapshot.DateTaken);
            Assert.AreEqual(DateTimeKind.Unspecified, snapshot.DateTaken.Kind);
            Assert.AreEqual(0.95, snapshot.Emissivity, 1e-6);
            Assert.AreEqual(1.0, snapshot.Distance, 1e-6);
            Assert.AreEqual(20.0, snapshot.AtmosphericTemperature, 1e-3);
            Assert.AreEqual(20.0, snapshot.ReflectedTemperature, 1e-3);
            Assert.AreEqual(0.5, snapshot.RelativeHumidity, 1e-6);
            Assert.IsNull(snapshot.VisualJpeg);

            // 大端 FFF：源文件拼接长度 1008（目录结束 0x80，小于 512），SDK 风格负载在尾部按分片数补零。
            Assert.AreEqual(rawFff.Length + segments * 8, snapshot.RawData.Length);
            var raw = snapshot.RawData;
            CollectionAssert.AreEqual(new byte[] { (byte)'F', (byte)'F', (byte)'F', 0 }, raw.AsSpan(0, 4).ToArray());
            Assert.AreEqual((uint)100, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0x14)));
            Assert.AreEqual((uint)64, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0x18)));
            Assert.AreEqual((uint)2, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0x1c)));
            Assert.AreEqual(1u, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0x24)));
            Assert.AreEqual((ushort)0x20, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(0x40)));
            Assert.AreEqual((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(0x42)), "synthetic fixture leaves the optional second u16 zero");
            Assert.AreEqual((uint)0x340, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0x50)), "CameraInfo record length");
            Assert.AreEqual((uint)(values.Length * 2 + 0x20), BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0x70)), "RawData record length");
            Assert.IsTrue(raw.AsSpan(512, rawFff.Length - 512).SequenceEqual(rawFff.AsSpan(512)), "record data stays byte-identical after FFF header/directory");
            Assert.IsTrue(raw.AsSpan(rawFff.Length).IndexOfAnyExcept((byte)0) < 0, "observed per-FLIR-segment trailing zero padding");
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void Read_NonRadiometricFile_WrapsFailureAsThermalImageReadException()
    {
        var path = WriteTemp([0x01, 0x02, 0x03, 0x04]);
        try
        {
            var ex = Assert.ThrowsException<ThermalImageReadException>(() => new FlirManagedThermalImageReader().Read(path));
            StringAssert.Contains(ex.Message, "纯托管 FLIR 读取失败");
            Assert.IsNotNull(ex.InnerException);
        }
        finally { File.Delete(path); }
    }

    private sealed class StubReader : IThermalImageReader
    {
        private readonly Func<string, ThermalImageSnapshot?> _read;
        public int Calls { get; private set; }
        public StubReader(Func<string, ThermalImageSnapshot?> read) => _read = read;
        public ThermalImageSnapshot Read(string thermalImagePath) { Calls++; return _read(thermalImagePath)!; }
    }

    private static ThermalImageSnapshot Tagged(string model) => new() { Width = 1, Height = 1, Temperatures = [1f], MaxTemperature = 1, MinTemperature = 1, CameraModel = model };

    [TestMethod]
    public void FallbackReader_NativeSucceeds_DoesNotCallManaged()
    {
        var expected = Tagged("native");
        var bridge = new StubReader(_ => expected);
        var managed = new StubReader(_ => throw new AssertFailedException("managed reader must not run"));
        var reader = new FlirBridgeManagedFallbackThermalImageReader(bridge, managed);
        Assert.AreSame(expected, reader.Read("sample.jpg"));
        Assert.AreEqual(1, bridge.Calls);
        Assert.AreEqual(0, managed.Calls);
    }

    [TestMethod]
    public void FallbackReader_NativeThrows_UsesManagedSnapshot()
    {
        var expected = Tagged("managed");
        var bridge = new StubReader(_ => throw new ThermalImageReadException("SDK unavailable"));
        var managed = new StubReader(_ => expected);
        var reader = new FlirBridgeManagedFallbackThermalImageReader(bridge, managed);
        Assert.AreSame(expected, reader.Read("sample.jpg"));
        Assert.AreEqual(1, bridge.Calls);
        Assert.AreEqual(1, managed.Calls);
        Assert.AreEqual("managed", reader.Read("sample.jpg").CameraModel);
        Assert.AreEqual(2, bridge.Calls);
        Assert.AreEqual(2, managed.Calls);
    }

    [TestMethod]
    public void FallbackReader_BothThrow_ReportsBothFailuresInNestedException()
    {
        var bridge = new StubReader(_ => throw new InvalidOperationException("native failure marker"));
        var managed = new StubReader(_ => throw new ArgumentException("managed failure marker"));
        var reader = new FlirBridgeManagedFallbackThermalImageReader(bridge, managed);
        var ex = Assert.ThrowsException<ThermalImageReadException>(() => reader.Read("sample.jpg"));
        StringAssert.Contains(ex.Message, "native failure marker");
        StringAssert.Contains(ex.Message, "managed failure marker");
        var aggregate = ex.InnerException as AggregateException;
        Assert.IsNotNull(aggregate);
        Assert.AreEqual(2, aggregate!.InnerExceptions.Count);
        Assert.AreEqual("native failure marker", aggregate.InnerExceptions[0].Message);
        Assert.AreEqual("managed failure marker", aggregate.InnerExceptions[1].Message);
    }
}
