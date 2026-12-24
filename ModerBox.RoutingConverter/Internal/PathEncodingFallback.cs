using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ModerBox.RoutingConverter.Internal;

/// <summary>
/// FAT32 / 中文乱码路径回退：对直接路径的每个非空路径段生成原样、GBK→CP852 解码、CP852→GBK 解码三种变体，
/// 按段做笛卡尔积并唯一去重；直接路径永远排第一。找到第一个存在的文件/目录即为解析结果。
/// </summary>
internal static class PathEncodingFallback
{
    private const int MaxCandidates = 8192;

    public static string? ResolveExistingFile(string directPath)
    {
        string full;
        try { full = Path.GetFullPath(directPath); } catch { return null; }
        if (File.Exists(full)) return full;
        var seen = new HashSet<string>(StringComparer.Ordinal) { full };
        foreach (string candidate in EnumerateCandidates(full))
        {
            if (!seen.Add(candidate)) continue;
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static string? ResolveExistingDirectory(string directPath)
    {
        string full;
        try { full = Path.GetFullPath(directPath); } catch { return null; }
        if (Directory.Exists(full)) return full;
        var seen = new HashSet<string>(StringComparer.Ordinal) { full };
        foreach (string candidate in EnumerateCandidates(full))
        {
            if (!seen.Add(candidate)) continue;
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>按“直接组合优先”的顺序生成转码候选路径（含直接路径本身）。</summary>
    public static IEnumerable<string> EnumerateCandidates(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch { yield break; }
        string root = Path.GetPathRoot(full) ?? string.Empty;
        string remainder = full.Substring(root.Length);
        char separator = Path.DirectorySeparatorChar;
        string[] parts = remainder.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            yield return full;
            yield break;
        }

        var combos = new List<string> { root };
        foreach (string part in parts)
        {
            List<string> variants = SegmentVariants(part);
            if (variants.Count == 1)
            {
                for (int i = 0; i < combos.Count; i++) combos[i] = JoinSegment(combos[i], variants[0], separator);
                continue;
            }
            var next = new List<string>();
            foreach (string prefix in combos)
            {
                foreach (string variant in variants)
                {
                    if (next.Count >= MaxCandidates) break;
                    next.Add(JoinSegment(prefix, variant, separator));
                }
                if (next.Count >= MaxCandidates) break;
            }
            combos = next;
        }
        foreach (string combo in combos) yield return combo;
    }

    private static string JoinSegment(string prefix, string segment, char separator)
    {
        if (prefix.Length == 0) return segment;
        if (prefix[prefix.Length - 1] == separator || prefix[prefix.Length - 1] == Path.AltDirectorySeparatorChar)
            return prefix + segment;
        return prefix + separator + segment;
    }

    private static List<string> SegmentVariants(string segment)
    {
        var variants = new List<string> { segment };
        if (segment.Length == 0) return variants;
        try
        {
            AddDistinct(variants, Transcode(segment, CodePageEncoding.Gbk, CodePageEncoding.Cp852));
            AddDistinct(variants, Transcode(segment, CodePageEncoding.Cp852, CodePageEncoding.Gbk));
        }
        catch
        {
            // 某段转码失败不影响直接路径与其他候选。
        }
        return variants;
    }

    private static string Transcode(string segment, Encoding source, Encoding target)
    {
        byte[] bytes = source.GetBytes(segment);
        return target.GetString(bytes);
    }

    private static void AddDistinct(List<string> list, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        foreach (string existing in list)
        {
            if (string.Equals(existing, value, StringComparison.Ordinal)) return;
        }
        list.Add(value);
    }
}
