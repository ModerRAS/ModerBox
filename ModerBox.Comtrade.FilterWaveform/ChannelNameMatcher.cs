using System;
using System.Text;

namespace ModerBox.Comtrade.FilterWaveform {
    /// <summary>
    /// COMTRADE 通道名匹配。不同录波器导出的通道名可能只在空白、斜杠等分隔符上有差异，
    /// 例如 T611ACF(HP12/24) 与 T611ACF(HP12 24)，匹配时忽略这些分隔符。
    /// </summary>
    internal static class ChannelNameMatcher {
        public static string Normalize(string? name) {
            if (string.IsNullOrEmpty(name)) {
                return string.Empty;
            }

            var builder = new StringBuilder(name.Length);
            foreach (var ch in name) {
                if (char.IsWhiteSpace(ch) || ch == '/' || ch == '\\' || ch == '／' || ch == '＼') {
                    continue;
                }
                builder.Append(ch);
            }
            return builder.ToString();
        }

        public static bool AreEqual(string? left, string? right) {
            return string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);
        }
    }
}
