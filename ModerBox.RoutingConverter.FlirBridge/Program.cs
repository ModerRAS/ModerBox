using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ModerBox.RoutingConverter.FlirBridge;

/// <summary>
/// FLIR 进程桥 CLI。退出码：0 成功；2 用法错误；3 FLIR SDK 不可用/自检失败；
/// 4 热像图读取失败；5 中间快照写入失败；1 其他未预期错误。
/// </summary>
internal static class Program
{
    private const string Usage =
        "ModerBox.RoutingConverter.FlirBridge (net48/x86 FLIR SDK process bridge)\n" +
        "Usage:\n" +
        "  ModerBox.RoutingConverter.FlirBridge --check [--sdk-dir <dir>]\n" +
        "  ModerBox.RoutingConverter.FlirBridge --convert <thermal-image> --output <snapshot.mbts> [--sdk-dir <dir>]\n" +
        "  ModerBox.RoutingConverter.FlirBridge --help | --version\n" +
        "SDK directory: --sdk-dir, else env MODERBOX_FLIR_SDK_DIR, else <bridge-dir>\\flir-sdk or <bridge-dir>\\..\\flir-sdk,\n" +
        "               else C:\\Program Files (x86)\\FLIR\\Routing Converter or C:\\Program Files\\FLIR\\Routing Converter.\n" +
        "Exit codes: 0 ok, 2 usage, 3 SDK unavailable/check failed, 4 thermal image read failed, 5 snapshot write failed, 1 unexpected.";

    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR[Unexpected]: " + ex.Message);
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args == null || args.Length == 0)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        bool check = false;
        string convertPath = null;
        string outputPath = null;
        string sdkDirectory = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--help":
                case "-h":
                    Console.WriteLine(Usage);
                    return 0;
                case "--version":
                    Console.WriteLine("ModerBox.RoutingConverter.FlirBridge " + (Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0)) + " (net48/x86)");
                    return 0;
                case "--check":
                    check = true;
                    break;
                case "--convert":
                case "--input":
                    if (i + 1 >= args.Length) return UsageError("Missing value for " + arg);
                    convertPath = args[++i];
                    break;
                case "--output":
                    if (i + 1 >= args.Length) return UsageError("Missing value for " + arg);
                    outputPath = args[++i];
                    break;
                case "--sdk-dir":
                    if (i + 1 >= args.Length) return UsageError("Missing value for " + arg);
                    sdkDirectory = args[++i];
                    break;
                default:
                    return UsageError("Unknown argument: " + arg);
            }
        }

        if (check)
        {
            if (convertPath != null || outputPath != null) return UsageError("--check cannot be combined with --convert/--output.");
            return RunCheck(sdkDirectory);
        }

        if (string.IsNullOrWhiteSpace(convertPath) || string.IsNullOrWhiteSpace(outputPath))
            return UsageError("Both --convert <thermal-image> and --output <snapshot.mbts> are required.");

        LoadedSdk sdk;
        try
        {
            sdk = SdkLoader.Load(sdkDirectory);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR[SDK]: " + ex.Message);
            return 3;
        }

        SnapshotData snapshot;
        try
        {
            snapshot = ThermalImageExtractor.Extract(sdk.ThermalImageFileType, Path.GetFullPath(convertPath));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR[Read]: " + ex.Message);
            return 4;
        }

        try
        {
            string fullOutput = Path.GetFullPath(outputPath);
            SnapshotFileWriter.Write(fullOutput, snapshot);
            Console.WriteLine("OK: " + fullOutput + " (" + snapshot.Width + "x" + snapshot.Height + ", temperatures=" + snapshot.Temperatures.Length + ", jpeg=" + (snapshot.VisualJpeg == null ? 0 : snapshot.VisualJpeg.Length) + ", raw=" + (snapshot.RawData == null ? 0 : snapshot.RawData.Length) + ")");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR[Write]: " + ex.Message);
            return 5;
        }
    }

    private static int UsageError(string message)
    {
        Console.Error.WriteLine("ERROR[Usage]: " + message);
        Console.Error.WriteLine(Usage);
        return 2;
    }

    private static int RunCheck(string sdkDirectory)
    {
        LoadedSdk sdk;
        try
        {
            sdk = SdkLoader.Load(sdkDirectory);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FLIR SDK check: FAILED");
            Console.WriteLine("Reason: " + ex.Message);
            return 3;
        }

        List<string> missing = FindMissingMembers(sdk.ThermalImageFileType);
        Console.WriteLine("FLIR SDK check: " + (missing.Count == 0 ? "OK" : "FAILED"));
        Console.WriteLine("SDK directory: " + sdk.SdkDirectory);
        Console.WriteLine("ThermalImageFile: " + sdk.ThermalImageFileType.FullName);
        Console.WriteLine("Assemblies scanned: " + sdk.AssembliesScanned.ToString(CultureInfo.InvariantCulture) + " (load failures: " + sdk.LoadFailures.ToString(CultureInfo.InvariantCulture) + ")");
        if (missing.Count == 0)
        {
            Console.WriteLine("Required members: OK");
            return 0;
        }
        Console.WriteLine("Missing members: " + string.Join(", ", missing));
        return 3;
    }

    private static List<string> FindMissingMembers(Type type)
    {
        var missing = new List<string>();
        if (type.GetConstructor(new[] { typeof(string) }) == null) missing.Add("ThermalImageFile(string)");
        string[] propertyNames = { "Width", "Height", "DateTaken", "CameraInformation", "ThermalParameters", "Statistics", "Fusion", "TemperatureUnit" };
        foreach (string name in propertyNames)
        {
            PropertyInfo property = ReflectionHelpers.FindProperty(type, name);
            if (property == null) missing.Add("property " + name);
            else if (name == "TemperatureUnit" && !property.CanWrite) missing.Add("writable TemperatureUnit");
        }
        MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance);
        if (!methods.Any(m => string.Equals(m.Name, "GetData", StringComparison.OrdinalIgnoreCase) && m.GetParameters().Length == 0)) missing.Add("method GetData()");
        if (!methods.Any(m => string.Equals(m.Name, "GetValues", StringComparison.OrdinalIgnoreCase))) missing.Add("method GetValues(...)");
        return missing;
    }
}
