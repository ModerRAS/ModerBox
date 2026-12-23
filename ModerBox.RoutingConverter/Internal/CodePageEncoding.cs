using System;
using System.Text;

namespace ModerBox.RoutingConverter.Internal;

/// <summary>注册并缓存代码页编码（GBK=936，CP852=852）。</summary>
internal static class CodePageEncoding
{
    private static readonly object Sync = new object();
    private static bool _registered;

    public static void EnsureRegistered()
    {
        if (_registered) return;
        lock (Sync)
        {
            if (_registered) return;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _registered = true;
        }
    }

    public static Encoding Gbk
    {
        get { EnsureRegistered(); return Encoding.GetEncoding(936); }
    }

    public static Encoding Cp852
    {
        get { EnsureRegistered(); return Encoding.GetEncoding(852); }
    }
}
