using System;

namespace ModerBox.RoutingConverter.FlirBridge;

internal sealed class SnapshotData
{
    public int Width;
    public int Height;
    public DateTime DateTaken;
    public string CameraModel = string.Empty;
    public string CameraSerialNumber = string.Empty;
    public double Emissivity;
    public double Distance;
    public double AtmosphericTemperature;
    public double RelativeHumidity;
    public double ReflectedTemperature;
    public double MaxTemperature;
    public double MinTemperature;
    public float[] Temperatures = new float[0];
    public byte[] VisualJpeg;
    public byte[] RawData = new byte[0];
}
