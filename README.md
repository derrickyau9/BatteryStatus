<img src="design/icon/BatteryStatus.svg" alt="" width="64" align="left">

# Battery Status

A Windows desktop battery monitor and runtime planner by **Derrick Yao**. Set a deadline or choose how long you want to stay unplugged. Battery Status shows the average power you can afford, your current discharge rate and the time left above your reserve.

[简体中文](#简体中文) · [Build](#build-and-run) · [How power is measured](#how-power-is-measured) · [MIT license](LICENSE)

<p align="center">
  <img src="docs/example.png" width="390" alt="Battery Status with a simulated 12 W discharge and a 9.4 W budget">
</p>

In this simulated example, the laptop is drawing **12 W**. To last eight hours with a 5% reserve, average power needs to fall to **9.4 W**. The dotted line shows the current forecast. The gray line shows the plan.

## Features

- A desktop panel and a tray icon that displays the current charge. Use the tray menu to open a separate window or quit.
- Independent system and battery power charts with ranges from one minute to 24 hours. Samples stay in memory until the app exits.
- A daily 18:00 target, custom deadline or fixed duration. The reserve affects forecasts and optional alerts.
- An app list ranked by CPU activity. You can request a normal window close and compare discharge before and after. Other running tasks may affect the comparison.
- **Hardware specs** refreshes in the background each time you expand the section. It reads the current computer model, processor, installed memory and configured speed, present graphics and compute devices, and fixed internal disks. Battery details reuse the latest matching device sample. Missing values appear as a dash.
- A rotatable [ThinkPad P16 Gen 3 cutaway](design/p16/README.md) on matching hardware. Other models show a battery gauge. The 3D renderer starts on interaction.
- Simplified Chinese and English. Switch languages in **设置 → English** or **Settings → 简体中文**.
- Short animations for navigation, chart changes, charge levels and the hardware summary. Turn them off in **Settings → Animations**. The app follows the Windows animation preference and stops its animation timer between interactions.

## Build and run

Use Windows x64 with an interactive Explorer desktop, PowerShell 7, .NET Framework 4.8 and Visual Studio Build Tools with **Desktop development with C++**. Include an x64 MSVC toolset and a Windows 10 or 11 SDK with `fxc.exe`.

```powershell
git clone https://github.com/derrickyau9/BatteryStatus.git
Set-Location BatteryStatus
.\build.ps1 -BuildOnly
.\bin\DerrickBatteryDesk.exe --background
```

Keep `DerrickOrbit.dll` beside the executable. Run with `--panel` to open the control panel. The executable and settings folder retain the name `DerrickBatteryDesk` for compatibility.

**Optional sign-in startup** — Run `.\install.ps1` from a permanent checkout after building. It creates a desktop shortcut and a current-user Run entry pointing to this directory. To undo it, turn off startup in Settings, quit from the tray and remove the shortcut. Quit before rebuilding the same output directory.

## How power is measured

| Reading | Source and limits |
| --- | --- |
| On battery | Battery-device readings take priority. When Windows supplies only capacity, the app waits for a sustained change and labels the resulting average as an estimate. |
| Battery power on AC | Positive values indicate discharge, negative values indicate charging. Conflicting indications or an unknown rate leave a gap. |
| System power on AC | CPU package power plus the active discrete GPU and a baseline for other components. The estimate excludes battery charging and adapter losses. Screen brightness and peripherals can change the baseline. |
| App overhead | CPU time and working set come from Windows. Estimated CPU watts use the app's share of busy CPU time and the available core power counter. GPU and display consumption are excluded. |

To calibrate the AC estimate, unplug and keep the screen on for **at least 60 continuous seconds** with the discrete GPU asleep. The app needs valid battery discharge readings and a CPU package power counter. It supports a single Intel integrated adapter on the root bus and configurations with a single NVIDIA GPU when the required readings are available. An unsupported or ambiguous configuration leaves the estimate blank. D3 is the low-power state reported by Windows. It cannot establish that power has been completely removed.

The app uses the latest local calibration for seven days. Older measurements can provide a **preliminary** estimate for up to 30 days after calibration. If no usable measurement exists, a matching local reference can supply a preliminary estimate. The next successful calibration replaces it. Without either, only the CPU and GPU subtotal is shown, and the system chart waits for a valid total.

Baselines are bound to a hash of the machine and display adapters. Battery sampling pauses when the screen turns off or the system sleeps. The app avoids NVIDIA power queries while unplugged.

## Local data and optional components

Settings, status data, calibration and learning samples stay under `%LOCALAPPDATA%\DerrickBatteryDesk`. The app does not upload these records. The glass effect uses a cached section of the Windows wallpaper. Local diagnostics and test screenshots may contain hardware details or wallpaper.

- **Forecasting** works without a Python environment. To enable optional model training, run `.\setup-model.ps1 -PythonPath 'C:\Path\To\Python312\python.exe'` with Python 3.12 x64. It installs the pinned packages in a local environment. Training runs on AC after enough samples accumulate. Validation gates model use. NPU inference is opt-in and its energy benefit depends on the hardware.
- **Sensor helper** is an optional, separate component for a narrowly matched MSI hardware and BIOS combination. Normal startup and `install.ps1` do not install a sensor service or scheduled task.
- **Artwork** includes the [battery icon templates](design/icon/README.md), [interface SVGs](assets/symbols) and [Blender scripts](design/p16). Generated resources are included, so routine builds require neither Node.js nor Blender.

## Tests

Run `.\build.ps1` without switches to build and test in an interactive Windows session. Tests create temporary windows and write screenshots beside the test executable. Use `-BuildOnly` on a headless machine. The sensor lifecycle tests use simulated devices.

```powershell
.\build.ps1
.\sensor\tests\run-lifecycle-tests.ps1
```

With the optional environment installed, run `.\runtime\model-env\Scripts\python.exe -m unittest discover -s model`. On a compatible Intel NPU, `.\build.ps1 -TestNpu` also exercises the native inference worker using synthetic data.

## 简体中文

Battery Status 是一款 Windows 桌面电池监测工具。设置目标时长或截止时间后，它会根据当前电量和预留比例，计算还能使用多久，以及要达到目标需要把平均功率控制在多少瓦。上图使用模拟数据。

- 在 Windows x64 上安装 PowerShell 7、.NET Framework 4.8、带 C++ 桌面开发组件的 Visual Studio Build Tools 和包含 `fxc.exe` 的 Windows SDK。按上面的命令编译并启动。按需运行 `.\install.ps1` 创建桌面快捷方式并启用当前用户登录启动。
- 每次展开「硬件规格」都会重新读取本机配置。电池设计容量、满充容量、电压、循环次数和健康度取决于设备上报情况。读不到的数据以短横线显示。
- 在「设置 → 界面动画」中可关闭切页、图表、电量条和硬件规格的过渡效果。动画遵循 Windows 的动画偏好，结束后会停止计时器。实时功率数字直接使用最新读数。
- 拔电时优先显示电池放电功率。接电时，电池功率为负表示充电，为正表示放电。整机功率是估算值，不包含充电功率和适配器损耗。
- 拔电并保持亮屏，独显进入低功耗状态后，连续获得至少 60 秒有效的电池放电与 CPU 封装功率读数即可自动校准。校准结果与本机和显卡组合绑定。超过七天的校准结果仅用于「初步估算」，超过 30 天后停止使用。
- 没有可用校准时，应用会尝试使用与本机匹配的本地参考值做初步估算。校准成功后会替换参考值。两者都没有时，界面单独显示 CPU 和显卡的合计功率，整机曲线留空。
- 应用按 CPU 活动排序。关闭程序前请保存工作。硬件读数、设置和学习数据只保存在本地。可在「设置」切换语言、预留比例、桌面效果和登录启动。

## License

[MIT](LICENSE) © 2026 Derrick Yao
