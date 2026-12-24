using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

internal static class StageTwoHelpers
{
    public static readonly DateTime FixedClock = new(2026, 12, 23, 18, 30, 15, 789, DateTimeKind.Unspecified);
    public static readonly long FixedClockNumber = 20261223183015789L;

    public static RouteDevice Dev(string name, string h, string j = "", string normal = "", string abnormal = "", int row = 0, string deviceId = "") =>
        new()
        {
            Name = name,
            DeviceId = deviceId,
            Measurepoint = j,
            MeasurementPart = h,
            NormalImage = normal,
            AbnormalImage = abnormal,
            RowNumber = row,
        };

    public static RoutingListDocument SingleStationDoc(string station, string status, params RouteDevice[] devices) =>
        SingleStationDoc(station, status, "巡检任务", "单元1", devices);

    public static RoutingListDocument SingleStationDoc(string station, string status, string taskName, string unitName, params RouteDevice[] devices)
    {
        var doc = new RoutingListDocument { Version = "1", SourceXls = "计划.xls" };
        var sub = new RouteSubstation { Name = station, Date = "2026-12-23", Status = status };
        var task = new RouteSubtask { Name = taskName };
        var unit = new RouteUnit { Name = unitName };
        unit.Devices.AddRange(devices);
        task.Units.Add(unit);
        sub.Subtasks.Add(task);
        doc.Substations.Add(sub);
        return doc;
    }

    public static void WriteRoute(string directory, RoutingListDocument doc, string fileName = "route.xml")
    {
        File.WriteAllText(Path.Combine(directory, fileName), RouteXmlCodec.Serialize(doc), new UTF8Encoding(false));
    }

    public static void WriteOriginalZip(string directory, byte[] xls, string zipName = "original.zip", string entryName = "计划.xls")
    {
        File.WriteAllBytes(Path.Combine(directory, zipName), Fixtures.BuildZip(new[] { (entryName, xls) }));
    }

    public static string WriteImage(string directory, string station, string imageName, byte[]? data = null)
    {
        string site = Path.Combine(directory, "DCIM", station);
        Directory.CreateDirectory(site);
        string path = Path.Combine(site, imageName);
        File.WriteAllBytes(path, data ?? Encoding.UTF8.GetBytes("synthetic-image:" + imageName));
        return path;
    }

    public static string ImagePath(string directory, string station, string imageName) =>
        Path.GetFullPath(Path.Combine(directory, "DCIM", station, imageName));

    public static string[] CloneWith(string[] source, params (int Col, string Value)[] overrides)
    {
        var copy = (string[])source.Clone();
        foreach (var (col, value) in overrides) copy[col] = value;
        return copy;
    }

    public static void AssertRow29(ISheet sheet, int rowNumber, string?[] expected, string context)
    {
        for (int c = 0; c < 29; c++)
        {
            string actual = Fixtures.ReadText(sheet, rowNumber, c);
            Assert.AreEqual(expected[c] ?? "", actual, $"{context}: Excel row {rowNumber}, column index {c} ({(char)('A' + (c < 26 ? c : 0))}{(c >= 26 ? (char)('A' + c - 26) : '\0')})".Replace("\0", ""));
        }
    }

    public static void AssertBlankRows(ISheet sheet, int fromRow, int scan = 3)
    {
        for (int r = fromRow; r < fromRow + scan; r++)
            for (int c = 0; c < 29; c++)
                Assert.AreEqual("", Fixtures.ReadText(sheet, r, c), $"expected no leftover data at Excel row {r}, column index {c}");
    }
}
