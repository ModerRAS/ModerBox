namespace ModerBox.Flir;

/// <summary>
/// 一张 FLIR 辐射 JPEG 的测温解析结果：原始热图矩阵 + CameraInfo + MeasurementInfo。
/// 不依赖 OCR；温度来自 RawData 的 16 位原始值按 Planck 校准换算。
/// </summary>
public sealed class FlirThermalImage {
    public const ushort RawDataType = 0x01;
    public const ushort EmbeddedImageType = 0x0E;
    public const ushort CameraInfoType = 0x20;
    public const ushort MeasurementInfoType = 0x21;

    public int Width { get; }
    public int Height { get; }
    /// <summary>已按 FLIR 相机语义校正字节序后的 16 位原始传感器值（行优先）。</summary>
    public ushort[] RawValues { get; }
    public FlirCameraInfo CameraInfo { get; }
    public IReadOnlyList<FlirMeasurement> Measurements { get; }
    public int? EmbeddedWidth { get; }
    public int? EmbeddedHeight { get; }
    /// <summary>从 JPEG APP1 的 FLIR 段拼接出的原始 FFF 字节（保持源文件字节序与段头剥离后的原样内容）。</summary>
    public byte[] RawFffData { get; }
    /// <summary>图像 EXIF 记录的拍摄时间；缺失或格式不支持时为 null。</summary>
    public DateTime? DateTaken { get; }

    private readonly FlirRadiometricModel? _model;

    private FlirThermalImage(int width, int height, ushort[] rawValues, FlirCameraInfo cameraInfo,
        IReadOnlyList<FlirMeasurement> measurements, int? embeddedWidth, int? embeddedHeight,
        byte[] rawFffData, DateTime? dateTaken) {
        Width = width; Height = height; RawValues = rawValues; CameraInfo = cameraInfo;
        Measurements = measurements; EmbeddedWidth = embeddedWidth; EmbeddedHeight = embeddedHeight;
        RawFffData = rawFffData; DateTaken = dateTaken;
        _model = FlirRadiometricModel.TryCreate(cameraInfo);
    }

    public static FlirThermalImage Load(string imagePath) {
        var frame = FlirFffReader.ReadFromFile(imagePath);

        var cameraRecord = frame.Records.FirstOrDefault(r => r.Type == CameraInfoType)
            ?? throw new FlirFormatException("FLIR 元数据缺少 CameraInfo 记录");
        var rawRecord = frame.Records.FirstOrDefault(r => r.Type == RawDataType)
            ?? throw new FlirFormatException("FLIR 元数据缺少 RawData 记录");

        var cameraInfo = FlirCameraInfo.Parse(cameraRecord.Data, frame.LittleEndian);
        var (width, height, rawValues) = ParseRawData(rawRecord.Data, frame.LittleEndian);

        var measurements = new List<FlirMeasurement>();
        foreach (var record in frame.Records.Where(r => r.Type == MeasurementInfoType)) {
            measurements.AddRange(ParseMeasurements(record.Data, frame.LittleEndian));
        }

        int? embeddedWidth = null; int? embeddedHeight = null;
        var embedded = frame.Records.FirstOrDefault(r => r.Type == EmbeddedImageType);
        if (embedded is not null && embedded.Data.Length >= 8) {
            var little = FlirBinary.DetectSubLittleEndian(embedded.Data, frame.LittleEndian);
            var w = FlirBinary.ReadU16(embedded.Data, 2, little);
            var h = FlirBinary.ReadU16(embedded.Data, 4, little);
            if (w > 0 && h > 0) { embeddedWidth = w; embeddedHeight = h; }
        }

        return new FlirThermalImage(width, height, rawValues, cameraInfo, measurements, embeddedWidth, embeddedHeight,
            frame.RawFffBytes, frame.DateTaken);
    }

    /// <summary>读取任意图片；失败不抛出，而是返回带 ErrorMessage 的 FLIR 读数。</summary>
    public static FlirTemperatureReading TryReadTemperature(string imagePath) {
        try {
            return Load(imagePath).ResolveReading();
        } catch (Exception ex) {
            return FlirTemperatureReading.Failed(ex.Message);
        }
    }

    /// <summary>
    /// 生成与旧界面左上角测温值最接近的读数（结果保留两位小数）：
    /// 1) 有 MeasurementInfo Spot 且坐标有效 → 取 Spot 像素（Spot）；
    /// 2) 否则有 MeasurementInfo Area 且矩形有效 → 取区域内的最高温度（AreaMaximum，对应屏显“最高/Max”）；
    /// 3) 都没有时退回整幅换算温度的最大值（ImageMaximum，尽力而为）。
    /// </summary>
    public FlirTemperatureReading ResolveReading() {
        if (_model is null) return FlirTemperatureReading.Failed("CameraInfo 缺少有效的普朗克常量");

        if (TryGetSpotPixel(out var spotX, out var spotY)) {
            var raw = RawValues[spotY * Width + spotX];
            if (_model.TryConvert(raw, out var spotTemperature) && double.IsFinite(spotTemperature)) {
                return new FlirTemperatureReading(true, Math.Round(spotTemperature, 2, MidpointRounding.AwayFromZero), FlirTemperatureSource.Spot);
            }
        }

        if (TryGetAreaRectangle(out var areaX, out var areaY, out var areaWidth, out var areaHeight)) {
            var areaMax = double.NegativeInfinity;
            for (var y = areaY; y < areaY + areaHeight; y++) {
                var row = y * Width;
                for (var x = areaX; x < areaX + areaWidth; x++) {
                    if (_model.TryConvert(RawValues[row + x], out var celsius) && double.IsFinite(celsius) && celsius > areaMax) {
                        areaMax = celsius;
                    }
                }
            }
            if (double.IsFinite(areaMax)) {
                return new FlirTemperatureReading(true, Math.Round(areaMax, 2, MidpointRounding.AwayFromZero), FlirTemperatureSource.AreaMaximum);
            }
        }

        var max = double.NegativeInfinity;
        foreach (var raw in RawValues) {
            if (_model.TryConvert(raw, out var celsius) && double.IsFinite(celsius) && celsius > max) max = celsius;
        }

        if (double.IsFinite(max)) {
            return new FlirTemperatureReading(true, Math.Round(max, 2, MidpointRounding.AwayFromZero), FlirTemperatureSource.ImageMaximum);
        }

        return FlirTemperatureReading.Failed("无法从 FLIR 元数据计算出温度");
    }

    public bool TryGetSpotPixel(out int x, out int y) {
        foreach (var measurement in Measurements) {
            if (!measurement.TryGetSpot(out var sx, out var sy)) continue;

            if (sx < Width && sy < Height) { x = sx; y = sy; return true; }

            // 部分机型的 MeasInfo 坐标在可见光/显示图尺寸下，按比例映射到原始热图。
            if (EmbeddedWidth is int ew && EmbeddedHeight is int eh && ew > 0 && eh > 0 && sx < ew && sy < eh) {
                x = Math.Clamp((int)Math.Floor(sx * (double)Width / ew), 0, Width - 1);
                y = Math.Clamp((int)Math.Floor(sy * (double)Height / eh), 0, Height - 1);
                return true;
            }
        }
        x = 0; y = 0; return false;
    }

    /// <summary>获取第一个可用 Area 测量工具在原始热图坐标系中的矩形；必要时按嵌入图尺寸等比映射。</summary>
    public bool TryGetAreaRectangle(out int x, out int y, out int width, out int height) {
        foreach (var measurement in Measurements) {
            if (!measurement.TryGetArea(out var sx, out var sy, out var sw, out var sh)) continue;

            if ((long)sx + sw <= Width && (long)sy + sh <= Height) {
                x = sx; y = sy; width = sw; height = sh; return true;
            }

            if (EmbeddedWidth is int ew && EmbeddedHeight is int eh && ew > 0 && eh > 0 &&
                (long)sx + sw <= ew && (long)sy + sh <= eh) {
                var x0 = Math.Clamp((int)Math.Floor(sx * (double)Width / ew), 0, Width - 1);
                var y0 = Math.Clamp((int)Math.Floor(sy * (double)Height / eh), 0, Height - 1);
                var x1 = Math.Clamp((int)Math.Ceiling((sx + (double)sw) * Width / ew), x0 + 1, Width);
                var y1 = Math.Clamp((int)Math.Ceiling((sy + (double)sh) * Height / eh), y0 + 1, Height);
                if (x1 > x0 && y1 > y0) { x = x0; y = y0; width = x1 - x0; height = y1 - y0; return true; }
            }
        }
        x = 0; y = 0; width = 0; height = 0; return false;
    }

    private static (int Width, int Height, ushort[] Values) ParseRawData(byte[] data, bool fffLittleEndian) {
        if (data.Length < 0x20) throw new FlirFormatException("FLIR RawData 记录过短");
        var little = FlirBinary.DetectSubLittleEndian(data, fffLittleEndian);
        var width = (int)FlirBinary.ReadU16(data, 2, little);
        var height = (int)FlirBinary.ReadU16(data, 4, little);
        if (width <= 0 || height <= 0) throw new FlirFormatException($"FLIR RawData 尺寸非法: {width}x{height}");

        var payload = data.AsSpan(0x20);

        if (FlirPngDecoder.HasSignature(payload)) {
            var (pngWidth, pngHeight, samples) = FlirPngDecoder.DecodeGray16(payload.ToArray());
            if (pngWidth != width || pngHeight != height) {
                throw new FlirFormatException($"FLIR RawData 头尺寸 {width}x{height} 与 PNG 尺寸 {pngWidth}x{pngHeight} 不一致");
            }
            // FLIR 的 16 位 PNG 原始热图字节序与相机原始值相反，必须交换高低字节。
            for (var i = 0; i < samples.Length; i++) {
                samples[i] = (ushort)((samples[i] >> 8) | (samples[i] << 8));
            }
            return (pngWidth, pngHeight, samples);
        }

        if (FlirTiffDecoder.HasSignature(payload)) {
            var (tiffWidth, tiffHeight, samples) = FlirTiffDecoder.DecodeGray16(payload.ToArray());
            if (tiffWidth != width || tiffHeight != height) {
                throw new FlirFormatException($"FLIR RawData 头尺寸 {width}x{height} 与 TIFF 尺寸 {tiffWidth}x{tiffHeight} 不一致");
            }
            // TIFF 的 16 位值按 TIFF 自己的字节序解码后即为相机原始值，不再交换。
            return (tiffWidth, tiffHeight, samples);
        }

        var count = checked(width * height);
        if (payload.Length < count * 2) throw new FlirFormatException("FLIR RawData 裸热图数据长度不足");
        var values = new ushort[count];
        for (var i = 0; i < count; i++) values[i] = FlirBinary.ReadU16(payload, i * 2, little);
        return (width, height, values);
    }

    private static List<FlirMeasurement> ParseMeasurements(byte[] data, bool fffLittleEndian) {
        var list = new List<FlirMeasurement>();
        if (data.Length < 12) return list;

        var little = FlirBinary.DetectSubLittleEndian(data, fffLittleEndian);
        var pos = 12;
        while (pos + 2 <= data.Length) {
            var recordLength = (int)FlirBinary.ReadU16(data, pos, little);
            if (recordLength < 0x28 || pos + recordLength > data.Length) break;
            var coordLength = (int)FlirBinary.ReadU16(data, pos + 4, little);
            if (pos + 0x24 + coordLength > data.Length) break;

            var type = FlirBinary.ReadU16(data, pos + 0x0A, little);
            var parameterCount = coordLength / 2;
            var parameters = new ushort[parameterCount];
            for (var i = 0; i < parameterCount; i++) {
                parameters[i] = FlirBinary.ReadU16(data, pos + 0x24 + i * 2, little);
            }

            var label = new System.Text.StringBuilder();
            for (var i = pos + 0x24 + coordLength; i + 1 < pos + recordLength; i += 2) {
                var ch = FlirBinary.ReadU16(data, i, little);
                if (ch < 0x20 || ch > 0x7E) break;
                label.Append((char)ch);
            }

            list.Add(new FlirMeasurement { RawType = type, Parameters = parameters, Label = label.ToString() });
            pos += recordLength;
        }

        // FLIR T660 的紧凑格式（实测 56/60 字节）：12 字节头之后没有第一代 MeasInfo 的逐条 recordLength，
        // 几何数据固定在偏移 48：Spot=56 字节 [X,Y]；Area=60 字节 [X,Y,W,H]。
        if (list.Count == 0 && (data.Length == 56 || data.Length == 60) &&
            FlirBinary.ReadU16(data, 0, little) == 1 &&
            FlirBinary.ReadU16(data, 2, little) == 12 &&
            FlirBinary.ReadU16(data, 4, little) == 36) {
            var isArea = data.Length == 60;
            var parameters = new ushort[isArea ? 4 : 2];
            for (var i = 0; i < parameters.Length; i++) parameters[i] = FlirBinary.ReadU16(data, 48 + i * 2, little);
            list.Add(new FlirMeasurement {
                RawType = (ushort)(isArea ? FlirMeasurementKind.Area : FlirMeasurementKind.Spot),
                Parameters = parameters,
            });
        }

        return list;
    }
}
