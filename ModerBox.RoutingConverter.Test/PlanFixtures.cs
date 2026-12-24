using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Test;

/// <summary>Column indices A..AC (0-based) for the 29 plan columns.</summary>
internal static class PlanCols
{
    public const int A = 0, B = 1, C = 2, D = 3, E = 4, F = 5, G = 6, H = 7, I = 8, J = 9, K = 10;
    public const int L = 11, M = 12, N = 13, O = 14, P = 15, Q = 16, R = 17, S = 18, T = 19, U = 20, V = 21, W = 22;
    public const int X = 23, Y = 24, Z = 25, AA = 26, AB = 27, AC = 28;
}

/// <summary>Builds synthetic "巡检计划" sheets using only public NPOI APIs.</summary>
internal static class PlanFixture
{
    public static readonly string[] Header29 =
    {
        "序号", "单元", "设备名", "设备ID", "电压等级", "子任务", "图片位置", "测量点ID", "标准图", "测点部位",
        "正常巡检图", "L1", "M2", "异常巡检图", "O1", "P1", "Q1", "R1", "S1", "T1", "U1", "V1", "W1",
        "结果", "正常dat", "Z1", "AA1", "异常dat", "GUID",
    };

    /// <summary>Adds the first (cover) sheet. It intentionally contains a non-blank row with empty H: it must never be parsed.</summary>
    public static ISheet AddCover(IWorkbook wb, string name = "封面说明")
    {
        ISheet s = wb.CreateSheet(name);
        Fixtures.SetText(s, 1, PlanCols.A, "巡检计划封面");
        Fixtures.SetText(s, 3, PlanCols.J, "封面日期不是变电站日期");
        Fixtures.SetText(s, 4, PlanCols.AC, "封面状态不是站点状态");
        Fixtures.SetText(s, 5, PlanCols.D, "COVER-ID");
        Fixtures.SetText(s, 7, PlanCols.C, "封面非计划行（若被解析会因 H 空而报错）");
        return s;
    }

    /// <summary>Adds a station sheet with fixed cells J3, AC4, D5 and a header row 6. Rows 1..6 must never be parsed as data.</summary>
    public static ISheet AddStation(IWorkbook wb, string name, string date, string substationId, string status)
    {
        ISheet s = wb.CreateSheet(name);
        Fixtures.SetText(s, 1, PlanCols.A, "巡检计划 - " + name);
        Fixtures.SetText(s, 2, PlanCols.B, "编制：黑盒验证");
        Fixtures.SetText(s, 3, PlanCols.J, date);
        Fixtures.SetText(s, 4, PlanCols.A, "状态");
        Fixtures.SetText(s, 4, PlanCols.AC, status);
        Fixtures.SetText(s, 5, PlanCols.B, "变电站");
        Fixtures.SetText(s, 5, PlanCols.D, substationId);
        for (int c = 0; c < 29; c++) Fixtures.SetText(s, 6, c, Header29[c]);
        return s;
    }

    public static string?[] Row(params (int Col, string? Value)[] cells)
    {
        var row = new string?[29];
        foreach (var (col, value) in cells) row[col] = value;
        return row;
    }

    public static void WriteRow(ISheet sheet, int rowNumber, string?[] cells) => Fixtures.WritePlanRow(sheet, rowNumber, cells);

    public static string[] FullRow(string prefix)
    {
        var row = new string[29];
        for (int i = 0; i < 29; i++) row[i] = prefix + "-" + ((char)('A' + i));
        return row;
    }
}
