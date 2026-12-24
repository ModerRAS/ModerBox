using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("BridgeCli")]
public sealed class FlirBridgeCliTests
{
    private static string BridgePath => Path.Combine(AppContext.BaseDirectory, "flir-bridge", "ModerBox.RoutingConverter.FlirBridge.exe");

    private static (int ExitCode, string StdOut, string StdErr) Run(string workingDirectory, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = BridgePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start bridge process.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            Assert.Fail("Bridge CLI timed out after 30s: " + string.Join(" ", args));
        }
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string Describe((int ExitCode, string StdOut, string StdErr) r) =>
        $"exit={r.ExitCode}; stdout=[{r.StdOut}]; stderr=[{r.StdErr}]";

    [TestMethod]
    public void Artifact_BridgeExecutableIsCopiedNextToTestOutput()
    {
        Assert.IsTrue(File.Exists(BridgePath), "missing flir-bridge exe at " + BridgePath);
        Assert.IsTrue(File.Exists(BridgePath + ".config"), "missing flir-bridge exe.config at " + BridgePath + ".config");
    }

    [TestMethod]
    public void Help_LongAndShort_ExitZero_PrintUsageToStdout()
    {
        using var tmp = TempDirectory.Create("bridge-help");
        foreach (string flag in new[] { "--help", "-h" })
        {
            var r = Run(tmp.Path, flag);
            Assert.AreEqual(0, r.ExitCode, Describe(r));
            StringAssert.Contains(r.StdOut.ToLowerInvariant(), "usage", $"{flag} should print usage: {Describe(r)}");
            StringAssert.Contains(r.StdOut, "--convert", Describe(r));
            StringAssert.Contains(r.StdOut, "--check", Describe(r));
            StringAssert.Contains(r.StdOut, "--output", Describe(r));
            Assert.AreEqual("", r.StdErr, "successful help must leave stderr empty: " + Describe(r));
        }
    }

    [TestMethod]
    public void Version_ExitsZero_PrintsFrozenProductLine()
    {
        using var tmp = TempDirectory.Create("bridge-version");
        var r = Run(tmp.Path, "--version");
        Assert.AreEqual(0, r.ExitCode, Describe(r));
        StringAssert.Matches(r.StdOut, new Regex(@"ModerBox\.RoutingConverter\.FlirBridge\s+\S+\s+\(net48/x86\)"), Describe(r));
        Assert.AreEqual("", r.StdErr, "successful version must leave stderr empty: " + Describe(r));
    }

    [TestMethod]
    public void NoArguments_IsUsageError_Exit2_StderrErrorUsageAndUsagePrinted()
    {
        using var tmp = TempDirectory.Create("bridge-noargs");
        var r = Run(tmp.Path);
        Assert.AreEqual(2, r.ExitCode, Describe(r));
        Assert.AreEqual("", r.StdOut, "usage errors write to stderr only: " + Describe(r));
        string firstLine = r.StdErr.Split('\n')[0].TrimEnd('\r');
        Assert.IsTrue(firstLine.StartsWith("ERROR[Usage]:", StringComparison.Ordinal), "stderr first line must be ERROR[Usage]: ... : " + Describe(r));
        Assert.IsTrue(firstLine.Length > "ERROR[Usage]:".Length, "usage error first line must include a reason: " + Describe(r));
        StringAssert.Contains(r.StdErr.ToLowerInvariant(), "usage", Describe(r));
    }

    [TestMethod]
    public void InvalidCommandLines_Exit2_WithStderrErrorUsage()
    {
        using var tmp = TempDirectory.Create("bridge-badargs");
        string dummy = tmp.Combine("dummy.jpg");
        File.WriteAllBytes(dummy, new byte[] { 1, 2, 3 });
        string output = tmp.Combine("out.mbts");
        string emptySdk = tmp.Combine("empty-sdk");
        Directory.CreateDirectory(emptySdk);

        string[][] cases =
        {
            new[] { "--unknown" },
            new[] { "positional" },
            new[] { "--convert" },
            new[] { "--convert", dummy, "--output" },
            new[] { "--check", "--sdk-dir" },
            new[] { "--convert", dummy },
            new[] { "--output", output },
            new[] { "--convert", dummy, "--output", output, "--check" },
            new[] { "--check", "--convert", dummy, "--output", output },
            new[] { "--input", dummy, "--output", output, "--check" },
            new[] { "--check", "extra" },
        };
        foreach (string[] args in cases)
        {
            var r = Run(tmp.Path, args);
            Assert.AreEqual(2, r.ExitCode, $"args=[{string.Join(" ", args)}] {Describe(r)}");
            Assert.AreEqual("", r.StdOut, $"usage errors write to stderr only: args=[{string.Join(" ", args)}] {Describe(r)}");
            StringAssert.Contains(r.StdErr, "ERROR[Usage]", $"args=[{string.Join(" ", args)}] {Describe(r)}");
        }
        Assert.IsFalse(File.Exists(output), "usage errors must not create output");
        Assert.AreEqual(1, Directory.GetFiles(tmp.Path).Length, "only dummy input should remain: " + string.Join("; ", Directory.GetFiles(tmp.Path)));
    }

    [TestMethod]
    public void Check_WithExplicitEmptySdkDirectory_FailsExit3_ReportsFailureOnStdout()
    {
        using var tmp = TempDirectory.Create("bridge-check-empty");
        string emptySdk = tmp.Combine("empty-sdk");
        Directory.CreateDirectory(emptySdk);
        var r = Run(tmp.Path, "--check", "--sdk-dir", emptySdk);
        Assert.AreEqual(3, r.ExitCode, Describe(r));
        StringAssert.Contains(r.StdOut, "FLIR SDK check: FAILED", Describe(r));
        StringAssert.Contains(r.StdOut, "Reason:", Describe(r));
        Assert.IsFalse(r.StdOut.Contains("FLIR SDK check: OK"), Describe(r));
    }

    [TestMethod]
    public void Check_WithExplicitMissingSdkDirectory_FailsExit3_NoFallbackToInstalledSdk()
    {
        using var tmp = TempDirectory.Create("bridge-check-missing");
        string missingSdk = tmp.Combine("does-not-exist-sdk");
        var r = Run(tmp.Path, "--check", "--sdk-dir", missingSdk);
        Assert.AreEqual(3, r.ExitCode, Describe(r));
        StringAssert.Contains(r.StdOut, "FLIR SDK check: FAILED", Describe(r));
        StringAssert.Contains(r.StdOut, "Reason:", Describe(r));
    }

    [TestMethod]
    public void Convert_WithoutSdk_FailsExit3_OnStderr_AndCreatesNoOutput()
    {
        using var tmp = TempDirectory.Create("bridge-convert-nosdk");
        string emptySdk = tmp.Combine("empty-sdk");
        Directory.CreateDirectory(emptySdk);
        string input = tmp.Combine("input.jpg");
        File.WriteAllBytes(input, new byte[] { 1, 2, 3, 4 });
        string output = tmp.Combine("out.mbts");

        foreach (string flag in new[] { "--convert", "--input" })
        {
            var r = Run(tmp.Path, flag, input, "--output", output, "--sdk-dir", emptySdk);
            Assert.AreEqual(3, r.ExitCode, $"{flag}: {Describe(r)}");
            StringAssert.Contains(r.StdErr, "ERROR[SDK]", Describe(r));
            Assert.IsFalse(File.Exists(output), "failed convert must not create output: " + Describe(r));
            Assert.AreEqual(1, Directory.GetFiles(tmp.Path).Length, "failed convert must not leave files: " + string.Join("; ", Directory.GetFiles(tmp.Path)));
        }
    }
}
