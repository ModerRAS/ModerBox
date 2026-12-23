using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("BridgeReader")]
public sealed class FlirBridgeReaderTests
{
    [TestMethod]
    public void PublicConstants_MatchContract()
    {
        Assert.AreEqual("flir-bridge", FlirBridgeThermalImageReader.BridgeRelativeDirectory);
        Assert.AreEqual("ModerBox.RoutingConverter.FlirBridge.exe", FlirBridgeThermalImageReader.BridgeFileName);
        Assert.AreEqual("MODERBOX_FLIR_BRIDGE_PATH", FlirBridgeThermalImageReader.BridgePathEnvironmentVariable);
        Assert.AreEqual("MODERBOX_FLIR_SDK_DIR", FlirBridgeThermalImageReader.SdkDirectoryEnvironmentVariable);
        Assert.AreEqual(120000, FlirBridgeThermalImageReader.DefaultTimeoutMilliseconds);
    }

    [TestMethod]
    public void Constructor_NonPositiveTimeout_ThrowsArgumentOutOfRange()
    {
        foreach (int timeout in new[] { 0, -1, int.MinValue })
        {
            try
            {
                _ = new FlirBridgeThermalImageReader(timeoutMilliseconds: timeout);
                Assert.Fail($"Expected ArgumentOutOfRangeException for timeout {timeout}");
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }
        var reader = new FlirBridgeThermalImageReader(timeoutMilliseconds: 1);
        Assert.AreEqual(1, reader.TimeoutMilliseconds);
    }

    [TestMethod]
    public void Constructor_ExposesExplicitPaths()
    {
        var reader = new FlirBridgeThermalImageReader("C:\\none\\bridge.exe", "C:\\none\\sdk", 5000);
        Assert.AreEqual("C:\\none\\bridge.exe", reader.BridgeExecutablePath);
        Assert.AreEqual("C:\\none\\sdk", reader.SdkDirectory);
        Assert.AreEqual(5000, reader.TimeoutMilliseconds);
    }

    [TestMethod]
    public void FindDefaultBridgeExecutable_FindsBridgeCopiedInTestOutput()
    {
        string expected = Path.GetFullPath(BridgePath);
        string? found = FlirBridgeThermalImageReader.FindDefaultBridgeExecutable();
        Assert.IsNotNull(found, "default bridge lookup failed; expected " + expected);
        Assert.IsTrue(File.Exists(found), "found default bridge does not exist: " + found);
        Assert.AreEqual(expected, Path.GetFullPath(found!), ignoreCase: true);
    }

    private static string BridgePath => Path.Combine(AppContext.BaseDirectory, "flir-bridge", "ModerBox.RoutingConverter.FlirBridge.exe");

    [TestMethod]
    public void Read_EmptyOrMissingPathOrMissingBridge_ThrowsThermalImageReadExceptionWithMessage()
    {
        using var tmp = TempDirectory.Create("reader-paths");
        string dummy = tmp.Combine("dummy.jpg");
        File.WriteAllBytes(dummy, new byte[] { 1, 2, 3 });

        var defaultReader = new FlirBridgeThermalImageReader();
        foreach (string? badPath in new string?[] { null, "", "   ", tmp.Combine("missing.jpg") })
        {
            try
            {
                defaultReader.Read(badPath!);
                Assert.Fail($"Expected ThermalImageReadException for path [{badPath}]");
            }
            catch (ThermalImageReadException ex)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(ex.Message), "exception message should be actionable");
            }
        }

        var missingBridgeReader = new FlirBridgeThermalImageReader(bridgeExecutablePath: tmp.Combine("no-such-bridge.exe"));
        try
        {
            missingBridgeReader.Read(dummy);
            Assert.Fail("Expected ThermalImageReadException for a missing explicit bridge executable");
        }
        catch (ThermalImageReadException ex)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(ex.Message));
        }
    }

    [TestMethod]
    public void Read_WithRealBridgeAndEmptySdk_FailsAsThermalImageReadExceptionContainingBridgeError()
    {
        using var tmp = TempDirectory.Create("reader-nosdk");
        string emptySdk = tmp.Combine("empty-sdk");
        Directory.CreateDirectory(emptySdk);
        string dummy = tmp.Combine("dummy.jpg");
        File.WriteAllBytes(dummy, new byte[] { 1, 2, 3 });

        var reader = new FlirBridgeThermalImageReader(
            bridgeExecutablePath: FlirBridgeThermalImageReader.FindDefaultBridgeExecutable(),
            sdkDirectory: emptySdk,
            timeoutMilliseconds: 30000);
        try
        {
            ThermalImageSnapshot snapshot = reader.Read(dummy);
            Assert.Fail($"Expected ThermalImageReadException without FLIR SDK; unexpectedly got {snapshot.Width}x{snapshot.Height}");
        }
        catch (ThermalImageReadException ex)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(ex.Message));
            StringAssert.Contains(ex.Message, "ERROR[SDK]", "bridge stderr should be carried into the exception message");
        }
    }
}
