using System.Text;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("RouteXml")]
public sealed class RouteXmlCodecTests
{
    private static RoutingListDocument SampleDocument()
    {
        var doc = new RoutingListDocument
        {
            Version = "1",
            SourceXls = "计划 & \"A\" <x>.xls",
        };
        doc.Substations.Add(new RouteSubstation
        {
            Name = "变电站 <A> & \"B\" 'C'",
            Date = "2026-12-23\r\n 第二行\t制表",
            Status = " SD卡 ",
            Subtasks =
            {
                new RouteSubtask
                {
                    Name = "任务 😀 二",
                    Units =
                    {
                        new RouteUnit
                        {
                            Name = "单元 1",
                            Devices =
                            {
                                new RouteDevice { Name = "设备 & <1>", DeviceId = "SECRET-DEVICE-ID-123", Measurepoint = "接头 \"A\" 'B'", MeasurementPart = "MP-01", NormalImage = "n<&>.jpg", AbnormalImage = "a.jpg", RowNumber = 7 },
                                new RouteDevice { RowNumber = 8 },
                            },
                        },
                        new RouteUnit { Name = "空单元" },
                    },
                },
                new RouteSubtask
                {
                    Name = "任务2",
                    Units =
                    {
                        new RouteUnit
                        {
                            Name = "单元2",
                            Devices = { new RouteDevice { Name = "设备2", RowNumber = 2147483647 } },
                        },
                    },
                },
            },
        });
        return doc;
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Assert.IsInstanceOfType(ex, typeof(T), $"Expected {typeof(T).Name}, got {ex.GetType().Name}: {ex.Message}");
            return;
        }
        Assert.Fail($"Expected {typeof(T).Name} but no exception was thrown.");
    }

    private static string AttrSignature(XElement e) =>
        string.Join("|", e.Attributes().Where(a => a.Name.Namespace == XNamespace.None).Select(a => a.Name.LocalName + "=" + a.Value));

    [TestMethod]
    public void ModelDefaults_MatchV11Contract()
    {
        var doc = new RoutingListDocument();
        Assert.AreEqual("1", doc.Version, "v1.1 default version is the numeric text 1");
        Assert.AreEqual("", doc.SourceXls);
        Assert.IsNotNull(doc.Substations);
        Assert.AreEqual(0, doc.Substations.Count);

        var sub = new RouteSubstation();
        Assert.AreEqual("", sub.Name);
        Assert.AreEqual("", sub.Date);
        Assert.AreEqual("", sub.Status);
        Assert.IsNotNull(sub.Subtasks);
        Assert.AreEqual(0, sub.Subtasks.Count);

        var task = new RouteSubtask();
        Assert.AreEqual("", task.Name);
        Assert.IsNotNull(task.Units);
        Assert.AreEqual(0, task.Units.Count);

        var unit = new RouteUnit();
        Assert.AreEqual("", unit.Name);
        Assert.IsNotNull(unit.Devices);
        Assert.AreEqual(0, unit.Devices.Count);

        var dev = new RouteDevice();
        Assert.AreEqual("", dev.Name);
        Assert.AreEqual("", dev.DeviceId);
        Assert.AreEqual("", dev.Measurepoint);
        Assert.AreEqual("", dev.NormalImage);
        Assert.AreEqual("", dev.AbnormalImage);
        Assert.AreEqual("", dev.MeasurementPart);
        Assert.AreEqual(0, dev.RowNumber);
    }

    [TestMethod]
    public void Serialize_MinimalDocument_DeclarationDefaultsNamespaceAndAttributeOrder()
    {
        string xml = RouteXmlCodec.Serialize(new RoutingListDocument());
        Assert.IsTrue(xml.Length > 0 && (int)xml[0] != 0xFEFF, "Serialize string must not start with a BOM character (avoid C# BOM literal pitfall)");
        Assert.IsFalse(xml.Contains("\r"), "LF only");
        Assert.IsTrue(xml.TrimStart().StartsWith("<?xml "), "must include an XML declaration: " + xml);
        StringAssert.Contains(xml.ToLowerInvariant(), "encoding=\"utf-8\"");
        Assert.IsFalse(xml.Contains("xmlns"), "no namespace declarations");
        var xdoc = XDocument.Parse(xml);
        Assert.AreEqual("1.0", xdoc.Declaration?.Version);
        Assert.AreEqual("utf-8", (xdoc.Declaration?.Encoding ?? "").ToLowerInvariant());
        XElement root = xdoc.Root!;
        Assert.AreEqual("RoutingList", root.Name.LocalName);
        Assert.AreEqual(XNamespace.None, root.Name.Namespace);
        Assert.AreEqual("version=1|sourcexls=", AttrSignature(root));
        Assert.AreEqual(0, root.Elements().Count());
        Assert.AreEqual("1", root.Attribute("version")!.Value);
        Assert.AreEqual("", root.Attribute("sourcexls")!.Value);
    }

    [TestMethod]
    public void Serialize_RichDocument_ExactV11SixDeviceAttributesOrderValuesAndIndentation()
    {
        var doc = SampleDocument();
        string xml = RouteXmlCodec.Serialize(doc);
        Assert.IsFalse(xml.Contains("\r"), "LF only");
        Assert.IsFalse(xml.Contains("\t"), "indent is spaces, not tabs");
        var xdoc = XDocument.Parse(xml);
        AssertAllNoNamespace(xdoc);
        XElement root = xdoc.Root!;
        Assert.AreEqual("version=1|sourcexls=计划 & \"A\" <x>.xls", AttrSignature(root));
        Assert.AreEqual(1, root.Elements("Substation").Count());
        XElement sub = root.Elements("Substation").First();
        Assert.AreEqual("name=变电站 <A> & \"B\" 'C'|date=2026-12-23\r\n 第二行\t制表|status= SD卡 ", AttrSignature(sub));
        Assert.AreEqual(2, sub.Elements("Subtask").Count());
        XElement task = sub.Elements("Subtask").First();
        Assert.AreEqual("name=任务 😀 二", AttrSignature(task));
        Assert.AreEqual(2, task.Elements("Unit").Count());
        XElement unit = task.Elements("Unit").First();
        Assert.AreEqual("name=单元 1", AttrSignature(unit));
        XElement[] devices = unit.Elements("Device").ToArray();
        Assert.AreEqual(2, devices.Length);
        Assert.AreEqual("name=设备 & <1>|measurepoint=接头 \"A\" 'B'|MeasurementPart=MP-01|normalimage=n<&>.jpg|abnormalimage=a.jpg|RowNumber=7", AttrSignature(devices[0]));
        Assert.AreEqual("name=|measurepoint=|MeasurementPart=|normalimage=|abnormalimage=|RowNumber=8", AttrSignature(devices[1]));
        Assert.IsFalse(xml.Contains("DeviceId"), "v1.1 Device must not serialize DeviceId");
        Assert.IsFalse(xml.Contains("SECRET-DEVICE-ID-123"), "DeviceId value must not leak into XML");
        Assert.IsFalse(xml.Contains("deviceid", StringComparison.OrdinalIgnoreCase), "no DeviceId attribute in any case");

        string[] lines = xml.Split('\n');
        Assert.IsTrue(lines.Any(l => l.StartsWith("<RoutingList ")));
        Assert.IsTrue(lines.Any(l => l.StartsWith("  <Substation ")));
        Assert.IsTrue(lines.Any(l => l.StartsWith("    <Subtask ")));
        Assert.IsTrue(lines.Any(l => l.StartsWith("      <Unit ")));
        Assert.IsTrue(lines.Any(l => l.StartsWith("        <Device ")));
        foreach (string line in lines)
        {
            int leading = line.TakeWhile(ch => ch == ' ').Count();
            Assert.AreEqual(0, leading % 2, "leading indentation must be a multiple of two spaces: " + line);
        }
    }

    private static void AssertAllNoNamespace(XDocument xdoc)
    {
        foreach (XElement e in xdoc.Root!.DescendantsAndSelf())
        {
            Assert.AreEqual(XNamespace.None, e.Name.Namespace, "element namespace of " + e.Name.LocalName);
            foreach (XAttribute a in e.Attributes()) Assert.AreEqual(XNamespace.None, a.Name.Namespace, "attribute namespace of " + a.Name.LocalName);
        }
    }

    [TestMethod]
    public void SerializeEmbeddedRoundTrip_PreservesAllEscapedTextAndUnicode()
    {
        var doc = SampleDocument();
        string xml = RouteXmlCodec.Serialize(doc);
        var round = RouteXmlCodec.Parse(xml);
        Assert.AreEqual(doc.Version, round.Version);
        Assert.AreEqual(doc.SourceXls, round.SourceXls);
        Assert.AreEqual(doc.Substations.Count, round.Substations.Count);
        for (int s = 0; s < doc.Substations.Count; s++)
        {
            var a = doc.Substations[s];
            var b = round.Substations[s];
            Assert.AreEqual(a.Name, b.Name);
            Assert.AreEqual(a.Date, b.Date, "attribute whitespace and CR/LF must survive round-trip");
            Assert.AreEqual(a.Status, b.Status);
            Assert.AreEqual(a.Subtasks.Count, b.Subtasks.Count);
            for (int t = 0; t < a.Subtasks.Count; t++)
            {
                Assert.AreEqual(a.Subtasks[t].Name, b.Subtasks[t].Name);
                Assert.AreEqual(a.Subtasks[t].Units.Count, b.Subtasks[t].Units.Count);
                for (int u = 0; u < a.Subtasks[t].Units.Count; u++)
                {
                    Assert.AreEqual(a.Subtasks[t].Units[u].Name, b.Subtasks[t].Units[u].Name);
                    var ad = a.Subtasks[t].Units[u].Devices;
                    var bd = b.Subtasks[t].Units[u].Devices;
                    Assert.AreEqual(ad.Count, bd.Count);
                    for (int d = 0; d < ad.Count; d++)
                    {
                        Assert.AreEqual(ad[d].Name, bd[d].Name);
                        Assert.AreEqual(ad[d].Measurepoint, bd[d].Measurepoint);
                        Assert.AreEqual(ad[d].MeasurementPart, bd[d].MeasurementPart);
                        Assert.AreEqual(ad[d].NormalImage, bd[d].NormalImage);
                        Assert.AreEqual(ad[d].AbnormalImage, bd[d].AbnormalImage);
                        Assert.AreEqual(ad[d].RowNumber, bd[d].RowNumber);
                        Assert.AreEqual("", bd[d].DeviceId, "DeviceId is never serialized so it parses back empty");
                    }
                }
            }
        }
        Assert.AreEqual(xml, RouteXmlCodec.Serialize(round), "serialize -> parse -> serialize is stable");
    }

    [TestMethod]
    public void Parse_LegacyDeviceId_IsReadForCompatibilityButNeverWrittenAgain()
    {
        const string legacy = "<RoutingList version=\"1\" sourcexls=\"legacy.xls\"><Substation name=\"站\" date=\"d\" status=\"SD卡\"><Subtask name=\"任务\"><Unit name=\"单元\"><Device name=\"设备\" DeviceId=\"LEGACY-ID-9\" measurepoint=\"mp\" MeasurementPart=\"h\" normalimage=\"n.jpg\" abnormalimage=\"a.jpg\" RowNumber=\"5\" /></Unit></Subtask></Substation></RoutingList>";
        var doc = RouteXmlCodec.Parse(legacy);
        RouteDevice dev = doc.Substations[0].Subtasks[0].Units[0].Devices[0];
        Assert.AreEqual("LEGACY-ID-9", dev.DeviceId, "legacy DeviceId may be read into the convenience property");
        string serialized = RouteXmlCodec.Serialize(doc);
        Assert.IsFalse(serialized.Contains("DeviceId", StringComparison.OrdinalIgnoreCase), serialized);
        Assert.IsFalse(serialized.Contains("LEGACY-ID-9"), serialized);
        var again = RouteXmlCodec.Parse(serialized);
        Assert.AreEqual("", again.Substations[0].Subtasks[0].Units[0].Devices[0].DeviceId);
    }

    [TestMethod]
    public void Parse_MissingVersionDefaultsTo1_PresentVersionIsPreservedUnvalidated()
    {
        Assert.AreEqual("1", RouteXmlCodec.Parse("<RoutingList />").Version);
        Assert.AreEqual("1", RouteXmlCodec.Parse("<RoutingList><Substation name=\"s\" /></RoutingList>").Version);
        Assert.AreEqual("1.0", RouteXmlCodec.Parse("<RoutingList version=\"1.0\" />").Version);
        Assert.AreEqual("not-a-number", RouteXmlCodec.Parse("<RoutingList version=\"not-a-number\" />").Version);

        var serializedDefault = RouteXmlCodec.Serialize(new RoutingListDocument());
        Assert.AreEqual("1", XDocument.Parse(serializedDefault).Root!.Attribute("version")!.Value);

        var nullVersion = new RoutingListDocument { Version = null! };
        Assert.AreEqual("1", XDocument.Parse(RouteXmlCodec.Serialize(nullVersion)).Root!.Attribute("version")!.Value, "null version falls back to 1");

        var oldVersion = new RoutingListDocument { Version = "1.0" };
        Assert.AreEqual("1.0", XDocument.Parse(RouteXmlCodec.Serialize(oldVersion)).Root!.Attribute("version")!.Value, "present version is not rewritten");
    }

    [TestMethod]
    public void Parse_MissingNestedElementsAndAttributes_YieldDefaults()
    {
        var doc = RouteXmlCodec.Parse("<RoutingList><Substation><Subtask><Unit><Device /></Unit></Subtask></Substation></RoutingList>");
        Assert.AreEqual(1, doc.Substations.Count);
        var sub = doc.Substations[0];
        Assert.AreEqual("", sub.Name); Assert.AreEqual("", sub.Date); Assert.AreEqual("", sub.Status);
        Assert.AreEqual(1, sub.Subtasks.Count);
        Assert.AreEqual("", sub.Subtasks[0].Name);
        Assert.AreEqual(1, sub.Subtasks[0].Units.Count);
        Assert.AreEqual("", sub.Subtasks[0].Units[0].Name);
        var dev = sub.Subtasks[0].Units[0].Devices[0];
        Assert.AreEqual("", dev.Name); Assert.AreEqual("", dev.DeviceId); Assert.AreEqual("", dev.Measurepoint);
        Assert.AreEqual("", dev.MeasurementPart); Assert.AreEqual("", dev.NormalImage); Assert.AreEqual("", dev.AbnormalImage);
        Assert.AreEqual(0, dev.RowNumber);
    }

    [TestMethod]
    public void Parse_RowNumber_InvariantIntParsing_InvalidOrMissingBecomesZero()
    {
        string xml = "<RoutingList><Substation><Subtask><Unit>"
            + "<Device name=\"n7\" RowNumber=\"7\" />"
            + "<Device name=\"n0\" RowNumber=\"0\" />"
            + "<Device name=\"neg\" RowNumber=\"-3\" />"
            + "<Device name=\"abc\" RowNumber=\"abc\" />"
            + "<Device name=\"empty\" RowNumber=\"\" />"
            + "<Device name=\"missing\" />"
            + "<Device name=\"overflow\" RowNumber=\"2147483648\" />"
            + "<Device name=\"pad\" RowNumber=\"07\" />"
            + "<Device name=\"decimal\" RowNumber=\"3.5\" />"
            + "</Unit></Subtask></Substation></RoutingList>";
        var devices = RouteXmlCodec.Parse(xml).Substations[0].Subtasks[0].Units[0].Devices;
        int[] expected = { 7, 0, -3, 0, 0, 0, 0, 7, 0 };
        CollectionAssert.AreEqual(expected, devices.Select(d => d.RowNumber).ToArray());
    }

    [TestMethod]
    public void Parse_AttributeNames_ExactFirstThenCaseInsensitiveFallback()
    {
        const string xml = "<RoutingList VERSION=\"9\" SOURCEXLS=\"x.xls\">"
            + "<Substation NAME=\"站\" DATE=\"d\" Status=\"s\">"
            + "<Subtask NAME=\"任务\"><Unit NAME=\"单元\">"
            + "<Device NAME=\"dev\" MEASUREPOINT=\"mp\" measurementpart=\"h\" NormalImage=\"n.jpg\" ABNORMALIMAGE=\"a.jpg\" rownumber=\"12\" />"
            + "<Device name=\"exact\" NAME=\"other\" />"
            + "</Unit></Subtask></Substation></RoutingList>";
        var doc = RouteXmlCodec.Parse(xml);
        Assert.AreEqual("9", doc.Version);
        Assert.AreEqual("x.xls", doc.SourceXls);
        var sub = doc.Substations[0];
        Assert.AreEqual("站", sub.Name); Assert.AreEqual("d", sub.Date); Assert.AreEqual("s", sub.Status);
        Assert.AreEqual("任务", sub.Subtasks[0].Name);
        Assert.AreEqual("单元", sub.Subtasks[0].Units[0].Name);
        var devices = sub.Subtasks[0].Units[0].Devices;
        Assert.AreEqual("dev", devices[0].Name);
        Assert.AreEqual("mp", devices[0].Measurepoint);
        Assert.AreEqual("h", devices[0].MeasurementPart);
        Assert.AreEqual("n.jpg", devices[0].NormalImage);
        Assert.AreEqual("a.jpg", devices[0].AbnormalImage);
        Assert.AreEqual(12, devices[0].RowNumber);
        Assert.AreEqual("exact", devices[1].Name, "exact-case attribute must win over a differently-cased duplicate");
    }

    [TestMethod]
    public void Parse_UnknownElementsAndAttributesIgnored_XsiDeclarationsAccepted()
    {
        const string xml = "<RoutingList version=\"1\" sourcexls=\"x.xls\" future=\"yes\">"
            + "<Substation name=\"S\" date=\"D\" status=\"St\" unknown=\"u\">"
            + "<Mystery><Device name=\"ghost\" /></Mystery>"
            + "<Subtask name=\"T\" extra=\"e\"><Bogus /><Unit name=\"U\" z=\"z\"><Device name=\"Dev\" DeviceId=\"LEG\" Future=\"f\" /></Unit></Subtask>"
            + "</Substation></RoutingList>";
        var doc = RouteXmlCodec.Parse(xml);
        Assert.AreEqual(1, doc.Substations.Count);
        Assert.AreEqual(1, doc.Substations[0].Subtasks.Count);
        Assert.AreEqual(1, doc.Substations[0].Subtasks[0].Units.Count);
        var devices = doc.Substations[0].Subtasks[0].Units[0].Devices;
        Assert.AreEqual(1, devices.Count);
        Assert.AreEqual("Dev", devices[0].Name);
        Assert.AreEqual("LEG", devices[0].DeviceId);
        Assert.AreEqual(0, devices[0].RowNumber);

        string withXsi = "<RoutingList xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:noNamespaceSchemaLocation=\"routing.xsd\" version=\"1\" sourcexls=\"x.xls\"><Substation name=\"S\"><Subtask name=\"T\"><Unit name=\"U\"><Device name=\"D\" RowNumber=\"9\" /></Unit></Subtask></Substation></RoutingList>";
        var xdoc = RouteXmlCodec.Parse(withXsi);
        Assert.AreEqual(1, xdoc.Substations.Count);
        Assert.AreEqual("D", xdoc.Substations[0].Subtasks[0].Units[0].Devices[0].Name);
        Assert.AreEqual(9, xdoc.Substations[0].Subtasks[0].Units[0].Devices[0].RowNumber);
    }

    [TestMethod]
    public void Parse_SyntacticallyMalformedOrWrongRoot_ThrowsRouteXmlFormatException()
    {
        string[] bad =
        {
            "", "   ", "not xml", "<RoutingList>", "<RoutingList><Substation></RoutingList>",
            "<Other />", "<routinglist version=\"1\" />", "<RoutingList><Substation></RoutingList></Root>",
            "<RoutingList><Substation name=\"x\" /></RoutingList><RoutingList />",
        };
        foreach (string xml in bad)
        {
            try
            {
                RouteXmlCodec.Parse(xml);
                Assert.Fail("Expected RouteXmlFormatException for: " + xml);
            }
            catch (RouteXmlFormatException)
            {
            }
        }
        Expect<ArgumentNullException>(() => RouteXmlCodec.Parse(null!));
    }

    [TestMethod]
    public void Parse_PrefixedRootWithLocalNameRoutingList_IsAccepted()
    {
        const string xml = "<x:RoutingList xmlns:x=\"urn:test\"><x:Substation name=\"S\"><x:Subtask name=\"T\"><x:Unit name=\"U\"><x:Device name=\"D\" RowNumber=\"4\" /></x:Unit></x:Subtask></x:Substation></x:RoutingList>";
        var doc = RouteXmlCodec.Parse(xml);
        Assert.AreEqual("1", doc.Version);
        Assert.AreEqual(1, doc.Substations.Count);
        Assert.AreEqual("D", doc.Substations[0].Subtasks[0].Units[0].Devices[0].Name);
        Assert.AreEqual(4, doc.Substations[0].Subtasks[0].Units[0].Devices[0].RowNumber);
    }

    [TestMethod]
    public void SaveAndLoad_WriteUtf8NoBomLf_OverwriteExisting_AndPropagateIoErrors()
    {
        using var tmp = TempDirectory.Create("xml-roundtrip");
        var doc = SampleDocument();
        string path = tmp.Combine("route.xml");
        string serialized = RouteXmlCodec.Serialize(doc);
        byte[] expected = new UTF8Encoding(false).GetBytes(serialized);
        RouteXmlCodec.Save(doc, path);
        byte[] actual = File.ReadAllBytes(path);
        Assert.IsFalse(actual.Length >= 3 && actual[0] == 0xEF && actual[1] == 0xBB && actual[2] == 0xBF, "Save must not write a BOM");
        CollectionAssert.AreEqual(expected, actual, "file bytes are UTF-8 encoding of Serialize output");
        Assert.IsFalse(Array.IndexOf(actual, (byte)'\r') >= 0, "file must use LF line endings");
        var loaded = RouteXmlCodec.Load(path);
        Assert.AreEqual(doc.SourceXls, loaded.SourceXls);
        Assert.AreEqual(doc.Substations[0].Subtasks[0].Units[0].Devices[0].Name, loaded.Substations[0].Subtasks[0].Units[0].Devices[0].Name);

        File.WriteAllText(path, new string('x', expected.Length + 1000), new UTF8Encoding(false));
        RouteXmlCodec.Save(doc, path);
        CollectionAssert.AreEqual(expected, File.ReadAllBytes(path), "Save overwrites and truncates an existing longer file");

        Expect<IOException>(() => RouteXmlCodec.Load(tmp.Combine("missing.xml")));
    }
}
