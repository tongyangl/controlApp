# PulseDeck (ControlApp)

个人专属 Windows PC 通用外设电量监控与游戏性能 OSD 悬浮窗软件。

## 核心特性 (v0.1 初版)

- **统一外设实时监控中心**：暗黑工业风桌面控制台，支持实时查看多种无线/有线外设电量、充电状态、连接方式与电量曲线：
  - **罗技鼠标 (Logitech)**：原生 HID++ 2.0 协议（Lightspeed / Bolt / Unifying 接收器与电压电量解析）+ 蓝牙
  - **Xbox 手柄**：原生 `XInputGetBatteryInformation`（2.4G 适配器 / 蓝牙）
  - **PS5 手柄 (DualSense / DualSense Edge)**：原生 USB / 蓝牙 HID 报告电量解析
  - **索尼耳机 (Sony WH/WF/INZONE) & ROG 键盘**：Windows 通用蓝牙电量属性 (`DEVPKEY_Bluetooth_Battery` / BLE GATT) + USB HID 设备扫描探测（支持厂商 VID 识别与协议扩展）
- **实时 PC 硬件状态监控**：
  - **NVIDIA GPU**：原生调用 `nvml.dll`（零额外驱动），实时监控占用率、温度、功耗（W）、显存占用与核心频率
  - **CPU & RAM**：实时监控占用率、频率、内存已用/总量，可选读取主板/CPU 温度传感器
- **零注入游戏内 OSD 悬浮窗**：
  - **反作弊友好**：基于 `WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE` 鼠标穿透透明窗口 + ETW 无注入帧率（FPS / 1% Low / 帧时间波形）采集，绝不向游戏注入 DLL
  - **自动进入游戏唤起**：智能检测全屏/无边框全屏游戏进程，自动在 **左上角** 或 **右上角** 展示性能 HUD
  - **游戏内低电量提醒**：无线外设电量低于阈值时在屏幕对角线弹出轻量半透明提醒胶囊
  - **全局快捷键**：`Alt + Z` 快速显隐悬浮窗，`Alt + Shift + O` 切换左上角 / 右上角
- **轻量系统托盘驻留**：关闭主界面自动最小化到托盘并休眠 WebView2，降低后台资源占用。

## 技术栈

- **.NET 8 (C# / WPF)**：原生系统级硬件交互、托盘驻留与低开销硬件加速透明 OSD 悬浮窗
- **Microsoft Edge WebView2**：渲染高保真暗黑毛玻璃主界面 Dashboard
- **HidSharp / NVML / XInput / SetupAPI / ETW TraceEvent**：底层外设与硬件遥测引擎

## 构建方式

```powershell
dotnet build src/PulseDeck/PulseDeck.csproj -c Release
dotnet publish src/PulseDeck/PulseDeck.csproj -c Release -r win-x64 --self-contained false -o publish
```
