# Battery Status 图标

[静态 SVG](BatteryStatus.svg) 用于 Windows 快捷方式与程序文件。[电量 SVG](BatteryStatusLive.svg) 是可编辑的动态模板，单独打开时示例为接电 75%。两个文件均使用独立的矢量图形。

应用从现有采样计算剩余 Wh 占满充 Wh 的百分比，选择对应的标题图和托盘图。托盘省略百分号。闪电表示接入外部电源。读数缺失时使用独立的短横线图标。没有额外计时器或设备查询。

## 修改图稿

普通构建直接嵌入已提交的 ICO 和帧文件。只有修改图标时才需要 Node.js 和 Windows 自带的 Segoe UI Bold。从项目根目录运行以下命令。

```powershell
npm.cmd install --prefix .\artifacts\candidate\svgtools --no-audit --no-fund --ignore-scripts @resvg/resvg-js@2.6.2
.\scripts\Export-BatteryStatusIcon.ps1
.\build.ps1 -OutputDirectory .\artifacts\candidate\verify
```

脚本将数字、百分号、填充宽度和闪电按状态分别导出。每个状态包含大图和紧凑图，索引 0 表示未知，1–101 表示电池供电，102–202 表示外接电源。应用按需读取一对图像。更改模板中这些元素的属性时，同步检查 [Render-BatteryIcons.cjs](../../scripts/Render-BatteryIcons.cjs) 的替换规则。

同一脚本还会将[八个界面符号](../../assets/symbols)的 SVG 按 4 倍尺寸导出为 PNG。程序直接加载这些位图，日常运行不需要 Node.js。
