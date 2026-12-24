# ModerBox.Flir

独立、可复用的 FLIR 辐射 JPEG 读取与测温库（.NET 10）。不依赖 `ModerBox.Thermal`、GUI、OCR 或外部服务；只处理 FLIR 图片解析，不包含台账 Excel 业务。

## 能力

- 解析 JPEG `APP1` 中带 `FLIR\0` 前缀的全部段并拼接 FFF，读取 FFF 目录、CameraInfo、MeasurementInfo、RawData 等记录。
- 解码 FLIR 原始热图：16 位灰度 PNG（非隔行，支持 0–4 行过滤，按 FLIR 约定交换高低字节）、未压缩 16 位灰度 TIFF、裸 u16。
- `raw2temp` 辐射换算（发射率、物距、反射/大气/窗口温度、窗口透过率、相对湿度、Planck 常量与大气系数）。
- 解析两类 `0x21 MeasurementInfo`：
  - 第一代/ExifTool 布局（逐条 recordLength；Spot `[X,Y]`、Area `[X,Y,W,H]`、Ellipse/Line 等也可枚举）；
  - FLIR T660/AX8 实测的紧凑布局（56 字节 Spot、60 字节 Area，几何在偏移 48）以及 T660 的 84 字节详细区域块（Ar1/Ar2/…）。
- 从原始热图生成读数：Spot 像素温、Area 矩形内最高温（对应屏显“最高 / Max”）、整幅最高温兜底。
- 只读元数据补充：`FlirThermalImage.RawFffData`（APP1 FLIR 段拼接重建的原始 FFF）、`FlirThermalImage.DateTaken`（EXIF 拍摄时间，缺失为 null）、`FlirCameraInfo.SerialNumber`（CameraInfo 的序列号）；`RawFffData` 是重建 FFF，不保证等于某版本 SDK `GetData()` 的内存表示。


## 快速使用

```csharp
using ModerBox.Flir;

// 1) 一步取读数（失败不抛异常，返回 Success=false + ErrorMessage）
FlirTemperatureReading reading = FlirThermalImage.TryReadTemperature(imagePath);
if (reading.Success) {
    Console.WriteLine($"{reading.TemperatureCelsius:F2} °C / {reading.Source}");
}

// 2) 需要原始热图/相机信息/测量条目时先 Load
FlirThermalImage image = FlirThermalImage.Load(imagePath);
Console.WriteLine($"{image.Width}x{image.Height}, {image.CameraInfo.CameraModel}, {image.Measurements.Count} 个测量工具");

foreach (var measurement in image.Measurements) {
    Console.WriteLine($"{measurement.Kind} [{string.Join(",", measurement.Parameters)}] label={measurement.Label}");
}

// 3) 显式取 Spot / Area 几何（坐标已映射到原始热图）
if (image.TryGetSpotPixel(out var spotX, out var spotY)) { /* 取原始值：image.RawValues[spotY * image.Width + spotX] */ }
if (image.TryGetAreaRectangle(out var x, out var y, out var width, out var height)) { /* 区域矩形 */ }

// 4) 只要原始值换算（不依赖 JPEG）：
if (FlirTemperatureConverter.TryConvertToCelsius(rawValue, image.CameraInfo, out var celsius)) { /* ... */ }
```

`ResolveReading()` 的取值顺序（结果保留两位小数、AwayFromZero）：

1. 第一个坐标可用的 `Spot` → 该像素温度，`FlirTemperatureSource.Spot`；坐标在嵌入图尺寸内时按比例映射到原始热图。
2. 否则第一个可用 `Area` → 矩形内全部像素换算后的最高温度，`FlirTemperatureSource.AreaMaximum`。多个区域按元数据顺序取第一个（与 T660 屏显左上角第一条 Ar1 对应），不是所有区域的最高值。
3. 否则整幅原始热图最大温度，`FlirTemperatureSource.ImageMaximum`（尽力而为的兜底）。

`RawValues` 已按 FLIR 语义校正为相机原始 `ushort`；`Measurements` 保留 `RawType`、`Kind`、`Parameters`、`Label`。`FlirTemperatureReading` / `FlirTemperatureSource` 是 FLIR 自己的模型，不依赖 Thermal 台账类型。

## 在 ModerBox 中

- `ModerBox.Thermal` 引用本库；`ThermalWorkflowService.ReadFlirTemperature` 把 `FlirTemperatureReading` 映射为 `ThermalReading`（来源新增 `AreaMaximum`）。
- `ModerBox.Cli thermal probe --image <path> --json` 可查看实际解析结果：`measurementCount/hasSpot/spotX/spotY/hasArea/areaX/areaY/areaWidth/areaHeight/temperature/source/error`。
- GUI“红外测温台账”和批量转换共用上述读数。

## 验证摘要（2026-12-23）

在用户提供的 FLIR 资料上实测（Flir T660，640×480/480×640 PNG，部分文件位置含中文与 `±`；先用 ASCII 临时副本测试）：

| 样本 | 元数据 | 库结果 | 相机屏显 |
|---|---|---|---|
| FLIR0023.jpg | 60 B Area `[212,164,214,150]` | 12.0962°C → 12.1，`AreaMaximum` | 12.2°C（最高） |
| FLIR4640.jpg | 56 B Spot `[305,247]` | -0.46°C，`Spot` | -0.4°C |
| FLIR12377.jpg | 136 B 详细 Area，Ar1 `[237,38,166,216]` | 17.39°C，`AreaMaximum` | Ar1 Max 17.4°C |
| 2 区域样张（220 B） | Ar1 `[300,173,75,72]` | 18.3°C，`AreaMaximum` | Ar1 Max 18.3°C |
| 3 区域样张（304 B） | Ar1 `[340,429,81,90]` | 15.23°C，`AreaMaximum` | Ar1 Max 15.2°C |
| 公开 ax8.jpg（FLIR AX8） | 60 B Area `[1,1,78,58]` | 25.47°C，`AreaMaximum` | Max 25.5°C |

FLIR0023 的整幅最高温是 14.92°C（在右侧未限定区域），按旧的“整幅最大”会高 2.8°C；正确做法是读取 0x21 中 Area 的矩形。区域最高点 (370,283) 与屏显十字准心一致。计算值与屏显仍可能有约 0.1°C 的差别（辐射换算/显示舍入/内部校准），本库返回计算值，不承诺逐字复制屏显。

代表性语料扫描：从 143 个含 FLIR 文件的资料目录各取第一张（共 143 张，全部 FLIR T660），`Load` + `ResolveReading` 成功 143/143、0 错误；来源为 `AreaMaximum` 123、`Spot` 17、`ImageMaximum` 3，其中 121 张单 Area、1 张 2 区域、1 张 3 区域、3 张无 0x21 记录。未对 6540 张全量文件逐张完成解码（OneDrive I/O 过慢），其余样张的兼容性需后续在本地缓存盘上复核。

`ModerBox.Flir.Test` 合并时为 16 项 MSTest（PNG 五种行过滤、TIFF/裸值、APP1 多段拼接、CameraInfo 数值、旧布局 Spot/Area、T660 紧凑 Spot/Area、T660 详细多区域、无效区域回退、坐标缩放兜底、raw2temp 回归）；RoutingConverter 合并后补充原始 FFF/序列号/EXIF 回归，现为 17 项。测试夹具为合成图片；T660 紧凑/详细记录模板按真实元数据字节构造，不携带第三方图片本体。

## 已知限制

- 仅支持 16 位灰度 PNG（非隔行）、未压缩 16 位灰度 TIFF、裸 u16；其它格式明确失败。
- 未识别的 0x21 变体不会报错，而是测量工具为空并退回 `ImageMaximum`；新机型请先用 `probe` 检查 `measurementCount/source`。
- 多区域只取第一个可用 Area 的最高温；Min/Average 等统计值、椭圆/线段/差温等工具不参与温度计算。
- `ImageMaximum` 是无测量信息时的兜底，不等同于相机屏显；无屏显的光学照片（例如本语料中的 FLIR12250）仍会返回该兜底值，批量使用时请检查 `source` 或改用 `TryReadTemperature` 后按业务决定是否接受 `ImageMaximum`。
- 没有 FLIR JPEG 写入/元数据编辑功能。

## 只读接口补充与复用（2026-12-24）

- 上述 17 项由 Lead 在 RoutingConverter 合并上游后补充 1 项；同机另用一张公开真实辐射 JPEG 验证 `RawFffData`、`SerialNumber`、`DateTaken`，未提交样例或 SDK DLL。真实样例验证不表示新增元数据字段已在所有相机型号/固件上验证。
- `ModerBox.RoutingConverter` 引用本库实现 `FlirManagedThermalImageReader`（`RawValues` → `FlirRadiometricModel.TryConvert` 得摄氏度数组）；其默认服务原生 SDK 优先，仅原生不可用/失败时回退本库。上游 `raw2temp` 与原生 SDK 内部测温不是逐位等价实现；Fusion 可见光输出不在本库只读范围。
- 评估、原始负载边界与测试证据见仓库 `Docs/cleanroom/65_upstream_flir_reuse.md`。
