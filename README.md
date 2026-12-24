# MouseGestureZ v2.1 (.NET 8 双进程极轻架构)

兼容 **Windows 10 (19041+)** 与 **Windows 11** 的轻量级鼠标手势、全局/上下文快捷键与系统增强工具。

## 双进程架构（与原版 MouseGestureZ.ahk + MG_Edit.ahk 一致）

- **`MouseGestureZ.exe`（纯 Win32 + GDI+ 后台常驻守护进程，零 WPF 依赖）**
  - 低级钩子与手势识别运行在独立线程（`InputThread`），绘制、日志、配置读写都在其他线程，不会拖住鼠标；跨进程查询一律限时；
  - 钩子最后安装，消除启动卡顿；
  - 纯 GDI+ `UpdateLayeredWindow` 物理像素平滑贝塞尔轨迹与双预设 HUD/OSD，空闲即释放画布位图；
  - 常驻内存约 **20–30 MB**（相比单进程 WPF 版下降约 85%）。
- **`MouseGestureZ.Settings.exe`（独立 Fluent Design 2 设置程序）**
  - 仅在托盘双击或点击「打开设置」时按需启动；
  - 关闭窗口即彻底退出（后台 **0 MB** 占用）；
  - 修改配置通过本地 Named Pipe IPC 秒级热重载到 `MouseGestureZ.exe`。

## 构建与发布

```powershell
dotnet test -c Release
dotnet publish src\MouseGestureZ\MouseGestureZ.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish_v2
dotnet publish src\MouseGestureZ.Settings\MouseGestureZ.Settings.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish_v2
```
