using Microsoft.Win32;
using System;
using System.IO;
using System.Reflection;

namespace ModerBox.Services.Startup {
    /// <summary>
    /// 管理 Windows 当前用户的开机自启项（HKCU\Software\Microsoft\Windows\CurrentVersion\Run）。
    /// </summary>
    public static class AutoStartService {
        public const string StartupArgument = "--minimized";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "ModerBox";

        public static bool IsSupported => OperatingSystem.IsWindows();

        public static bool IsEnabled() {
            if (!OperatingSystem.IsWindows()) {
                return false;
            }

            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }

        public static void SetEnabled(bool enabled) {
            if (!OperatingSystem.IsWindows()) {
                throw new PlatformNotSupportedException("开机自启仅支持 Windows。");
            }

            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) {
                throw new InvalidOperationException("无法打开开机启动注册表项。");
            }

            if (enabled) {
                key.SetValue(ValueName, BuildStartupCommand(), RegistryValueKind.String);
            } else {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }

        public static string BuildStartupCommand() {
            var processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath)) {
                throw new InvalidOperationException("无法确定当前程序路径。");
            }

            // 通过 dotnet 宿主启动（如 dotnet ModerBox.dll）时，需要把入口程序集也带上。
            if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase)) {
                var entryAssembly = Assembly.GetEntryAssembly()?.Location;
                if (!string.IsNullOrWhiteSpace(entryAssembly)) {
                    return $"\"{processPath}\" \"{entryAssembly}\" {StartupArgument}";
                }
            }

            return $"\"{Path.GetFullPath(processPath)}\" {StartupArgument}";
        }
    }
}
