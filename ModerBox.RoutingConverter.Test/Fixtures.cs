using System.Globalization;
using System.IO.Compression;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace ModerBox.RoutingConverter.Test;

/// <summary>Black-box fixture builders: synthetic workbooks and ZIP packages, independent of the library under test.</summary>
internal static class Fixtures
{
    static Fixtures()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Encoding Cp936 => Encoding.GetEncoding(936);

    public static byte[] CreateWorkbook(bool xssf, Action<IWorkbook> build)
    {
        IWorkbook workbook = xssf ? new XSSFWorkbook() : new HSSFWorkbook();
        build(workbook);
        return SaveWorkbook(workbook);
    }

    public static byte[] SaveWorkbook(IWorkbook workbook)
    {
        using var ms = new MemoryStream();
        workbook.Write(ms, leaveOpen: true);
        return ms.ToArray();
    }

    public static IWorkbook LoadWorkbook(byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        return WorkbookFactory.Create(ms);
    }

    /// <summary>Creates or replaces a cell with a string value. A null value leaves the cell absent.</summary>
    public static void SetText(ISheet sheet, int rowNumber1, int col0, string? value)
    {
        if (value is null) return;
        IRow row = sheet.GetRow(rowNumber1 - 1) ?? sheet.CreateRow(rowNumber1 - 1);
        ICell cell = row.GetCell(col0) ?? row.CreateCell(col0);
        cell.SetCellValue(value);
    }

    public static void WritePlanRow(ISheet sheet, int rowNumber1, IReadOnlyList<string?> cells29)
    {
        if (cells29.Count != 29) throw new ArgumentException("plan row must have 29 entries A..AC");
        for (int c = 0; c < 29; c++) SetText(sheet, rowNumber1, c, cells29[c]);
    }

    /// <summary>Reads a cell's display text (blank/missing -> empty string).</summary>
    public static string ReadText(ISheet sheet, int rowNumber1, int col0)
    {
        IRow? row = sheet.GetRow(rowNumber1 - 1);
        ICell? cell = row?.GetCell(col0);
        if (cell is null) return "";
        return new DataFormatter(CultureInfo.InvariantCulture).FormatCellValue(cell);
    }

    public static string[] ReadRow29(ISheet sheet, int rowNumber1)
    {
        var values = new string[29];
        for (int c = 0; c < 29; c++) values[c] = ReadText(sheet, rowNumber1, c);
        return values;
    }

    public static List<(string Name, byte[] Data)> ReadZip(byte[] zipBytes)
    {
        var list = new List<(string, byte[])>();
        using var ms = new MemoryStream(zipBytes, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: Cp936);
        foreach (var entry in archive.Entries)
        {
            using var s = entry.Open();
            using var copy = new MemoryStream();
            s.CopyTo(copy);
            list.Add((entry.FullName, copy.ToArray()));
        }
        return list;
    }

    public static byte[] BuildZip(IEnumerable<(string Name, byte[] Data)> entries, Encoding? entryNameEncoding = null)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: entryNameEncoding ?? Cp936))
        {
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var s = entry.Open();
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    public static string[] ZipEntryNames(byte[] zipBytes) => ReadZip(zipBytes).Select(e => e.Name).ToArray();

    public static byte[]? ZipEntryData(byte[] zipBytes, string exactName)
    {
        foreach (var entry in ReadZip(zipBytes))
        {
            if (string.Equals(entry.Name, exactName, StringComparison.Ordinal)) return entry.Data;
        }
        return null;
    }

    /// <summary>Returns central-directory flags/name bytes for each entry, allowing encoding assertions.</summary>
    public static List<(string Name, ushort Flags, ushort Method, byte[] RawName)> ReadCentralDirectory(byte[] zipBytes)
    {
        var result = new List<(string, ushort, ushort, byte[])>();
        int eocd = -1;
        for (int i = zipBytes.Length - 22; i >= Math.Max(0, zipBytes.Length - 22 - 65535); i--)
        {
            if (zipBytes[i] == 0x50 && zipBytes[i + 1] == 0x4B && zipBytes[i + 2] == 0x05 && zipBytes[i + 3] == 0x06)
            {
                eocd = i;
                break;
            }
        }
        if (eocd < 0) throw new InvalidDataException("No EOCD found");
        int count = zipBytes[eocd + 10] | (zipBytes[eocd + 11] << 8);
        int offset = zipBytes[eocd + 16] | (zipBytes[eocd + 17] << 8) | (zipBytes[eocd + 18] << 16) | (zipBytes[eocd + 19] << 24);
        for (int i = 0; i < count; i++)
        {
            if (zipBytes[offset] != 0x50 || zipBytes[offset + 1] != 0x4B || zipBytes[offset + 2] != 0x01 || zipBytes[offset + 3] != 0x02)
                throw new InvalidDataException("Bad central directory signature");
            ushort flags = (ushort)(zipBytes[offset + 8] | (zipBytes[offset + 9] << 8));
            ushort method = (ushort)(zipBytes[offset + 10] | (zipBytes[offset + 11] << 8));
            int nameLen = zipBytes[offset + 28] | (zipBytes[offset + 29] << 8);
            int extraLen = zipBytes[offset + 30] | (zipBytes[offset + 31] << 8);
            int commentLen = zipBytes[offset + 32] | (zipBytes[offset + 33] << 8);
            byte[] rawName = zipBytes.AsSpan(offset + 46, nameLen).ToArray();
            result.Add((Cp936.GetString(rawName), flags, method, rawName));
            offset += 46 + nameLen + extraLen + commentLen;
        }
        return result;
    }
}
