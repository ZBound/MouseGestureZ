<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/banner-dark.svg">
  <img src="docs/images/banner-light.svg" alt="MouseGestureZ：按住右键，画一下，事情就办了" width="100%">
</picture>

<br>

[![Build](https://github.com/ZBound/MouseGestureZ/actions/workflows/build.yml/badge.svg)](https://github.com/ZBound/MouseGestureZ/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/ZBound/MouseGestureZ?label=release&color=0067c0)](https://github.com/ZBound/MouseGestureZ/releases/latest)
![Windows x64](https://img.shields.io/badge/Windows-x64-0067c0)
![.NET 8](https://img.shields.io/badge/.NET-8-512bd4)

**Windows 上的鼠标手势、快捷键和屏幕边缘触发工具**

[下载](https://github.com/ZBound/MouseGestureZ/releases/latest) · [快速上手](#快速上手) · [默认手势](#默认手势) · [自定义](#自定义) · [常见问题](#常见问题)

</div>

---

不用把光标挪到窗口角落找关闭按钮。在哪里都行，按住右键划一下：向左后退，向右前进，先右后下就把窗口最小化。画的时候，光标旁边会告诉你松手后将执行什么。

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/gestures-dark.png">
  <img src="docs/images/gestures-light.png" alt="鼠标手势设置页" width="100%">
</picture>

## 它能做什么

| | |
|:--|:--|
| 🖱️ **鼠标手势** | 右键拖动识别 4 或 8 个方向，可连续组合；也支持右键加左键、右键加滚轮 |
| ⌨️ **快捷键** | 全局生效，或只在指定的应用里生效 |
| 📐 **屏幕边缘** | 在四条边和四个角上滚动滚轮、按中键来触发动作 |
| 🔊 **任务栏** | 滚轮调音量，在空白处按中键静音 |
| 🎯 **按应用区分** | 按进程名、窗口类名或标题正则分组，同一个手势在不同应用里做不同的事 |
| 🎮 **不打扰游戏** | 自动避让全屏游戏，也可以自己添加忽略名单 |

## 快速上手

1. 安装 [.NET 8 桌面运行时（x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)，或者在终端里运行：

   ```powershell
   winget install Microsoft.DotNet.DesktopRuntime.8
   ```

2. 从 [Releases](https://github.com/ZBound/MouseGestureZ/releases/latest) 下载 `MouseGestureZ-win-x64.zip`，解压到任意文件夹。两个 exe 要放在一起。
3. 运行 `MouseGestureZ.exe`，它会待在托盘里。
4. 打开一个网页，按住右键向左划，松手。页面后退了，就说明一切正常。

双击托盘图标可以打开设置。

## 默认手势

| 按住右键，然后 | 执行 | 范围 |
|:--|:--|:--|
| ← | 后退 | 所有应用 |
| → | 前进 | 所有应用 |
| ↑ | 跳至文首 | 所有应用 |
| ↓ | 跳至文末 | 所有应用 |
| → ↑ | 激活前一个窗口 | 所有应用 |
| → ↓ | 最小化 | 所有应用 |
| ↑ → | 发送 <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>A</kbd> | 所有应用 |
| ↓ ↑ | 刷新 | 浏览器、Directory Opus |
| 点左键 | 关闭标签页 | 浏览器 |
| 点左键 | 关闭窗口 | 其他应用 |

<details>
<summary><b>默认快捷键</b></summary>

<br>

| 按键 | 执行 | 范围 |
|:--|:--|:--|
| <kbd>Alt</kbd>+<kbd>Q</kbd> | 静音或恢复当前应用 | 所有应用 |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>X</kbd> | 切换窗口置顶 | 所有应用 |
| <kbd>Ctrl</kbd>+<kbd>G</kbd> | 打开小米游戏盒子 | 所有应用 |
| <kbd>Ctrl</kbd>+<kbd>Win</kbd>+<kbd>Z</kbd> | 恢复刚关闭的标签页 | 浏览器 |

</details>

<details>
<summary><b>默认关闭、可以按需打开的规则</b></summary>

<br>

| 操作 | 执行 |
|:--|:--|
| 右键 + 滚轮 | 在浏览器里切换标签页 |
| 屏幕左边缘滚轮 | 调节音量 |
| 屏幕上边缘中键 | 激活前一个窗口 |

</details>

## 自定义

每条规则都可以串起多个动作，按顺序执行：

- **窗口**：最小化、最大化或还原、关闭、置顶、调透明度、居中、激活前一个
- **声音**：单独静音某个应用，调节系统音量
- **程序**：启动或唤出应用、运行命令、重启进程、挂起或恢复进程
- **其他**：发送按键、复制程序路径、显示提示、延时

轨迹颜色、线宽、提示框样式和识别灵敏度都能调，改完立即生效。界面支持浅色、深色和跟随系统。

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/appearance-dark.png">
  <img src="docs/images/appearance-light.png" alt="外观与手感设置页" width="100%">
</picture>

### 在命令里使用变量

“运行命令”的参数可以包含当前窗口的信息：

| 变量 | 内容 |
|:--|:--|
| `{title}` | 窗口标题 |
| `{exe}` | 进程名 |
| `{processPath}` | 程序完整路径 |
| `{class}` | 窗口类名 |
| `{hwnd}` | 窗口句柄 |
| `{clipboard}` | 剪贴板文本 |

例如，把当前窗口标题追加到文件：

```text
命令：powershell.exe
参数：-NoProfile -Command "Add-Content D:\titles.txt '{title}'"
```

> [!NOTE]
> 窗口标题和剪贴板可能来自任意网页，所以它们的内容只作为参数传入，避免被当成命令执行。在 PowerShell 里请像上面那样加单引号；传给 cmd 和批处理时，会去掉 `&`、`|`、`%` 等特殊符号。

### 配置文件

所有设置都保存在程序旁边的 `config.json` 里，备份或搬到另一台电脑时，复制这个文件就行。也可以直接手动编辑，允许写注释和多余的逗号。

## 常见问题

<details>
<summary><b>在任务管理器这类窗口上，手势没有反应</b></summary>

<br>

它们以管理员权限运行，普通权限的程序无法操作。在“常规设置”里选择“以管理员身份重启”，或打开“以管理员权限自启”，之后开机不会再弹授权窗口。

以管理员身份运行时，由它启动的命令也会带有管理员权限。

</details>

<details>
<summary><b>手势和某个软件冲突</b></summary>

<br>

在“应用分组与忽略”里把它加入忽略名单，手势就会在那个软件里停用。

</details>

<details>
<summary><b>画到一半不想执行了</b></summary>

<br>

按住不动，停顿约 1 秒，手势就会取消，转为普通的右键拖拽。时长可以在设置里调整。

</details>

<details>
<summary><b>出了问题，去哪里看原因</b></summary>

<br>

打开设置里的“运行日志”。日志文件在 `%TEMP%\MouseGestureZ.log`。

</details>

## 工作原理

程序分成两个：常驻的 `MouseGestureZ.exe` 只负责识别和执行；`MouseGestureZ.Settings.exe` 只在你打开设置时运行，关掉窗口就退出。

```mermaid
flowchart LR
    M([鼠标 / 键盘]) --> I[输入线程<br>识别手势]
    I --> A[执行动作]
    I --> T[绘制轨迹]
    I --> H[绘制提示框]
    S[设置程序] -- 保存并通知重载 --> C[(config.json)]
    C --> I
```

输入处理有自己的线程，画轨迹、写日志、读配置都不会挡住鼠标。

## 从源码构建

需要 Windows 和 [.NET SDK](https://dotnet.microsoft.com/zh-cn/download) 8 或更高版本。

```powershell
git clone https://github.com/ZBound/MouseGestureZ.git
cd MouseGestureZ

dotnet test -c Release

$opt = '-c','Release','-r','win-x64','--no-self-contained','-p:PublishSingleFile=true','-o','publish'
dotnet publish src/MouseGestureZ @opt
dotnet publish src/MouseGestureZ.Settings @opt
```

完成后，两个 exe 都在 `publish` 文件夹里。

<details>
<summary><b>目录结构</b></summary>

<br>

```text
src/
├─ MouseGestureZ/            常驻程序：托盘、输入线程、轨迹和提示框
├─ MouseGestureZ.Core/       手势识别、动作执行、配置
└─ MouseGestureZ.Settings/   设置界面（WPF）
tests/
└─ MouseGestureZ.Tests/      单元测试
```

</details>

---

<div align="center">

遇到问题或有想法，欢迎[提交 Issue](https://github.com/ZBound/MouseGestureZ/issues)。

</div>
