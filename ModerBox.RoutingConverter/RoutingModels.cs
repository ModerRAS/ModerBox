using System;
using System.Collections.Generic;

namespace ModerBox.RoutingConverter;

/// <summary>route.xml 的内存模型（根元素 RoutingList）。</summary>
public sealed class RoutingListDocument
{
    /// <summary>根属性 version（v1.1：默认并生成 "1"；解析端不校验数值，保留原文）。</summary>
    public string Version { get; set; } = "1";

    /// <summary>根属性 sourcexls：ZIP 内 XLS 条目文件名。</summary>
    public string SourceXls { get; set; } = string.Empty;

    /// <summary>变电站列表，按工作表顺序。</summary>
    public List<RouteSubstation> Substations { get; set; } = new List<RouteSubstation>();
}

/// <summary>route.xml 的 Substation 元素。</summary>
public sealed class RouteSubstation
{
    /// <summary>name 属性：工作表名。</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>date 属性：J3 显示文本原文。</summary>
    public string Date { get; set; } = string.Empty;
    /// <summary>status 属性：AC4 显示文本原文。</summary>
    public string Status { get; set; } = string.Empty;
    /// <summary>Subtask 子元素，按行序分组。</summary>
    public List<RouteSubtask> Subtasks { get; set; } = new List<RouteSubtask>();
}

/// <summary>route.xml 的 Subtask 元素。</summary>
public sealed class RouteSubtask
{
    /// <summary>name 属性（F 列 Trim 后）。</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Unit 子元素。</summary>
    public List<RouteUnit> Units { get; set; } = new List<RouteUnit>();
}

/// <summary>route.xml 的 Unit 元素。</summary>
public sealed class RouteUnit
{
    /// <summary>name 属性（B 列 Trim 后）。</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Device 子元素，按行序。</summary>
    public List<RouteDevice> Devices { get; set; } = new List<RouteDevice>();
}

/// <summary>route.xml 的 Device 元素（自闭合）。</summary>
public sealed class RouteDevice
{
    /// <summary>XML 属性 name（C 列 Trim 后）。</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>D 列设备 ID 的便利属性；不序列化进 route.xml（XML 仅六属性），解析时对旧/未知 DeviceId 属性容错读入。</summary>
    public string DeviceId { get; set; } = string.Empty;
    /// <summary>XML 属性 measurepoint（J 列 Trim 后）。</summary>
    public string Measurepoint { get; set; } = string.Empty;
    /// <summary>XML 属性 normalimage（K 列 Trim 后）。</summary>
    public string NormalImage { get; set; } = string.Empty;
    /// <summary>XML 属性 abnormalimage（N 列 Trim 后）。</summary>
    public string AbnormalImage { get; set; } = string.Empty;
    /// <summary>XML 属性 MeasurementPart（H 列 Trim 后；保留该大小写）。</summary>
    public string MeasurementPart { get; set; } = string.Empty;
    /// <summary>XML 属性 RowNumber（1 基 Excel 数据行号；解析缺失或无效默认 0；生成时首数据行 7 递增）。</summary>
    public int RowNumber { get; set; }
}

/// <summary>
/// 巡检计划工作簿中从第 7 行开始的一行数据（A..AC 共 29 列，均为显示文本字符串）。
/// 列下标固定为 0=A ... 28=AC。仅语义列提供命名属性，其余透传列用索引器/Values 读写且原样往返。
/// </summary>
public sealed class RoutingPlanRow
{
    /// <summary>列数（A..AC = 29）。</summary>
    public const int ColumnCount = 29;

    private readonly string[] _values = new string[ColumnCount];

    public RoutingPlanRow()
    {
        for (int i = 0; i < _values.Length; i++) _values[i] = string.Empty;
    }

    /// <summary>该行在原工作表中的 1 基 Excel 行号。副本行继承被匹配原始行的行号。</summary>
    public int RowNumber { get; set; }

    /// <summary>按 0 基列下标（0=A … 28=AC）读写显示文本；写 null 视为空串。</summary>
    public string this[int columnIndex]
    {
        get
        {
            if (columnIndex < 0 || columnIndex >= ColumnCount)
                throw new ArgumentOutOfRangeException(nameof(columnIndex), "列下标必须在 0..28（A..AC）之间。");
            return _values[columnIndex];
        }
        set
        {
            if (columnIndex < 0 || columnIndex >= ColumnCount)
                throw new ArgumentOutOfRangeException(nameof(columnIndex), "列下标必须在 0..28（A..AC）之间。");
            _values[columnIndex] = value ?? string.Empty;
        }
    }

    /// <summary>长度为 29 的底层字符串数组（0=A … 28=AC）。</summary>
    public string[] Values => _values;

    /// <summary>A：序号。</summary>
    public string No { get => this[0]; set => this[0] = value; }
    /// <summary>B：单元名。</summary>
    public string UnitName { get => this[1]; set => this[1] = value; }
    /// <summary>C：设备名。</summary>
    public string DeviceName { get => this[2]; set => this[2] = value; }
    /// <summary>D：设备 ID。</summary>
    public string DeviceId { get => this[3]; set => this[3] = value; }
    /// <summary>E：电压等级。</summary>
    public string VoltageLevel { get => this[4]; set => this[4] = value; }
    /// <summary>F：子任务名。</summary>
    public string SubtaskName { get => this[5]; set => this[5] = value; }
    /// <summary>G：图片位置。</summary>
    public string PositionOfTheImage { get => this[6]; set => this[6] = value; }
    /// <summary>H：测量点 ID（必需非空）。</summary>
    public string MeasurementPointId { get => this[7]; set => this[7] = value; }
    /// <summary>I：标准图。</summary>
    public string StandardImage { get => this[8]; set => this[8] = value; }
    /// <summary>J：测点部位/标签（route.xml 的 measurepoint）。</summary>
    public string MeasurementPart { get => this[9]; set => this[9] = value; }
    /// <summary>K：正常巡检图文件名。</summary>
    public string NormalInspectionImageName { get => this[10]; set => this[10] = value; }
    /// <summary>N：异常巡检图文件名（阶段一 abnormalimage=N.Trim()；阶段二写入 copy.N）。</summary>
    public string AbnormalImageName { get => this[13]; set => this[13] = value; }
    /// <summary>X：结果（正常/异常）。</summary>
    public string Result { get => this[23]; set => this[23] = value; }
    /// <summary>Y：正常巡检图对应的 .dat 文件名。</summary>
    public string NormalInspectionImageDataFile { get => this[24]; set => this[24] = value; }
    /// <summary>AB：异常巡检图对应的 .dat 文件名。</summary>
    public string AbnormalImageDataFile { get => this[27]; set => this[27] = value; }
    /// <summary>AC：数据区透传 Guid（状态只读 AC4）。</summary>
    public string Guid { get => this[28]; set => this[28] = value; }

    /// <summary>创建该行的独立浅克隆（字符串不可变，值数组复制；RowNumber 一并复制）。</summary>
    public RoutingPlanRow Clone()
    {
        var copy = new RoutingPlanRow { RowNumber = RowNumber };
        Array.Copy(_values, copy._values, ColumnCount);
        return copy;
    }
}
