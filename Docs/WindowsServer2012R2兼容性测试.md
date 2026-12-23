# ModerBox Windows Server 2012 R2 兼容性测试报告

- **测试范围**：Windows Server 2012 R2 Standard（带桌面体验，zh-CN）上的启动前提与最终波形查看器交互验证。
- **最终复测版本**：基于 `origin/master` `9296055` 的 `net10.0` win-x64 自包含发布，包含现代 Fluent 波形查看器及一次值显示、谐波分析、合闸电阻检测、选相合闸检测。
- **测试环境**：隔离的 VirtualBox 虚拟机，4 vCPU / 6144 MB RAM，3D 加速关闭，来宾安装匹配版本的 Guest Additions。
- **测试日期**：首次安装与兼容性检查为 2026-12-22；最终分析增强版本复测为 2026-12-23（UTC+08:00）。

## 结论摘要

1. **未补齐运行库的 2012 R2 RTM 不能直接启动**：系统提示缺少 `api-ms-win-crt-runtime-l1-1-0.dll`，属于 Universal CRT / VC++ 运行库缺失，并非应用逻辑崩溃。
2. **补齐系统前提与运行库后正常运行**：先安装 2012 R2 所需系统更新，再安装 Microsoft Visual C++ 2015–2019 Redistributable (x64)，即可启动最终发布包。
3. **最终版实机冒烟通过**：真实鼠标启动并进入波形查看器，通过原生文件对话框加载真实合闸录波，验证一次值切换、合闸电阻自动检测、结果面板、游标自动对齐和视口缩放。
4. 谐波分析窗口、选相合闸检测及检测面板的按相重新对齐未在 2012 R2 来宾中逐项手动点测，由真实录波核心测试与独立 Avalonia Headless 控件交互测试覆盖。

## 1. 启动前提：Universal CRT

在未更新的来宾上运行早期自包含发布，启动阶段出现系统错误框：

> ModerBox.exe - 系统错误
> 无法启动此程序，因为计算机中丢失 api-ms-win-crt-runtime-l1-1-0.dll。尝试重新安装该程序以解决此问题。

此时系统中没有 `ucrtbase.dll`、`vcruntime140.dll`、`msvcp140.dll` 及 `api-ms-win-crt-*`。.NET 自包含发布包含 .NET 运行时，但不代替 Windows 的 Universal CRT。

## 2. 系统与运行库准备

- 按微软说明为 Windows Server 2012 R2 RTM 安装先决更新：KB2919442、KB2919355、KB2932046、KB2937592、KB2938439、KB2959977、KB2934018，并按提示重启。
- 安装 Microsoft Visual C++ 2015–2019 Redistributable (x64) 14.29.30157。
- 补齐后进入带桌面的 Windows Server 2012 R2；最终应用为 `win-x64` 自包含发布，不需要来宾预装 .NET 10。

## 3. 最终发布包

生成命令：

```powershell
dotnet publish ModerBox/ModerBox.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=false -p:DebugType=None
```

最终发布目录共 **298 个文件、133,009,964 字节**（约 126.85 MiB）。关键文件 SHA-256：

| 文件 | SHA-256 |
|---|---|
| `ModerBox.exe` | `B2CCFF51CB3CBDB9FD97F19E807B32EF4623108E92397F48108C23C85869CEED` |
| `ModerBox.dll` | `C2B5640B18F1CC744FCD47F5C34922C51CE5D97653ABC210A8310763B6F8C638` |
| `ModerBox.Comtrade.WaveformViewer.dll` | `EBBE8459585C08F05BAA7663375AE11F8A950F9B2407F3C5D05EECCA25BB2D45` |
| `ModerBox.Comtrade.FilterWaveform.dll` | `B0568D67B1B26A0188F3F1890196406F4BB554254410F0E24416D36AE0FC6253` |
| `ModerBox.Comtrade.Harmonic.dll` | `9C98D0B95AA6A781B3E1F55CBC35489DCF0C4157033476556C3331FA150650FF` |

来宾中部署后的上述文件哈希与发布包一致。

## 4. 实机验证结果

I. 此前 Fluent UI 重设计版本的验证覆盖：启动后进入首页，点击“零散功能”的“波形查看”卡片，打开最终样式查看器；通过“打开录波”按钮的原生对话框载入 `001-K3AN.CFG`，绘制全部模拟量和状态量；真实鼠标拖动 X1 游标，窗口保持响应。

II. 最终分析增强版本的验证覆盖：

- **进入与载入**：最终发布版启动正常，首页卡片和现代 Fluent 工具栏渲染正常；真实鼠标进入“零散功能 / 波形查看”，在原生对话框载入真实合闸录波。
- **一次值切换**：点击顶栏“一次值”后按钮呈强调色激活态，波形的二次量程切换为一次量程，电压显示 `1000000.00 V/Div`、电流显示 `900.00 A/Div`，右侧标签完整无截断。
- **合闸电阻检测**：点击顶栏“合闸电阻检测”后，结果面板显示 A **15.70 ms**、B **10.00 ms**、C **13.70 ms**，默认对齐 A 相；画布视口自动缩放，X0/X1 分别位于 A 相电阻投入与退出采样点。
- **覆盖边界**：本次来宾人工验证聚焦启动、一次值切换及合闸电阻检测；谐波窗口、选相合闸和按相重新对齐由下方自动化覆盖，未在此虚拟机中逐项人工点测。

## 5. 自动化与交互回归

- `dotnet build ModerBox.sln`：0 errors。
- `dotnet test ModerBox.sln --no-build`：15 个产生测试结果的项目共 **595 项通过、0 失败、0 跳过**。
- 波形查看器测试 26 项，覆盖一次/二次换算、游标事件对齐与视口、谐波计算与并发安全、真实合闸电阻/选相合闸录波检测及交互逻辑。
- 独立 Avalonia Headless 渲染/控件交互验证：谐波窗口 6 通道 × 11 行、检测 HUD、按相按钮重新对齐、一次值切换高亮、宽量程标签布局。
- 未进行长时间稳定性、不同 DPI/多屏、Windows 11 或实体 GPU 对照测试；Windows 2012 R2 结论仅针对上述版本和测试范围。
