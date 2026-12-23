using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ModerBox.RoutingConverter;

/// <summary>route.xml 结构无效（XML 语法错误或根元素不是 RoutingList）时抛出的异常。</summary>
public class RouteXmlFormatException : Exception
{
    public RouteXmlFormatException(string message) : base(message) { }
    public RouteXmlFormatException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>route.xml 的序列化/反序列化（UTF-8，无命名空间）。</summary>
public static class RouteXmlCodec
{
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>从文件读取并解析 route.xml。IO 错误原样抛出；结构错误抛 <see cref="RouteXmlFormatException"/>。</summary>
    public static RoutingListDocument Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    /// <summary>解析 route.xml 文本；缺失的可选属性/字段按空字符串处理。结构错误抛 <see cref="RouteXmlFormatException"/>。</summary>
    public static RoutingListDocument Parse(string xml)
    {
        if (xml == null) throw new ArgumentNullException(nameof(xml));
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new RouteXmlFormatException("route.xml 不是有效的 XML 文档：" + ex.Message, ex);
        }

        XElement? root = doc.Root;
        if (root == null || root.Name.LocalName != "RoutingList")
            throw new RouteXmlFormatException("route.xml 根元素必须是 RoutingList。");

        var result = new RoutingListDocument
        {
            Version = Attribute(root, "version") ?? "1",
            SourceXls = Attribute(root, "sourcexls") ?? string.Empty
        };

        foreach (XElement subElement in Children(root, "Substation"))
        {
            var substation = new RouteSubstation
            {
                Name = Attribute(subElement, "name") ?? string.Empty,
                Date = Attribute(subElement, "date") ?? string.Empty,
                Status = Attribute(subElement, "status") ?? string.Empty
            };
            foreach (XElement taskElement in Children(subElement, "Subtask"))
            {
                var subtask = new RouteSubtask { Name = Attribute(taskElement, "name") ?? string.Empty };
                foreach (XElement unitElement in Children(taskElement, "Unit"))
                {
                    var unit = new RouteUnit { Name = Attribute(unitElement, "name") ?? string.Empty };
                    foreach (XElement deviceElement in Children(unitElement, "Device"))
                    {
                        unit.Devices.Add(new RouteDevice
                        {
                            Name = Attribute(deviceElement, "name") ?? string.Empty,
                            DeviceId = Attribute(deviceElement, "DeviceId") ?? Attribute(deviceElement, "deviceid") ?? string.Empty,
                            Measurepoint = Attribute(deviceElement, "measurepoint") ?? string.Empty,
                            NormalImage = Attribute(deviceElement, "normalimage") ?? Attribute(deviceElement, "normalImage") ?? string.Empty,
                            AbnormalImage = Attribute(deviceElement, "abnormalimage") ?? Attribute(deviceElement, "abnormalImage") ?? string.Empty,
                            MeasurementPart = Attribute(deviceElement, "MeasurementPart") ?? string.Empty,
                            RowNumber = ParseRowNumber(Attribute(deviceElement, "RowNumber"))
                        });
                    }
                    subtask.Units.Add(unit);
                }
                substation.Subtasks.Add(subtask);
            }
            result.Substations.Add(substation);
        }
        return result;
    }

    /// <summary>
    /// 序列化为 UTF-8（无 BOM）route.xml 文本（含 XML 声明，2 空格缩进，LF 换行）。
    /// 属性顺序：RoutingList: version, sourcexls；Substation: name, date, status；Subtask/Unit: name；
    /// Device: name, measurepoint, MeasurementPart, normalimage, abnormalimage, RowNumber（仅此六项，DeviceId 不序列化）。空值也输出为空属性。
    /// </summary>
    public static string Serialize(RoutingListDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));

        var root = new XElement("RoutingList",
            new XAttribute("version", document.Version ?? "1"),
            new XAttribute("sourcexls", document.SourceXls ?? string.Empty));

        foreach (RouteSubstation substation in document.Substations ?? new List<RouteSubstation>())
        {
            var subElement = new XElement("Substation",
                new XAttribute("name", substation.Name ?? string.Empty),
                new XAttribute("date", substation.Date ?? string.Empty),
                new XAttribute("status", substation.Status ?? string.Empty));
            foreach (RouteSubtask subtask in substation.Subtasks ?? new List<RouteSubtask>())
            {
                var taskElement = new XElement("Subtask", new XAttribute("name", subtask.Name ?? string.Empty));
                foreach (RouteUnit unit in subtask.Units ?? new List<RouteUnit>())
                {
                    var unitElement = new XElement("Unit", new XAttribute("name", unit.Name ?? string.Empty));
                    foreach (RouteDevice device in unit.Devices ?? new List<RouteDevice>())
                    {
                        unitElement.Add(new XElement("Device",
                            new XAttribute("name", device.Name ?? string.Empty),
                            new XAttribute("measurepoint", device.Measurepoint ?? string.Empty),
                            new XAttribute("MeasurementPart", device.MeasurementPart ?? string.Empty),
                            new XAttribute("normalimage", device.NormalImage ?? string.Empty),
                            new XAttribute("abnormalimage", device.AbnormalImage ?? string.Empty),
                            new XAttribute("RowNumber", device.RowNumber.ToString(CultureInfo.InvariantCulture))));
                    }
                    taskElement.Add(unitElement);
                }
                subElement.Add(taskElement);
            }
            root.Add(subElement);
        }

        var xdoc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8NoBom,
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            OmitXmlDeclaration = false
        };
        using var buffer = new MemoryStream();
        using (XmlWriter writer = XmlWriter.Create(buffer, settings))
            xdoc.Save(writer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>序列化并写为 UTF-8（无 BOM）文件（覆盖）。</summary>
    public static void Save(RoutingListDocument document, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        File.WriteAllText(Path.GetFullPath(path), Serialize(document), Utf8NoBom);
    }

    private static int ParseRowNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
    }

    private static string? Attribute(XElement element, string name)
    {
        XAttribute? exact = element.Attribute(name);
        if (exact != null) return exact.Value;
        foreach (XAttribute attribute in element.Attributes())
        {
            if (string.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
                return attribute.Value;
        }
        return null;
    }

    private static IEnumerable<XElement> Children(XElement parent, string localName)
    {
        foreach (XElement child in parent.Elements())
        {
            if (child.Name.LocalName == localName) yield return child;
        }
    }
}
