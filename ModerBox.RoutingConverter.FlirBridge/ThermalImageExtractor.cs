using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ModerBox.RoutingConverter.FlirBridge;

/// <summary>只通过公开反射 API 从 FLIR ThermalImageFile 提取快照数据。</summary>
internal static class ThermalImageExtractor
{
    public static SnapshotData Extract(Type thermalImageFileType, string imagePath)
    {
        if (thermalImageFileType == null) throw new ArgumentNullException("thermalImageFileType");
        ConstructorInfo ctor = thermalImageFileType.GetConstructor(new[] { typeof(string) });
        if (ctor == null) throw new MissingMethodException(thermalImageFileType.FullName, ".ctor(string)");
        object image;
        try
        {
            image = ctor.Invoke(new object[] { imagePath });
        }
        catch (TargetInvocationException ex)
        {
            Exception inner = ex.InnerException ?? ex;
            throw new InvalidOperationException("ThermalImageFile(path) failed: " + inner.Message, inner);
        }
        if (image == null) throw new InvalidOperationException("ThermalImageFile(path) returned null.");
        try
        {
            return ExtractFromImage(image);
        }
        finally
        {
            try
            {
                IDisposable disposable = image as IDisposable;
                if (disposable != null) disposable.Dispose();
            }
            catch { }
        }
    }

    private static SnapshotData ExtractFromImage(object image)
    {
        SetCelsius(image);
        int width = ReflectionHelpers.GetInt(image, "Width");
        int height = ReflectionHelpers.GetInt(image, "Height");
        if (width <= 0 || height <= 0) throw new InvalidOperationException("Invalid thermal image size: " + width + "x" + height);

        var snapshot = new SnapshotData();
        snapshot.Width = width;
        snapshot.Height = height;
        snapshot.Temperatures = ReadTemperatures(image, width, height);
        snapshot.RawData = ReadRawData(image);
        snapshot.DateTaken = ReadDateTaken(image);

        object camera = ReflectionHelpers.GetPropertyValueOrNull(image, "CameraInformation");
        if (camera != null)
        {
            snapshot.CameraModel = ReflectionHelpers.GetStringOrEmpty(camera, "Model");
            snapshot.CameraSerialNumber = ReflectionHelpers.GetStringOrEmpty(camera, "SerialNumber");
        }

        object parameters = ReflectionHelpers.GetPropertyValueOrNull(image, "ThermalParameters");
        if (parameters == null) throw new InvalidOperationException("ThermalParameters is null.");
        snapshot.Emissivity = ReflectionHelpers.GetDouble(parameters, "Emissivity");
        snapshot.Distance = ReflectionHelpers.GetDouble(parameters, "Distance");
        snapshot.AtmosphericTemperature = ReflectionHelpers.GetDouble(parameters, "AtmosphericTemperature");
        snapshot.RelativeHumidity = ReflectionHelpers.GetDouble(parameters, "RelativeHumidity");
        snapshot.ReflectedTemperature = ReflectionHelpers.GetDouble(parameters, "ReflectedTemperature");

        object statistics = ReflectionHelpers.GetPropertyValueOrNull(image, "Statistics");
        if (statistics == null) throw new InvalidOperationException("Statistics is null.");
        snapshot.MaxTemperature = ReadStatisticValue(statistics, "Max");
        snapshot.MinTemperature = ReadStatisticValue(statistics, "Min");

        snapshot.VisualJpeg = ReadVisualJpeg(image);
        return snapshot;
    }

    private static void SetCelsius(object image)
    {
        Type type = image.GetType();
        PropertyInfo property = ReflectionHelpers.FindProperty(type, "TemperatureUnit");
        if (property == null || !property.CanWrite) throw new MissingMemberException(type.FullName, "TemperatureUnit (writable)");
        Type enumType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        object celsius = null;
        if (enumType.IsEnum)
        {
            foreach (string name in Enum.GetNames(enumType))
            {
                if (string.Equals(name, "Celsius", StringComparison.OrdinalIgnoreCase))
                {
                    celsius = Enum.Parse(enumType, name, true);
                    break;
                }
            }
        }
        if (celsius == null)
        {
            FieldInfo field = enumType.GetField("Celsius", BindingFlags.Public | BindingFlags.Static);
            if (field != null) celsius = field.GetValue(null);
        }
        if (celsius == null)
        {
            PropertyInfo staticProperty = enumType.GetProperty("Celsius", BindingFlags.Public | BindingFlags.Static);
            if (staticProperty != null) celsius = staticProperty.GetValue(null, null);
        }
        if (celsius == null) throw new InvalidOperationException("Cannot resolve TemperatureUnit.Celsius on " + enumType.FullName);
        try { property.SetValue(image, celsius, null); }
        catch (TargetInvocationException ex)
        {
            Exception inner = ex.InnerException ?? ex;
            throw new InvalidOperationException("Setting TemperatureUnit=Celsius failed: " + inner.Message, inner);
        }
    }

    private static float[] ReadTemperatures(object image, int width, int height)
    {
        Type type = image.GetType();
        var candidates = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => string.Equals(m.Name, "GetValues", StringComparison.OrdinalIgnoreCase))
            .ToList();
        MethodInfo method = candidates.FirstOrDefault(m =>
        {
            ParameterInfo[] ps = m.GetParameters();
            return ps.Length == 4 && ps.All(p => p.ParameterType == typeof(int));
        });
        object result = null;
        if (method != null)
        {
            result = Invoke(image, method, new object[] { 0, 0, width, height }, "GetValues(0,0,width,height)");
        }
        else
        {
            // Real FLIR SDKs expose both GetValues(Point[]) and GetValues(Rectangle). Prefer
            // the rectangle overload: it requests every pixel directly and returns a flat row-major
            // double[]; reflection metadata order is not guaranteed, and Point[] is not a rectangle.
            method = candidates.FirstOrDefault(m =>
            {
                ParameterInfo[] ps = m.GetParameters();
                return ps.Length == 1 && ps[0].ParameterType == typeof(Rectangle);
            }) ?? candidates.FirstOrDefault(m => m.GetParameters().Length == 1);
            if (method == null) throw new MissingMethodException(type.FullName, "GetValues(Rectangle)/GetValues(int,int,int,int)");
            Type parameterType = method.GetParameters()[0].ParameterType;
            object rectangle = CreateRectangle(parameterType, width, height);
            result = Invoke(image, method, new object[] { rectangle }, "GetValues(Rectangle)");
        }
        return ConvertTemperatures(result, width, height);
    }

    private static object Invoke(object target, MethodInfo method, object[] args, string displayName)
    {
        try { return method.Invoke(target, args); }
        catch (TargetInvocationException ex)
        {
            Exception inner = ex.InnerException ?? ex;
            throw new InvalidOperationException(displayName + " failed: " + inner.Message, inner);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(displayName + " failed: " + ex.Message, ex);
        }
    }

    private static object CreateRectangle(Type rectangleType, int width, int height)
    {
        if (rectangleType == typeof(Rectangle)) return new Rectangle(0, 0, width, height);
        ConstructorInfo ctor = rectangleType.GetConstructor(new[] { typeof(int), typeof(int), typeof(int), typeof(int) });
        if (ctor == null) throw new NotSupportedException("Unsupported GetValues parameter type: " + rectangleType.FullName);
        return ctor.Invoke(new object[] { 0, 0, width, height });
    }

    private static float[] ConvertTemperatures(object result, int width, int height)
    {
        if (result == null) throw new InvalidOperationException("GetValues returned null.");
        long expectedLong = (long)width * height;
        if (expectedLong > int.MaxValue) throw new InvalidOperationException("Image is too large.");
        int expected = (int)expectedLong;
        var temperatures = new float[expected];
        Array array = result as Array;
        if (array != null)
        {
            if (array.Rank == 1)
            {
                if (array.Length != expected) throw new InvalidOperationException("GetValues returned " + array.Length + " temperatures, expected " + expected + ".");
                for (int i = 0; i < expected; i++) temperatures[i] = Convert.ToSingle(array.GetValue(i), CultureInfo.InvariantCulture);
                return temperatures;
            }
            if (array.Rank == 2)
            {
                int rows = array.GetLength(0);
                int columns = array.GetLength(1);
                if (rows == height && columns == width)
                {
                    for (int y = 0; y < height; y++)
                        for (int x = 0; x < width; x++)
                            temperatures[y * width + x] = Convert.ToSingle(array.GetValue(y, x), CultureInfo.InvariantCulture);
                    return temperatures;
                }
                if (rows == width && columns == height)
                {
                    for (int y = 0; y < height; y++)
                        for (int x = 0; x < width; x++)
                            temperatures[y * width + x] = Convert.ToSingle(array.GetValue(x, y), CultureInfo.InvariantCulture);
                    return temperatures;
                }
                throw new InvalidOperationException("GetValues returned a " + rows + "x" + columns + " array, expected " + height + "x" + width + ".");
            }
            throw new NotSupportedException("GetValues returned an unsupported array rank: " + array.Rank);
        }
        IEnumerable enumerable = result as IEnumerable;
        if (enumerable == null) throw new InvalidOperationException("GetValues returned unsupported type: " + result.GetType().FullName);
        int index = 0;
        foreach (object value in enumerable)
        {
            if (index >= expected) throw new InvalidOperationException("GetValues returned more than " + expected + " temperatures.");
            temperatures[index++] = Convert.ToSingle(value, CultureInfo.InvariantCulture);
        }
        if (index != expected) throw new InvalidOperationException("GetValues returned " + index + " temperatures, expected " + expected + ".");
        return temperatures;
    }

    private static byte[] ReadRawData(object image)
    {
        object raw = ReflectionHelpers.InvokeNoArg(image, "GetData");
        byte[] bytes = raw as byte[];
        if (raw != null && bytes == null) throw new InvalidOperationException("GetData() returned unsupported type: " + raw.GetType().FullName);
        if (bytes == null) return new byte[0];
        byte[] copy = new byte[bytes.Length];
        Buffer.BlockCopy(bytes, 0, copy, 0, bytes.Length);
        return copy;
    }

    private static DateTime ReadDateTaken(object image)
    {
        object value = ReflectionHelpers.GetPropertyValueOrNull(image, "DateTaken");
        if (value == null) return DateTime.MinValue;
        if (value is DateTime) return (DateTime)value;
        try
        {
            return Convert.ToDateTime(value, CultureInfo.InvariantCulture);
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    private static double ReadStatisticValue(object statistics, string name)
    {
        object value = ReflectionHelpers.GetPropertyValueOrNull(statistics, name);
        if (value == null) return 0d;
        object inner = ReflectionHelpers.GetPropertyValueOrNull(value, "Value");
        if (inner == null)
        {
            Type valueType = value.GetType();
            if (valueType.IsPrimitive) return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return 0d;
        }
        return Convert.ToDouble(inner, CultureInfo.InvariantCulture);
    }

    private static byte[] ReadVisualJpeg(object image)
    {
        object fusion = ReflectionHelpers.GetPropertyValueOrNull(image, "Fusion");
        if (fusion == null) return null;
        object visual = ReflectionHelpers.GetPropertyValueOrNull(fusion, "VisualImage");
        if (visual == null) return null;
        byte[] raw = visual as byte[];
        if (raw != null)
        {
            if (raw.Length == 0) return null;
            byte[] copy = new byte[raw.Length];
            Buffer.BlockCopy(raw, 0, copy, 0, raw.Length);
            return copy;
        }
        Image bitmap = visual as Image;
        if (bitmap == null) throw new NotSupportedException("Unsupported Fusion.VisualImage type: " + visual.GetType().FullName);
        return EncodeJpeg(bitmap, 95L);
    }

    private static byte[] EncodeJpeg(Image image, long quality)
    {
        ImageCodecInfo codec = null;
        foreach (ImageCodecInfo candidate in ImageCodecInfo.GetImageEncoders())
        {
            if (candidate.FormatID == ImageFormat.Jpeg.Guid)
            {
                codec = candidate;
                break;
            }
        }
        if (codec == null) throw new InvalidOperationException("No JPEG encoder is available.");
        using (var stream = new MemoryStream())
        using (var parameters = new EncoderParameters(1))
        {
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            image.Save(stream, codec, parameters);
            return stream.ToArray();
        }
    }
}
