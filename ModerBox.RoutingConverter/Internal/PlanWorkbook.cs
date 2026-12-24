using System;
using System.Collections.Generic;
using System.Globalization;
using NPOI.SS.UserModel;

namespace ModerBox.RoutingConverter.Internal;

/// <summary>单个工作表解析出的巡检计划数据。</summary>
internal sealed class PlanSheetData
{
    public string SheetName { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SubstationId { get; set; } = string.Empty;
    public List<RoutingPlanRow> Rows { get; set; } = new List<RoutingPlanRow>();
}

/// <summary>工作簿数据区格式错误（非全空行 H 列为空）。</summary>
internal sealed class RoutingPlanFormatException : Exception
{
    public RoutingPlanFormatException(string sheetName, int rowNumber, string message) : base(message)
    {
        SheetName = sheetName;
        RowNumber = rowNumber;
    }

    public string SheetName { get; }
    public int RowNumber { get; }
}

/// <summary>把单元格按显示文本转成字符串（InvariantCulture；公式尽量用 NPOI 求值器）。</summary>
internal sealed class WorkbookTextAccessor
{
    private readonly DataFormatter _formatter = new DataFormatter(CultureInfo.InvariantCulture);
    private readonly IWorkbook _workbook;
    private IFormulaEvaluator? _evaluator;
    private bool _evaluatorTried;

    public WorkbookTextAccessor(IWorkbook workbook)
    {
        _workbook = workbook;
    }

    public string GetText(ISheet sheet, int rowIndex, int columnIndex)
    {
        try
        {
            IRow? row = sheet.GetRow(rowIndex);
            if (row == null) return string.Empty;
            ICell? cell = row.GetCell(columnIndex);
            if (cell == null) return string.Empty;
            if (cell.CellType == CellType.Formula)
            {
                IFormulaEvaluator? evaluator = GetEvaluator();
                if (evaluator != null)
                {
                    string? evaluated = _formatter.FormatCellValue(cell, evaluator);
                    if (evaluated != null) return evaluated;
                }
            }
            return _formatter.FormatCellValue(cell) ?? string.Empty;
        }
        catch
        {
            return SafeFallback(sheet, rowIndex, columnIndex);
        }
    }

    private IFormulaEvaluator? GetEvaluator()
    {
        if (_evaluatorTried) return _evaluator;
        _evaluatorTried = true;
        try
        {
            _evaluator = WorkbookFactory.CreateFormulaEvaluator(_workbook);
        }
        catch
        {
            _evaluator = null;
        }
        return _evaluator;
    }

    private static string SafeFallback(ISheet sheet, int rowIndex, int columnIndex)
    {
        try
        {
            ICell? cell = sheet.GetRow(rowIndex)?.GetCell(columnIndex);
            if (cell == null) return string.Empty;
            switch (cell.CellType)
            {
                case CellType.String: return cell.StringCellValue ?? string.Empty;
                case CellType.Numeric: return cell.NumericCellValue.ToString(CultureInfo.InvariantCulture);
                case CellType.Boolean: return cell.BooleanCellValue ? "TRUE" : "FALSE";
                case CellType.Formula:
                    try { return cell.CellFormula ?? string.Empty; } catch { return string.Empty; }
                default: return string.Empty;
            }
        }
        catch
        {
            return string.Empty;
        }
    }
}

/// <summary>固定模板工作簿的行/元数据读取规则（规格第 4 节）。</summary>
internal static class RoutingPlanWorkbook
{
    public const int DataStartRowIndex = 6;
    public const int ColumnCount = 29;
    public const int IndexJ = 9;
    public const int IndexH = 7;
    public const int IndexB = 1;

    /// <summary>读取除第一张（封面）外的所有工作表，作为变电站数据。</summary>
    public static List<PlanSheetData> ReadSubstationSheets(IWorkbook workbook)
    {
        var accessor = new WorkbookTextAccessor(workbook);
        var result = new List<PlanSheetData>();
        int count = workbook.NumberOfSheets;
        for (int index = 1; index < count; index++)
        {
            ISheet sheet = workbook.GetSheetAt(index);
            if (sheet == null) continue;
            result.Add(ReadSheet(workbook, sheet, accessor));
        }
        return result;
    }

    public static PlanSheetData ReadSheet(IWorkbook workbook, ISheet sheet, WorkbookTextAccessor accessor)
    {
        var data = new PlanSheetData
        {
            SheetName = sheet.SheetName,
            Date = accessor.GetText(sheet, 2, IndexJ),
            Status = accessor.GetText(sheet, 3, 28),
            SubstationId = accessor.GetText(sheet, 4, 3),
            Rows = ReadRows(sheet, accessor)
        };
        return data;
    }

    /// <summary>从第 7 行（0 基 6）连续读取，到第一个 A..AC 全部空白（Trim 后为空）的行为止。
    /// 任意非全空行若 H 列为空（Trim 后为空）抛 <see cref="RoutingPlanFormatException"/>（消息含工作表名与 1 基 Excel 行号）。</summary>
    public static List<RoutingPlanRow> ReadRows(ISheet sheet, WorkbookTextAccessor accessor)
    {
        var rows = new List<RoutingPlanRow>();
        for (int rowIndex = DataStartRowIndex; ; rowIndex++)
        {
            IRow? physicalRow = sheet.GetRow(rowIndex);
            if (physicalRow == null) break;
            var values = new string[ColumnCount];
            bool allBlank = true;
            for (int column = 0; column < ColumnCount; column++)
            {
                string text = accessor.GetText(sheet, rowIndex, column) ?? string.Empty;
                values[column] = text;
                if (!string.IsNullOrWhiteSpace(text)) allBlank = false;
            }
            if (allBlank) break;
            int excelRowNumber = rowIndex + 1;
            if (string.IsNullOrWhiteSpace(values[IndexH]))
            {
                string message = $"工作表“{sheet.SheetName}”第 {excelRowNumber} 行（Excel 行号 {excelRowNumber}）的 H 列 (MeasurementPointId) 为空，无法转换。";
                throw new RoutingPlanFormatException(sheet.SheetName, excelRowNumber, message);
            }
            var row = new RoutingPlanRow { RowNumber = excelRowNumber };
            Array.Copy(values, row.Values, ColumnCount);
            rows.Add(row);
        }
        return rows;
    }

    public static ISheet? FindSheetByName(IWorkbook workbook, string name)
    {
        ISheet? exact = workbook.GetSheet(name);
        if (exact != null) return exact;
        int count = workbook.NumberOfSheets;
        for (int i = 0; i < count; i++)
        {
            string sheetName = workbook.GetSheetName(i);
            if (string.Equals(sheetName, name, StringComparison.OrdinalIgnoreCase))
                return workbook.GetSheetAt(i);
        }
        return null;
    }

    public static int GetSheetIndex(IWorkbook workbook, ISheet sheet)
    {
        int count = workbook.NumberOfSheets;
        for (int i = 0; i < count; i++)
        {
            if (ReferenceEquals(workbook.GetSheetAt(i), sheet)) return i;
        }
        try { return workbook.GetSheetIndex(sheet); } catch { return -1; }
    }
}
