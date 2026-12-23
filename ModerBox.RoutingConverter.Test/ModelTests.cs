using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.RoutingConverter;

namespace ModerBox.RoutingConverter.Test;

[TestClass]
[TestCategory("Models")]
public sealed class ModelTests
{
    [TestMethod]
    public void ConversionLogEntry_PropertiesAndToString_UseDocumentedFormat()
    {
        var ts = new DateTime(2026, 12, 23, 17, 1, 2, 345);
        var info = new ConversionLogEntry(ts, ConversionLogLevel.Info, "开始处理");
        Assert.AreEqual(ts, info.Timestamp);
        Assert.AreEqual(ConversionLogLevel.Info, info.Level);
        Assert.AreEqual("开始处理", info.Message);
        Assert.AreEqual("[2026-12-23 17:01:02] Info: 开始处理", info.ToString());

        var warning = new ConversionLogEntry(ts, ConversionLogLevel.Warning, "警告");
        Assert.AreEqual("[2026-12-23 17:01:02] Warning: 警告", warning.ToString());
        var error = new ConversionLogEntry(ts, ConversionLogLevel.Error, "错误");
        Assert.AreEqual("[2026-12-23 17:01:02] Error: 错误", error.ToString());
    }

    [TestMethod]
    public void ThermalImageReadException_ConstructorsPreserveMessageAndInner()
    {
        var inner = new InvalidOperationException("inner");
        var simple = new ThermalImageReadException("message");
        Assert.AreEqual("message", simple.Message);
        Assert.IsNull(simple.InnerException);
        var wrapped = new ThermalImageReadException("outer", inner);
        Assert.AreEqual("outer", wrapped.Message);
        Assert.AreSame(inner, wrapped.InnerException);
        Assert.IsInstanceOfType(simple, typeof(Exception));
    }

    [TestMethod]
    public void ThermalImageSnapshot_DefaultsAreEmptyNonNullArraysAndEmptyStrings()
    {
        var s = new ThermalImageSnapshot();
        Assert.AreEqual(0, s.Width);
        Assert.AreEqual(0, s.Height);
        Assert.IsNotNull(s.Temperatures);
        Assert.AreEqual(0, s.Temperatures.Length);
        Assert.AreEqual(default(DateTime), s.DateTaken);
        Assert.AreEqual("", s.CameraModel);
        Assert.AreEqual("", s.CameraSerialNumber);
        Assert.AreEqual(0.0, s.Emissivity);
        Assert.AreEqual(0.0, s.Distance);
        Assert.AreEqual(0.0, s.AtmosphericTemperature);
        Assert.AreEqual(0.0, s.RelativeHumidity);
        Assert.AreEqual(0.0, s.ReflectedTemperature);
        Assert.AreEqual(0.0, s.MaxTemperature);
        Assert.AreEqual(0.0, s.MinTemperature);
        Assert.IsNull(s.VisualJpeg);
        Assert.IsNotNull(s.RawData);
        Assert.AreEqual(0, s.RawData.Length);
    }

    [TestMethod]
    public void RoutingPlanRow_DefaultsAndNamedPropertiesMapToThe29Columns()
    {
        Assert.AreEqual(29, RoutingPlanRow.ColumnCount);
        var row = new RoutingPlanRow();
        Assert.AreEqual(29, row.Values.Length);
        for (int i = 0; i < 29; i++) Assert.AreEqual("", row[i], $"default column {i}");
        Assert.AreEqual(0, row.RowNumber);

        row.No = "A";
        row.UnitName = "B";
        row.DeviceName = "C";
        row.DeviceId = "D";
        row.VoltageLevel = "E";
        row.SubtaskName = "F";
        row.PositionOfTheImage = "G";
        row.MeasurementPointId = "H";
        row.StandardImage = "I";
        row.MeasurementPart = "J";
        row.NormalInspectionImageName = "K";
        row.AbnormalImageName = "N";
        row.Result = "X";
        row.NormalInspectionImageDataFile = "Y";
        row.AbnormalImageDataFile = "AB";
        row.Guid = "AC";
        int[] idx = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 13, 23, 24, 27, 28 };
        string[] expected = { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "N", "X", "Y", "AB", "AC" };
        for (int i = 0; i < idx.Length; i++) Assert.AreEqual(expected[i], row[idx[i]], "property at column index " + idx[i]);
        for (int i = 0; i < 29; i++)
        {
            int mapped = Array.IndexOf(idx, i);
            if (mapped < 0) Assert.AreEqual("", row[i], "unmapped pass-through column " + i);
        }
    }

    [TestMethod]
    public void RoutingPlanRow_IndexerOutOfRangeThrows_AndNullWriteStoresEmpty()
    {
        var row = new RoutingPlanRow();
        foreach (int bad in new[] { -1, 29, int.MinValue, int.MaxValue })
        {
            try { _ = row[bad]; Assert.Fail("Expected ArgumentOutOfRangeException for get " + bad); }
            catch (ArgumentOutOfRangeException) { }
            try { row[bad] = "x"; Assert.Fail("Expected ArgumentOutOfRangeException for set " + bad); }
            catch (ArgumentOutOfRangeException) { }
        }
        row[0] = null!;
        Assert.AreEqual("", row[0]);
        Assert.AreEqual("", row.Values[0]);
        row[28] = "GUID";
        Assert.AreEqual("GUID", row.Guid);
    }

    [TestMethod]
    public void RoutingPlanRow_CloneCopiesAll29ColumnsAndRowNumberIndependently()
    {
        var row = new RoutingPlanRow { RowNumber = 17 };
        for (int i = 0; i < 29; i++) row[i] = "v" + i;
        RoutingPlanRow copy = row.Clone();
        Assert.AreNotSame(row, copy);
        Assert.AreEqual(17, copy.RowNumber);
        CollectionAssert.AreEqual(row.Values, copy.Values);
        Assert.IsFalse(ReferenceEquals(row.Values, copy.Values), "clone must not share the underlying array");

        copy.RowNumber = 99;
        copy[2] = "changed-copy";
        copy[28] = "changed-guid";
        Assert.AreEqual(17, row.RowNumber);
        Assert.AreEqual("v2", row[2]);
        Assert.AreEqual("v28", row[28]);

        row[3] = "changed-original";
        Assert.AreEqual("v3", copy[3]);
    }
}
