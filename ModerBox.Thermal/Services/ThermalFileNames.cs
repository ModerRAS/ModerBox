using System.Globalization;

namespace ModerBox.Thermal.Services;

/// <summary>旧项目的前端文件名规则（lib/Excel.js）与目录枚举。</summary>
public static class ThermalFileNames {
    public const string ResultWorkbookName = "表格数据.xlsx";

    // 旧代码默认图片名：去掉 / \ ? * " : < > |
    private static readonly char[] DefaultMeasurementInvalidChars = ['/', '\\', '?', '*', '"', ':', '<', '>', '|'];
    // 旧代码重命名：只去掉 / \ ? *
    private static readonly char[] RenameInvalidChars = ['/', '\\', '?', '*'];

    public static string SanitizeForDefaultImageName(string? deviceName) =>
        string.Concat((deviceName ?? string.Empty).Where(c => Array.IndexOf(DefaultMeasurementInvalidChars, c) < 0));

    public static string BuildDefaultMeasurementImage(string? deviceName) =>
        SanitizeForDefaultImageName(deviceName) + ".jpg";

    public static string SanitizeRename(string? value) =>
        string.Concat((value ?? string.Empty).Where(c => Array.IndexOf(RenameInvalidChars, c) < 0));

    public static string BuildRenameTarget(string? deviceName) => SanitizeRename(deviceName) + ".jpg";

    /// <summary>
    /// 非递归列出目录下的 .jpg/.jpeg，按“自然数字顺序”升序（README 写的数字顺序，旧实现漏了排序）。
    /// 例如 img2.jpg 排在 img10.jpg 前面。
    /// </summary>
    public static IReadOnlyList<string> ListImages(string directory) {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("图片目录不能为空", nameof(directory));
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException($"图片目录不存在: {directory}");

        return Directory.EnumerateFiles(directory)
            .Where(p => {
                var ext = Path.GetExtension(p);
                return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(p => Path.GetFileName(p), NaturalStringComparer.Instance)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>文件名中的数字段按数值比较，其余不区分大小写。</summary>
public sealed class NaturalStringComparer : IComparer<string> {
    public static NaturalStringComparer Instance { get; } = new();

    public int Compare(string? x, string? y) {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        var i = 0;
        var j = 0;
        while (i < x.Length && j < y.Length) {
            var xDigit = char.IsDigit(x[i]);
            var yDigit = char.IsDigit(y[j]);
            if (xDigit && yDigit) {
                while (i < x.Length && x[i] == '0') i++;
                while (j < y.Length && y[j] == '0') j++;
                var xStart = i;
                var yStart = j;
                while (i < x.Length && char.IsDigit(x[i])) i++;
                while (j < y.Length && char.IsDigit(y[j])) j++;
                var xLen = i - xStart;
                var yLen = j - yStart;
                if (xLen != yLen) return xLen.CompareTo(yLen);
                for (var k = 0; k < xLen; k++) {
                    var digitCompare = x[xStart + k].CompareTo(y[yStart + k]);
                    if (digitCompare != 0) return digitCompare;
                }
            } else {
                var cx = char.ToUpperInvariant(x[i]);
                var cy = char.ToUpperInvariant(y[j]);
                if (cx != cy) return cx.CompareTo(cy);
                i++;
                j++;
            }
        }

        if (i < x.Length || j < y.Length) return (x.Length - i).CompareTo(y.Length - j);
        return string.CompareOrdinal(x, y);
    }
}
