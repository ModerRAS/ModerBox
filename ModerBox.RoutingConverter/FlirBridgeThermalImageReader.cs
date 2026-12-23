using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using ModerBox.RoutingConverter.Internal;

namespace ModerBox.RoutingConverter;

/// <summary>
/// 通过独立 net48/x86 进程桥（ModerBox.RoutingConverter.FlirBridge.exe）调用已授权的 FLIR SDK，读取热像图并解析 MBTS 中间快照。
/// 桥定位顺序：构造参数 bridgeExecutablePath（非空时优先且缺失即报错）→ 环境变量 MODERBOX_FLIR_BRIDGE_PATH（非空时优先且缺失即报错）→
/// AppContext.BaseDirectory/flir-bridge/ModerBox.RoutingConverter.FlirBridge.exe → 核心程序集目录/flir-bridge/... → 当前目录/flir-bridge/...。
/// SDK 目录只通过 --sdk-dir 传给桥（若构造时提供），否则由桥按环境变量/安装目录解析；核心不编译期引用 FLIR。
/// </summary>
public sealed class FlirBridgeThermalImageReader : IThermalImageReader
{
    public const string BridgeRelativeDirectory = "flir-bridge";
    public const string BridgeFileName = "ModerBox.RoutingConverter.FlirBridge.exe";
    public const string BridgePathEnvironmentVariable = "MODERBOX_FLIR_BRIDGE_PATH";
    public const string SdkDirectoryEnvironmentVariable = "MODERBOX_FLIR_SDK_DIR";
    public const int DefaultTimeoutMilliseconds = 120000;

    private readonly string? _bridgeExecutablePath;
    private readonly string? _sdkDirectory;
    private readonly int _timeoutMilliseconds;

    public FlirBridgeThermalImageReader(string? bridgeExecutablePath = null, string? sdkDirectory = null, int timeoutMilliseconds = DefaultTimeoutMilliseconds)
    {
        if (timeoutMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds), "超时毫秒数必须大于 0。");
        _bridgeExecutablePath = string.IsNullOrWhiteSpace(bridgeExecutablePath) ? null : bridgeExecutablePath;
        _sdkDirectory = string.IsNullOrWhiteSpace(sdkDirectory) ? null : sdkDirectory;
        _timeoutMilliseconds = timeoutMilliseconds;
    }

    /// <summary>构造参数显式指定的桥 exe 路径（null 表示自动定位）。</summary>
    public string? BridgeExecutablePath => _bridgeExecutablePath;

    /// <summary>构造参数显式指定的 FLIR SDK 目录（null 表示由桥自行解析环境变量/安装目录）。</summary>
    public string? SdkDirectory => _sdkDirectory;

    /// <summary>子进程超时毫秒数。</summary>
    public int TimeoutMilliseconds => _timeoutMilliseconds;

    /// <summary>默认候选顺序查找桥 exe；未找到返回 null（不抛异常）。不检查显式构造参数。</summary>
    public static string? FindDefaultBridgeExecutable()
    {
        string? env = Environment.GetEnvironmentVariable(BridgePathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env))
        {
            string envFull = Path.GetFullPath(env);
            return File.Exists(envFull) ? envFull : null;
        }
        foreach (string baseDir in CandidateBaseDirectories())
        {
            try
            {
                string candidate = Path.Combine(baseDir, BridgeRelativeDirectory, BridgeFileName);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch { }
        }
        return null;
    }

    /// <summary>读取热像图并返回快照；任何失败抛 <see cref="ThermalImageReadException"/>（消息为可操作的中文说明）。</summary>
    public ThermalImageSnapshot Read(string thermalImagePath)
    {
        if (string.IsNullOrWhiteSpace(thermalImagePath))
            throw new ThermalImageReadException("热像图路径不能为空。");
        string fullImagePath;
        try { fullImagePath = Path.GetFullPath(thermalImagePath); }
        catch (Exception ex) { throw new ThermalImageReadException($"热像图路径无效：{thermalImagePath}：{ex.Message}", ex); }
        if (!File.Exists(fullImagePath))
            throw new ThermalImageReadException($"热像图文件不存在：{fullImagePath}");
        if (!OperatingSystem.IsWindows())
            throw new ThermalImageReadException("当前不是 Windows 平台：真实 FLIR SDK 读取需要 Windows 上的 net48/x86 FLIR 桥与已授权 FLIR SDK；请安装 SDK 后在 Windows 重试，或注入 IThermalImageReader 合成快照进行离线验证。");

        string bridge = ResolveBridgePath();
        string tempFile = Path.Combine(Path.GetTempPath(), "moderbox-thermal-" + Guid.NewGuid().ToString("N") + ".mbts");
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = bridge,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(bridge) ?? Environment.CurrentDirectory
            };
            startInfo.ArgumentList.Add("--convert");
            startInfo.ArgumentList.Add(fullImagePath);
            startInfo.ArgumentList.Add("--output");
            startInfo.ArgumentList.Add(tempFile);
            if (_sdkDirectory != null)
            {
                startInfo.ArgumentList.Add("--sdk-dir");
                startInfo.ArgumentList.Add(Path.GetFullPath(_sdkDirectory));
                startInfo.Environment[SdkDirectoryEnvironmentVariable] = Path.GetFullPath(_sdkDirectory);
            }

            Process? process;
            try { process = Process.Start(startInfo); }
            catch (Exception ex)
            {
                throw new ThermalImageReadException($"无法启动 FLIR 桥（{bridge}）：{ex.Message}。请确认已安装 .NET Framework 4.8 且桥为 x86 可执行文件。", ex);
            }
            if (process == null) throw new ThermalImageReadException($"无法启动 FLIR 桥（{bridge}）：进程未创建。");
            using (process)
            {
                Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = process.StandardError.ReadToEndAsync();
                bool exited = process.WaitForExit(_timeoutMilliseconds);
                if (!exited)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    try { process.WaitForExit(3000); } catch { }
                    throw new ThermalImageReadException($"FLIR 桥读取超时（{_timeoutMilliseconds} ms，热像图：{fullImagePath}）。");
                }
                string stdout = ReadTaskSafely(stdoutTask);
                string stderr = ReadTaskSafely(stderrTask);
                if (process.ExitCode != 0)
                {
                    string detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                    if (string.IsNullOrWhiteSpace(detail)) detail = "桥未输出错误详情。";
                    throw new ThermalImageReadException($"FLIR 桥无法读取热像图（退出码 {process.ExitCode}）：{detail.Trim()}。请确认已安装并授权 FLIR SDK、位数匹配（x86），且通过环境变量 {SdkDirectoryEnvironmentVariable} 或 --sdk-dir 指向 SDK 目录。");
                }
            }

            if (!File.Exists(tempFile))
                throw new ThermalImageReadException("FLIR 桥报告成功，但未生成 MBTS 中间快照文件。");
            try
            {
                return ThermalSnapshotBinaryCodec.ReadFromFile(tempFile);
            }
            catch (Exception ex)
            {
                throw new ThermalImageReadException($"读取 FLIR 桥输出的中间快照失败（{tempFile}）：{ex.Message}", ex);
            }
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    private string ResolveBridgePath()
    {
        if (_bridgeExecutablePath != null)
        {
            string full = Path.GetFullPath(_bridgeExecutablePath);
            if (!File.Exists(full))
                throw new ThermalImageReadException($"指定的 FLIR 桥不存在：{full}（bridgeExecutablePath 参数）。");
            return full;
        }
        string? env = Environment.GetEnvironmentVariable(BridgePathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env))
        {
            string full = Path.GetFullPath(env);
            if (!File.Exists(full))
                throw new ThermalImageReadException($"环境变量 {BridgePathEnvironmentVariable} 指向的 FLIR 桥不存在：{full}");
            return full;
        }
        foreach (string baseDir in CandidateBaseDirectories())
        {
            try
            {
                string candidate = Path.Combine(baseDir, BridgeRelativeDirectory, BridgeFileName);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch { }
        }
        throw new ThermalImageReadException($"无法定位 FLIR 桥 {BridgeFileName}：请设置环境变量 {BridgePathEnvironmentVariable}，或将其部署到应用输出目录的 {BridgeRelativeDirectory}/ 子目录（同时自建桥 exe 与配置文件），并安装已授权 FLIR SDK（可用 {SdkDirectoryEnvironmentVariable} 指定 SDK 目录）。");
    }

    private static System.Collections.Generic.IEnumerable<string> CandidateBaseDirectories()
    {
        yield return AppContext.BaseDirectory;
        string? assemblyDir = Path.GetDirectoryName(typeof(FlirBridgeThermalImageReader).Assembly.Location);
        if (!string.IsNullOrEmpty(assemblyDir)) yield return assemblyDir;
        yield return Environment.CurrentDirectory;
    }

    private static string ReadTaskSafely(Task<string> task)
    {
        try { return task.GetAwaiter().GetResult() ?? string.Empty; } catch { return string.Empty; }
    }
}
