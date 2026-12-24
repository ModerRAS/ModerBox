using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ModerBox.RoutingConverter.FlirBridge;

internal sealed class SdkLoadException : Exception
{
    public SdkLoadException(string message) : base(message) { }
}

internal sealed class LoadedSdk
{
    public string SdkDirectory;
    public Type ThermalImageFileType;
    public int AssembliesScanned;
    public int LoadFailures;
}

/// <summary>
/// 运行时定位并反射加载已授权 FLIR SDK。编译期不引用任何 FLIR 程序集。
/// 目录优先级：显式 --sdk-dir（若给出则只尝试它）→ MODERBOX_FLIR_SDK_DIR →
/// 桥程序目录\flir-sdk 与 桥程序目录\..\flir-sdk → C:\Program Files (x86)\FLIR\Routing Converter → C:\Program Files\FLIR\Routing Converter。
/// </summary>
internal static class SdkLoader
{
    public const string SdkDirectoryEnvironmentVariable = "MODERBOX_FLIR_SDK_DIR";
    private static readonly List<string> ProbeDirectories = new List<string>();
    private static bool _resolverInstalled;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    public static List<string> GetCandidateDirectories(string explicitDirectory)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action<string> add = candidate =>
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            string full;
            try { full = Path.GetFullPath(candidate.Trim().Trim('"')); }
            catch { return; }
            if (seen.Add(full)) result.Add(full);
        };

        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            add(explicitDirectory);
            return result;
        }

        add(Environment.GetEnvironmentVariable(SdkDirectoryEnvironmentVariable));
        string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
        add(Path.Combine(baseDirectory, "flir-sdk"));
        add(Path.Combine(baseDirectory, "..", "flir-sdk"));
        add(@"C:\Program Files (x86)\FLIR\Routing Converter");
        add(@"C:\Program Files\FLIR\Routing Converter");
        return result;
    }

    /// <summary>定位并加载 SDK；失败时抛 SdkLoadException，消息含尝试目录与原因。</summary>
    public static LoadedSdk Load(string explicitDirectory)
    {
        List<string> candidates = GetCandidateDirectories(explicitDirectory);
        var existing = new List<string>();
        foreach (string candidate in candidates)
        {
            bool exists = false;
            try { exists = Directory.Exists(candidate); } catch { }
            if (exists) existing.Add(candidate);
        }
        if (existing.Count == 0)
        {
            string tried = candidates.Count == 0 ? "(none)" : string.Join("; ", candidates);
            throw new SdkLoadException("No FLIR SDK directory found. Tried: " + tried
                + ". Install the authorized FLIR SDK and set " + SdkDirectoryEnvironmentVariable + " or pass --sdk-dir <directory>.");
        }

        foreach (string directory in existing)
        {
            if (!ProbeDirectories.Contains(directory)) ProbeDirectories.Add(directory);
        }
        EnsureAssemblyResolver();

        var failures = new List<string>();
        foreach (string directory in existing)
        {
            try
            {
                return LoadFromDirectory(directory);
            }
            catch (Exception ex)
            {
                failures.Add("[" + directory + "] " + ex.Message);
            }
        }
        throw new SdkLoadException("Unable to load a usable FLIR SDK. " + string.Join(" | ", failures));
    }

    private static LoadedSdk LoadFromDirectory(string directory)
    {
        try { SetDllDirectory(directory); } catch { }
        string[] files;
        try
        {
            files = Directory.GetFiles(directory, "*.dll", SearchOption.AllDirectories);
        }
        catch (Exception ex)
        {
            throw new SdkLoadException("Cannot enumerate SDK DLL files: " + ex.Message);
        }
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        int loadFailures = 0;
        var lastLoadErrors = new List<string>();
        foreach (string file in files)
        {
            string fileName = Path.GetFileName(file);
            if (fileName.StartsWith("ModerBox.RoutingConverter", StringComparison.OrdinalIgnoreCase)) continue;
            try { Assembly.LoadFrom(file); }
            catch (Exception ex)
            {
                loadFailures++;
                if (lastLoadErrors.Count < 3) lastLoadErrors.Add(fileName + ": " + ex.Message);
            }
        }

        Type found = FindThermalImageFileType();
        if (found == null)
        {
            string detail = lastLoadErrors.Count == 0 ? string.Empty : " Load failures: " + string.Join("; ", lastLoadErrors);
            throw new SdkLoadException("Loaded " + files.Length + " DLL candidate(s) (" + loadFailures + " load failures) but found no FLIR Atlas ThermalImageFile type." + detail);
        }
        return new LoadedSdk
        {
            SdkDirectory = directory,
            ThermalImageFileType = found,
            AssembliesScanned = files.Length,
            LoadFailures = loadFailures
        };
    }

    private static Type FindThermalImageFileType()
    {
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types == null ? new Type[0] : ex.Types.Where(t => t != null).ToArray(); }
            catch { continue; }
            foreach (Type type in types)
            {
                if (type == null) continue;
                if (type.FullName == "FLIR.Atlas.Image.ThermalImageFile") return type;
            }
        }
        // 兼容命名空间略有差异的公开 SDK：按简单类型名 + FLIR 命名空间回退。
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types == null ? new Type[0] : ex.Types.Where(t => t != null).ToArray(); }
            catch { continue; }
            foreach (Type type in types)
            {
                if (type == null) continue;
                if (type.Name == "ThermalImageFile" && type.Namespace != null && type.Namespace.StartsWith("FLIR", StringComparison.OrdinalIgnoreCase)) return type;
            }
        }
        return null;
    }

    private static void EnsureAssemblyResolver()
    {
        if (_resolverInstalled) return;
        _resolverInstalled = true;
        AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
        {
            string simpleName;
            try { simpleName = new AssemblyName(args.Name).Name + ".dll"; }
            catch { return null; }
            foreach (string directory in ProbeDirectories.ToArray())
            {
                try
                {
                    string direct = Path.Combine(directory, simpleName);
                    if (File.Exists(direct)) return Assembly.LoadFrom(direct);
                    foreach (string match in Directory.GetFiles(directory, simpleName, SearchOption.AllDirectories))
                    {
                        return Assembly.LoadFrom(match);
                    }
                }
                catch { }
            }
            return null;
        };
    }
}
