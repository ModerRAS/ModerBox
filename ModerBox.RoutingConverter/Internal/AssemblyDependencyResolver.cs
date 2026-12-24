using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ModerBox.RoutingConverter.Internal;

/// <summary>
/// 当宿主（例如仅以 &lt;Reference&gt; 直接引用核心 DLL 的测试程序）没有把 NPOI 等依赖列入其 deps.json 时，
/// 在 AssemblyResolve 中从核心 DLL 所在目录按简单程序集名探测并加载依赖，使“核心 DLL + 同目录依赖 DLL”自包含可用。
/// 仅在正常运行解析失败时触发，不拦截系统已解析的程序集。
/// </summary>
internal static class AssemblyDependencyResolver
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        AppDomain.CurrentDomain.AssemblyResolve += ResolveFromAssemblyDirectory;
    }

    private static Assembly? ResolveFromAssemblyDirectory(object? sender, ResolveEventArgs args)
    {
        try
        {
            string? directory = Path.GetDirectoryName(typeof(AssemblyDependencyResolver).Assembly.Location);
            if (string.IsNullOrEmpty(directory)) return null;
            string? simpleName = new AssemblyName(args.Name).Name;
            if (string.IsNullOrEmpty(simpleName)) return null;
            string candidate = Path.Combine(directory, simpleName + ".dll");
            if (!File.Exists(candidate)) return null;
            return Assembly.LoadFrom(candidate);
        }
        catch
        {
            return null;
        }
    }
}
