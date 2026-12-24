# 旧项目 ITMPC-Public 功能与实现方式分析

> 调研对象：`ModerRAS/ITMPC-Public`（本地克隆提交 `59a20e6`，2024-05-13）。
> 目的：作为向 ModerBox 移植“红外测温图片 → 测温台账 Excel”能力的依据。

## 1. 一句话概括

ITMPC 是一个用 **Tauri 1（Rust 后端）+ Next.js（React 前端）** 写的 Windows 桌面小工具：把 FLIR 红外热像 JPG 与 PMS 导出的测温台账 Excel 对齐，批量复制/重命名照片、读取照片上的温度、补全/合并/比较/修补台账，并把结果写成固定列位的 `.xlsx`。它自己的核心价值不在 OCR，而在 **Excel 台账的列位约定、默认值/重算规则，以及按设备 ID/名称做匹配修补**。

## 2. 技术形态

| 层 | 技术 | 位置 | 说明 |
|---|---|---|---|
| 前端 | Next.js（pages 路由）+ React + Tailwind | `pages/`、`lib/`、`styles/` | 静态前端，通过 `@tauri-apps/api` 的 `invoke` 调 Rust；文件/目录选择走 Tauri dialog |
| 后端 | Tauri 1 + tokio | `src-tauri/src/main.rs`、`excel.rs`、`ocr.rs`、`data.rs` | 所有文件、Excel、OCR、持久化都在 Rust 里 |
| Excel 读 | Rust `calamine`（`open_workbook_auto`） | `excel.rs` `get_excel_lines` | 自动识别 xls/xlsx，逐 sheet、逐行读 |
| Excel 写 | Rust `rust_xlsxwriter` | `excel.rs` `write_to_excel` | 只写 `.xlsx`，不带表头 |
| OCR | `paddleocr` crate + 外置 `PaddleOCR_json.exe` | `ocr.rs` | 首次使用时从 GitHub release 下载 `PaddleOCR-json.v1.2.1.zip` 解压到本机应用数据目录 |
| 图像 | `image`、`kamadak-exif`、`colors_transform` | `ocr.rs` | EXIF 方向校正、HSL 二值化、裁剪左上角 145×100 |
| 持久化 | `directories` + 本地 `data.json` | `data.rs` | `%LOCALAPPDATA%\com.miaostay.itmpc\jsondata\data.json`，只追加不删除 |
| 其他 | `rnglib` 随机临时文件名、`tauri-plugin-log` | `main.rs` | |

前端页面和 Rust 命令是一一对应但不完全整洁的（见 §7 坑点）。

## 3. 核心数据模型：一行台账 = `ExcelData`

字段全部来自旧代码 `src-tauri/src/data.rs`，共 14 个。Excel 里的列是 **0 基列号**。

| 字段 | 含义 | 列 | 读取方式 / 缺省 |
|---|---|---|---|
| `id` | 序号 | 0 | 必须能读成浮点数，否则该行**整行跳过** |
| `interval_name` | 间隔/周期名称 | 1 | 文本 |
| `device_name` | 设备名称 | 2 | 文本；也被用来生成缺省的图片名 |
| `device_id` | 设备 ID | 3 | 文本；合并/修补/比较的主键 |
| `voltage_level` | 电压等级 | 4 | 文本；用于推导距离 |
| `detection_point_id` | 检测点编号 | 7 | 文本 |
| `measurement_image` | 测温图片文件名 | 10 | 文本；**空时缺省为 `{device_name 去掉 / \\ ? * " : < > |}.jpg`** |
| `distance` | 距离 | 14 | 浮点，缺省哨兵 `-99999` |
| `thermal` | 测温值（最高温度） | 15 | 浮点，缺省 `-99999` |
| `normal_corresponding_point_temperature` | 正常对应点温度 | 16 | 浮点，缺省 `-99999` |
| `temperature_rise` | 温升 | 18 | 浮点，缺省 `-99999` |
| `ambient_temperature` | 环境温度 | 19 | 浮点，缺省 `-99999` |
| `emissivity` | 发射率 | 20 | 浮点，缺省 `-99999` |
| `load_current` | 负荷电流 | 21 | 浮点，缺省 `-99999` |

- 读取条件：`row[0]` 是数字且 `row.len() >= 22`；会遍历工作簿里的**所有 sheet**。
- `-99999` 是贯穿全项目的“空/未填”哨兵值，不是真实温度。
- 读取行只认列位，不认表头；只要列位对上，表头叫什么无所谓。

## 4. 功能清单（页面 → 实际行为）

### 4.1 主页 / 工具页

- `pages/index.js`：显示版本 + 主要入口（合并表格、红外温度转换等）。
- `pages/tools.js`：工具入口列表：重建表格、重新修补、重新修补 v2、导入数据、重算数据、重新命名等。

### 4.2 合并表格（`pages/merge.js`）

- 输入：若干“源 Excel”（`GetExcelsData` 可多选）与若干“目标 Excel”。
- `SourceExcelData` 先按 `device_id` 建 Map，再按 `device_name` 建 Map（后者覆盖前者中的同键项；仅用于 fallback）。
- 遍历目标 Excel 的每一行：先按 `device_id` 在源里找，找不到再按 `device_name` 找；找到的 push 源行（**输出的是源行，不是目标行**）。
- 找不到的目标行记入 `not_found_data`，只通过状态栏报告设备名清单。
- 输出：`write_to_excel` 写用户指定 `.xlsx`（调用前会把每行再走一遍 `process_excel_data`）。
- 注意：输出行数是“命中数”，**不会保留目标行的顺序对应关系**，只是按目标遍历顺序输出命中的源行。

### 4.3 红外温度转换 / 首次转换（`pages/convert.js`）

1. 选图片文件夹（非递归，只收 `.jpg`/`.jpeg` 结尾）+ 若干 Excel + 输出文件夹。
2. 选图片文件夹时 Rust `fs::read_dir` 返回路径顺序；**README 说“按数字顺序增序排序”，但最终代码并没有显式排序**（依赖文件系统枚举顺序，通常是 NTFS 的名称序）。
3. 若图片数 ≠ Excel 行数：弹“选择的文件数目不对应”，不处理。
4. 否则把第 i 张图片复制为 `{输出目录}\{第 i 行的 measurement_image}`（覆盖同名文件）。
5. `read_thermals(imagePaths)` 批量读源图温度（注意读的是**源图片**，不是复制后的目标名）：对每张源图做 OCR，返回 `{源路径: 温度}`；单张失败给 `-99999`。
6. 把温度按 `measurement_image` 回填到行上（`thermal`）；然后 `write_to_excel` 写 `{输出目录}/表格数据.xlsx`。写表前统一 `process_excel_data`，补距离/发射率/温升等默认值。

### 4.4 二次转换（`pages/convertTwo.js`）

目标文件名改为 `{device_name}.jpg`：把第 i 张图复制为 `{输出目录}\{TargetFileNames[i]}.jpg`，随后逐张 `read_thermal` 把温度放进内存 `Thermal` Map。

> 这一个页面在最终代码里是**半成品/坏的**：① 调用 Rust 命令 `read_excel_lines`，但 Rust 只注册了 `get_excel_lines`；② 读出来的 `Thermal` Map 没有回写任何 Excel，复制完之后就结束了。移植时应按它的意图修正：按 `device_name` 命名复制、回填温度并输出台账（见移植设计）。

### 4.5 按表格重命名（`pages/rename.js` + `lib/Excel.js`）

- `GetDataReference`：对每一行计算 `source_image_name = sanitize(measurement_image)`，`target_image_name = sanitize(device_name) + ".jpg"`，`sanitize` 只去掉 `/ \\ ? *` 四个字符。
- `ChangeExcelData`：把每行的 `measurement_image` 改成 `target_image_name`（原地改对象）。
- 执行：对每行 `copy_file({来源目录}/{source}, {目标目录}/{target})`，再写 `{目标目录}/表格数据.xlsx`。
- 旧代码没有检查 `isSame`（自映射也复制）；同名冲突、找不到文件会抛错。

### 4.6 重建表格（`pages/rebuild.js`）

- 输入：一份“原始 Excel”（`SourceExcelData`，来自 `get_excel_lines`）+ 一份“待重建的 Excel”（`RematchExcelData`）+ 输出目录。
- `fix_missing_field(source, missing_field_data)`：
  - `source` 按 `device_name` 建 Map；
  - 遍历 `missing_field_data` 每一行，按 `device_name` 命中后，**保留 source 的 `id/interval_name/device_name/device_id/voltage_level/detection_point_id`**，而 `measurement_image/thermal/normal_corresponding_point_temperature/emissivity/ambient_temperature/temperature_rise/distance/load_current` 用待重建行的；
  - 未命中的放 `unmatched`（页面只写 `matched`，unmatched 仅留在内存里）。
- 对 `matched` 每行执行 `process_excel_data`，然后写 `{输出目录}/表格数据.xlsx`。

### 4.7 重新修补 v1（`pages/repatch.js`）

输入：PMS 的 Excel（`SourceExcelData`）、“缺失数据 Excel”（`MissingLinesData`）、一张“完整数据 Excel”（`FullLinesData`）以及完整图片所在的 `FullLinesDataImageFolder`、输出目录。

1. `missing_data` = `SourceExcelData` 中 `device_id` 不在 `MissingLinesData` 的行；
2. 对每个缺失 `device_id` 在 `FullLinesData` 里找；找到的作为补丁 `patch_data`，找不到的记 `still_missing_data`；
3. `patched_data` = 传入的“缺失数据 Excel”浅拷贝 + 所有补丁行（**不排序**）；
4. 把补丁行对应的图片从完整目录复制到输出目录（文件名 `measurement_image`）；
5. 写 `{输出目录}/表格数据.xlsx`；状态栏报告仍然缺失的设备名清单。

### 4.8 重新修补 v2（`pages/repatch_v2.js`）

与 v1 相同的补齐逻辑，但完整的旧数据不再来自 Excel + 图片目录，而是来自本地 JSON 库：`get_data()` 返回 `datas: [{ image_path, excel_datas }]`；按 `device_id` 在每条 `datas[i].excel_datas` 中找；找到后记 `{data, image_path}`，图片从 `image_path/measurement_image` 复制。

### 4.9 重算数据（`pages/recompute.js`）

- 选若干 Excel → 对每一行调用 `reprocess_excel_data`（比 `process_excel_data` 更“强制”：只要 `thermal` 有效就覆盖“正常对应点温度”，只要 thermal 和 ambient 有效就覆盖温升）→ `write_to_excel` 到用户指定路径（可多选输入、逐行处理）。

### 4.10 比对新旧 Excel（`pages/compareExcel.js`）

- 把旧数据、新数据分别按 `device_id` 建 Map；
- `diff_lost`（写“缺少数据.xlsx”）= **NewData 中有、OldData 中没有**的行；
- `diff_more`（写“多余数据.xlsx”）= **OldData 中有、NewData 中没有**的行；
- 两个文件写到目标目录，文件名固定；JSON 也塞进界面 state。

### 4.11 导入数据（`pages/import_data.js`）

- 选 Excel（可多个）与一个 `image_path` 目录字符串；`import_data({image_path, excel_datas})` 把 `{image_path, excel_datas}` push 进 `JsonData.datas` 并立即写回 `data.json`。
- `get_data` 供 v2 修补用。

### 4.12 其它 Rust 命令

- `get_image_from_directory`：`fs::read_dir` 过滤 `ends_with("jpg") || ends_with("jpeg")`（小写，不递归）。
- `copy_file`：`std::fs::copy`。
- `get_image_names`：读第二个 sheet 的 `row[2]`（已不在前端使用）。
- `prepare_ocr_lib`：下载并解压 OCR 运行时。
- `read_thermal` / `read_thermals`：单张 / 批量 OCR 温度。

## 5. 业务规则（移植时应当逐条保留）

### 5.1 距离自动推导（`process` 与 `reprocess` 相同）

```text
voltage_level.StartsWith("直流")            -> 9
voltage_level == "交流1000kV"                -> 9
voltage_level == "交流500kV"                 -> 6
其它                                          -> 3
```

（因此 `distance` 列的旧值会被无条件覆盖，不读取原值。）

### 5.2 `process_excel_data`（写入 Excel 前统一调用）

| 字段 | 规则 |
|---|---|
| distance | 见 5.1 |
| normal_corresponding_point_temperature | 原值为 `-99999` 且 `thermal != -99999` 时 = `thermal`，否则保留原值 |
| temperature_rise | 原值为 `-99999` 且 `ambient_temperature != -99999` 且 `thermal != -99999` 时 = `thermal - ambient_temperature`，否则保留原值 |
| emissivity | `-99999` → `0.9` |
| load_current | `-99999` → `0.0` |

### 5.3 `reprocess_excel_data`（“重算数据”）

| 字段 | 规则 |
|---|---|
| distance | 同 5.1 |
| normal_corresponding_point_temperature | `thermal != -99999` → 直接 = thermal；否则保留原值 |
| temperature_rise | `ambient != -99999 && thermal != -99999` → 直接 = thermal - ambient；否则保留原值 |
| emissivity | `-99999` → 0.9 |
| load_current | `-99999` → 0.0 |

## 6. OCR 测温（不移植，但需要理解它到底在测什么）

1. `prepare_ocr_lib` 在首次使用时下载 `PaddleOCR-json.v1.2.1.zip`（旧地址已经用 `ghp.miaostay.com` 代理，未必可用），解压到 `%LOCALAPPDATA%\com.miaostay.itmpc\PaddleOCR-json`。
2. `clip_picture`：`rotate_image` 按 JPEG EXIF Orientation 旋转（仅 1/3/6/8；读不到 EXIF 时原样返回）；`binary_picture` 把每个像素转 HSL，`lightness > 65` 的变黑，否则变白（做“亮字 → 黑字白底/白底黑字”的二值化）；随后 `imageops::crop(&mut img, 0, 0, 145, 100)` 裁左上角 145×100 像素并存成临时 JPG。
3. `read_thermal(s)` 把临时 JPG 交给 PaddleOCR-json，`detect_number` 用正则 `[0-9.]*` 找出所有数字串并取 **最大值** 作为该图温度；单张失败（异常/`code != 100`）→ `-99999`。
4. README 记录了历史上试过不同机型的裁剪区域：`51,0-144,43`（纵向）、`0,0-103,45`、`0,0-139,45`（横向），并把裁剪改成了固定的左上角 145×100。
5. 历史更新日志里的两个已发生过又消失的规则：`OCR 温度大于 100 时认为漏识别小数点，除以 10`（v1.3.6）；`适配 GF306 的照片格式`（v1.3.0 / 2f8e0bc 的旋转逻辑）。最终 `ocr.rs` 中已经**没有** `>100/10` 的代码。

### 6.1 更早的线索：本身就是想读 FLIR 元数据

git 历史里有两个关键提交：
- `eadc663`（2023-05-14）：引入 `flyr = 0.4.0`，“考虑用 rust 读红外图片的内容实现温度识别”；
- `6ae39c1`：`flyr::try_parse_flir` 取整个测温矩阵，再通过模板匹配屏幕上的准心图标（红/白 48×48），取准心位置的温度——后来被 OCR 替换（`80beb85` 起）。

所以“读图片元数据算温度”正是旧项目自己没走通、现在值得用更稳的方式补上的路线。

## 7. 旧代码里值得在移植时修正的坑

| 位置 | 问题 | 移植建议 |
|---|---|---|
| `get_image_from_directory` | 枚举顺序未排序，和 README 写的“按数字升序”不一致 | 显式自然排序（数字段按数值比较），并把排序规则写进文档和测试 |
| `convertTwo.js` | `read_excel_lines` 命令不存在；温度 Map 没用上；只复制不写表 | 按意图重做为“按 device_name 命名 + 回填温度 + 写表”，或者至少给出可用实现并注明与旧行为的差异 |
| `convert.js` | 温度 Map 以目标文件名 `measurement_image` 为 key，但读温度返回的是源路径 key，只有 `measurement_image` 恰好等于源 basename 时才生效 | 用行下标（同一 i）对应温度，避免名字不一致时丢温度 |
| `write_to_excel` | 每次都会调用 `process_excel_data`（包括 merge/compare/rename 的输出），无表头；`normal_corresponding_point_temperature` 的 sentinel 与 `0` 的行为需保持 | 统一走“写前 process”的管线并补测试 |
| `fix_missing_field` | `source` 按 `device_name` 建 Map，但 `patched_data` 不按 source 顺序，且 unmatched 不输出 | 输出明确报告 matched/unmatched，保证输出稳定 |
| `merge.js` | 先按 id 再按 name，找到就输出 source 行；重复 id/name 后者覆盖前者；结果数量可能少于目标 | 行为保留，附加计数报告；必要时可切换“按 id 优先”策略 |
| `rename.js` | 只 sanitize 4 个字符；不处理重名；`isSame` 未使用；`Object.assign(e)` 是原地改 | sanitize 规则保持；覆盖冲突/缺失给出明确错误/报告 |
| `import_data` | JSON 只追加，没有任何去重/删除 | 保持追加语义；提供按 device_id 查最新或首个记录的可控策略（v2 是遍历到的第一个） |
| `convert` 的 OCR 调用 | `-99999` 哨兵最终写进 Excel；`read_thermals` 对个别失败返回哨兵 | 温度读取失败要显式暴露原因/计数，不静默当成 -99999；保留哨兵兼容但可报告 |
| `process_excel_data` | `distance` 读取值被丢弃并总是覆盖 | 保持旧规则（下游台账依赖这个） |

## 8. FLIR 元数据测温方案（替代 OCR）

### 8.1 JPEG 里有什么

FLIR 辐射测温 JPG 除普通 EXIF 外，在 JPEG `APP1` 段里有以 `FLIR\0` 开头的私有数据；每个 APP1 负载先有 8 字节前缀（`FLIR\0` + 3 字节版本/标记），其后是 **FFF** 数据块（大段数据可跨多个 APP1 段，实测 `flir_example.jpg` 的第一段 65534 字节、第二段继续）：

- 头 0x40 字节：`FFF\0`，偏移 0x14 是版本（100/101，按大端/小端验证得到 FFF 字节序），0x18 是记录目录偏移，0x1c 是记录数；目录每项 0x20 字节：+0x00 u16 类型、+0x0c u32 数据偏移、+0x10 u32 数据长度。
- 关心的记录类型（`type` 是目录项里的类型值，非字节偏移）：
  - `0x01 RawData`：热图原始数据。负载偏移 0 是 2 字节字节序标记（`0x0002`=II 为正确序），偏移 2 处 u16 宽、4 处 u16 高，0x20 起是 PNG/TIFF/裸数据。
  - `0x20 CameraInfo`：测温参数。0x20 float Emissivity；0x24 float ObjectDistance(m)；0x28 float 反射温度(K)；0x2c float 大气温度(K)；0x30 float 窗口温度(K)；0x34 float 窗口透过率；0x3c float 相对湿度；0x58 float PlanckR1；0x5c float PlanckB；0x60 float PlanckF；0x70-0x80 大气透过率系数；0x308 int32 PlanckO；0x30c float PlanckR2；0x90/0x94 相机量程；0xd4 型号字符串等。
  - `0x21 MeasurementInfo`：测量工具，类型 1=Spot、2=Area、3=Ellipse、4=Line、6=Alarm、8=Difference。第一代布局从偏移 12 起逐条 `recordLength`，记录内 +4 是坐标字节数、+0x0a 是类型、+0x24 是参数、其后是 UTF-16 标签；Spot=`[X,Y]`，Area=`[X,Y,W,H]`。T660 的详细区域记录（实测总长 136/220/304）也走该布局，每条区域 84 字节，标签 Ar1/Ar2/…。另有 T660/AX8 的紧凑布局（实测 56 字节 Spot、60 字节 Area，几何在偏移 48），第一代逐条解析长度为 0，需要单独识别。
  - `0x23 TextInfo`、`0x22 PaletteInfo` 等（本移植不依赖）。
  - 部分照片可能完全没有 `0x21 MeasurementInfo`（如 `flir_example.jpg`、T660 的光学照片）；MakerNote 的 `ImageTemperatureMax/Min`（tag 0x0001/0x0002）在 ExifTool 文档里注明**单位可能是 C/K/F 无法判断且不可靠**（实测 `flir_example.jpg` 的 213 既不是算出的 62°C 也不是 K）。所以不能只读这个值；实现完全不依赖 MakerNote 温度。

### 8.2 温度换算（`raw2temp`）

参考 `FlirImageExtractor` / R `Thermimage` 的公开实现，用 CameraInfo 的 Planck 常量做大气/反射/窗口修正：

```text
h2o   = RH * exp(1.5587 + 0.06939*T_atm - 0.00027816*T_atm^2 + 0.00000068455*T_atm^3)
tau1  = ATX*exp(-sqrt(OD/2)*(ATA1+ATB1*sqrt(h2o))) + (1-ATX)*exp(-sqrt(OD/2)*(ATA2+ATB2*sqrt(h2o)))
raw(T)= PR1 / (PR2*(exp(PB/(T+273.15)) - PF)) - PO
raw_obj = raw / E / tau1 / IRT / tau2
          - (1-E)/E * raw(Refl)
          - (1-tau1)/(E*tau1) * raw(Atm)
          - (1-IRT)/(E*tau1*IRT) * raw(Window)
          - (1-tau2)/(E*tau1*IRT*tau2) * raw(Atm)
T_object(°C) = PB / ln(PR1/(PR2*(raw_obj+PO)) + PF) - 273.15
```

`E`=Emissivity（0x20），`OD`=ObjectDistance，`IRT`=IRWindowTransmission，`RH`=RelativeHumidity（0.5 或 50 都归一为 0-1）；CameraInfo 里的温度字段是开尔文，代入公式前先减 273.15 变成摄氏度（`raw(Refl)` 等再 +273.15 换回 K）。`raw(T)=PR1/(PR2*(exp(PB/(T+273.15))-PF))-PO`。Planck 常量来自 CameraInfo；大气透过率系数（0x70..0x80）或窗口/湿度等缺失时采用参考实现默认值。

### 8.3 从原始热图取“屏幕读数”的策略

1. 读 `RawData`：PNG（16 位灰度；FLIR 常把 16 位样本字节序写反——解码后按字节交换得到相机原始值，已在公开样例与 T660 上验证）、TIFF（未压缩 16 位灰度，如 `zenmuse_xtr.jpg` 640×512，不需要 swap）或裸 u16。
2. 读 `CameraInfo`，按 8.2 对原始值做换算。
3. 若 `MeasurementInfo` 有 Spot（类型 1，Params=[X,Y]）：坐标在原始热图范围内就直接取该像素；否则若坐标在 EmbeddedImage 尺寸内则按 raw/embedded 比例映射后取像素；得到 `Source=Spot`。
4. 否则若有 Area（类型 2，Params=[X,Y,W,H]）：取第一个可用区域，遍历矩形内像素的最高换算温度，得到 `Source=AreaMaximum`。2026-12-23 对用户提供的 FLIR T660 语料实测：屏显左上角是 Spot 时的点温，或 Area 的 Max（“最高”）；白色角框与 0x21 中的 X/Y/W/H 吻合。旧的“整幅最大温=屏显最高温”假设对 FLIR0023 不成立（整幅 14.92°C，区域最高 12.10°C，屏显 12.2°C）。
5. 无任何可用测量工具时才取整幅换算后的**最大温度**（`Source=ImageMaximum`）作为尽力兜底；不读 MakerNote 温度，也不做 OCR / 十字线模板匹配。
6. 结果保留两位小数；旧代码 `>100 就除以 10` 的历史规则依赖 OCR，元数据方案不再需要。

### 8.4 样例验证结果（供实现时当夹具）

- `examples/flir_example.jpg`（FlirImageExtractor）：240×320 原始 PNG（字节序需交换）；PlanckR1=17837.531、B=1450.4、F=1、O=-1143、R2=0.01233278；最终实现算得整幅 25.95–62.32°C，而 MakerNote `ImageTemperatureMax=213`（不可靠）；无 MeasurementInfo。
- `examples/ax8.jpg`：80×60 原始 PNG；0x21 是 60 字节紧凑 Area `[1,1,78,58]`，AreaMaximum 25.47°C（整幅同值）；屏显 `Max 25.5°C`；MakerNote `ImageTemperatureMax=299 / Min=298`（开尔文 ≈ 25.85°C，与计算最大值接近但不相等）。
- `examples/zenmuse_xtr.jpg`：640×512 原始 TIFF（非 PNG），无可用测量信息；整幅 15.93–59.73°C；画面是灰度可见光，无屏显测温，该值只能验证 TIFF 解码路径。
- `t/images/FLIR.jpg`（ExifTool 测试图）：`RawThermalImage` 是 120×120 的 8 位彩色 PNG（非 16 位灰度原始值），因此被解码器明确拒绝并报告“不支持的格式”；这不是实际测量数据的正常格式。
- 用户真实资料（2026-12-23，全部为 FLIR T660 640×480/480×640 PNG）：`FLIR0023.jpg` 60 字节 Area `[212,164,214,150]` 内最高 12.0962°C→12.1（屏显 12.2，最高点在 (370,283) 与准心一致）；`FLIR4640.jpg` 56 字节 Spot `[305,247]`→-0.46°C（屏显 -0.4）；`FLIR12377.jpg` 136 字节 Ar1 `[237,38,166,216]`→17.39°C（屏显 Ar1 Max 17.4）；2 区域/3 区域详细样本的 Ar1 分别得 18.3°C/15.23°C，与屏显第一条一致。
- 代表性语料扫描：143 个含 FLIR 文件的资料目录各取第一张（143 张，全部 T660），最终库 `Load`+`ResolveReading` 143/143 成功、0 异常；来源 `AreaMaximum` 123、`Spot` 17、`ImageMaximum` 3（3 张无 0x21 光学照片）；覆盖 121 张单 Area、1 张 2 区域、1 张 3 区域和 17 张紧凑 Spot。

## 9. 移植到 ModerBox 的落地结果（已实现）

1. **台账类库 `ModerBox.Thermal`**（`net10.0`，ClosedXML 写 xlsx、ExcelDataReader 读 xls/xlsx；引用独立 `ModerBox.Flir`）：
   - `Models/ThermalRecord.cs`（14 个属性与 `-99999` 哨兵，JSON 字段名保持 snake_case）；`Models/ThermalReading.cs`、`Models/ThermalDataset.cs`。
   - `Services/ThermalExcelService.cs`：`ReadRecords(path)`（所有 sheet、列宽 >= 22、列 0 数字行、缺省 measurement_image）、`WriteRecords(path, records, applyProcessRules=true)`（24 列、无表头、固定“整体”/“正常”、写前 Process）。
   - `Services/ThermalRecordRules.cs`：`Process`、`Reprocess`、`DeriveDistance`（逐条对应 5.1-5.3，返回新对象）。
   - `Services/ThermalWorkflowService.cs`：`Merge`、`FixMissingFields`、`Rebuild`、`Repatch`、`CopyRepatchImages`、`Recompute`、`Compare`、`GetRenameReferences`、`ApplyRenameToRecords`、`RenameImages`、`Convert`、`ConvertByDeviceName`。
   - `Services/ThermalStore.cs`：JSON 库默认 `%LOCALAPPDATA%\ModerBox\Thermal\data.json`，`ImportData` 只追加，读取兼容旧 snake_case data.json。
   - `Services/ThermalFileNames.cs`：两套文件名清洗（默认图名 9 个非法字符；重命名只去 `/ \ ? *`）、24 列结果文件名 `表格数据.xlsx`、`ListImages` 自然数字排序（仅顶层 jpg/jpeg，不区分扩展名大小写）。
2. **独立 FLIR 库 `ModerBox.Flir`**（不依赖 `ModerBox.Thermal`，可单独复用）：`FlirFffReader`（JPEG APP1/FLIR 多段拼接 + FFF 目录）、`FlirCameraInfo.Parse`、`FlirMeasurement`（Kind/参数/Label）、`ParseMeasurements`（第一代布局 + T660 紧凑/详细多区域）、`FlirPngDecoder`（16 位灰度 PNG + 字节交换）、`FlirTiffDecoder`（未压缩 16 位灰度 TIFF）、`FlirRadiometricModel`/`FlirTemperatureConverter`（raw2temp）、`FlirTemperatureReading`/`FlirTemperatureSource`、`FlirThermalImage.Load / ResolveReading / TryReadTemperature / TryGetSpotPixel / TryGetAreaRectangle`（失败返回带原因的 FLIR 读数，不抛给批量流程）。`ModerBox.Thermal` 的 `ThermalReading` 通过 `ThermalWorkflowService.ReadFlirTemperature` 映射。
3. **UI**：`ModerBox/ViewModels/ThermalLedgerViewModel.cs` + `Views/UserControls/ThermalLedger.axaml(.cs)`，在 `MainWindowViewModel.Pages` 挂“红外测温台账”，ViewLocator 映射；一个页面用“操作下拉框”提供 10 种操作（首次转换、二次转换、按表重命名、合并、重建、重新修补 v1/v2、重算、比对、导入数据），按操作显示对应输入/输出选择器。
4. **CLI**：`ModerBox.Cli/Commands/ThermalCommand.cs`，顶层 `thermal`（别名 `itmpc`），子命令 `convert`（`--by-device-name` 即二次转换）、`rename`、`merge`、`rebuild`、`repatch`（`--from-store` 为 v2；`--store` 可指定 data.json）、`recompute`、`compare`、`import`、`probe`（查看单图元数据测温结果）；支持全局 `--json`。
5. **MCP**：`ModerBox.MCP/Tools/ThermalTools.cs` 提供 `ThermalConvert`、`ThermalRename`、`ThermalMerge`、`ThermalRebuild`、`ThermalRepatch`、`ThermalRecompute`、`ThermalCompare`、`ThermalImport`、`ThermalProbe` 九个工具，返回统一的 `ThermalToolResult`。
6. **测试**：独立 `ModerBox.Flir.Test`（MSTest，16 项）覆盖 FLIR PNG（全部 5 种 filter）/TIFF/裸值解码、多 APP1 段拼接、CameraInfo/MeasurementInfo 解析（旧布局 Spot/Area、T660 紧凑 Spot/Area、T660 详细多区域及无效区域回退）、Spot 坐标直取/按 embedded 尺寸缩放/越界回退、raw2temp 数值回归；`ModerBox.Thermal.Test`（32 项）覆盖规则、xlsx/xls 读写与列位、文件名清洗与自然排序、合并/固定缺字段/修补/重算/比对/重命名/转换与失败报告、JSON 库兼容。合成夹具由 `FlirSyntheticBuilder` 构造（T660 紧凑记录字节模板来自实测元数据，不含第三方图片本体），另用 3 张公开样例与用户真实 T660 语料做端到端验证。
7. **文档**：本文件 + `Docs/红外测温台账.md`（使用说明与算法/限制）+ `ModerBox.Flir/README.md`（独立库 API 与限制）。

## 10. 旧项目文件索引（读过什么）

| 文件 | 作用 |
|---|---|
| `pages/index.js`、`pages/tools.js` | 入口/菜单 |
| `pages/convert.js`、`pages/convertTwo.js` | 图片 ↔ Excel 配对、复制、读温度、写表 |
| `pages/rename.js` + `lib/Excel.js` | 重命名方案、Excel 数据转换、对话框封装 |
| `pages/merge.js` | 表格合并 |
| `pages/rebuild.js` | 按名称补字段 + process |
| `pages/repatch.js`、`pages/repatch_v2.js` | 按 device_id 补缺失行（Excel 来源 / JSON 库来源） |
| `pages/recompute.js` | reprocess 后重写出表 |
| `pages/compareExcel.js` | 新旧 device_id 差集 → 缺少数据.xlsx / 多余数据.xlsx |
| `pages/import_data.js` | 写入本地 JSON 库 |
| `src-tauri/src/main.rs` | 命令注册、目录枚举、copy、read_thermal(s)、OCR 依赖准备 |
| `src-tauri/src/excel.rs` | Excel 读写、字段修复、process/reprocess、get_image_names |
| `src-tauri/src/ocr.rs` | OCR 预处理/二值化/裁剪/调用/PaddleOCR 下载 |
| `src-tauri/src/data.rs` | 数据结构与 JSON 持久化 |
| `README.md`、`UPDATELOG.txt` | 流程备注、历史裁剪区域与版本规则 |
