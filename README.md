# QuickWheel · 快捷轮盘

Windows 10/11 x64 的托盘快捷启动轮盘：**按住触发键 → 轮盘出现 → 滑动鼠标选向 → 松开启动/切换**。

- 第一圆盘：自动读取主任务栏的固定项和正在运行的任务栏应用。
- 第二圆盘：可自定义的系统快捷方式（最多 24 项），可在设置里编辑。
- 按住触发键时按左键循环圆盘，按右键或 Esc 取消；显示期间隐藏光标、输入不传给桌面。
- v1.5.0 起是白色通透 iOS 毛玻璃界面：显示前抓取轮盘背后的桌面并做模糊（抓取图只在内存里，隐藏即丢弃），周围只显示图标；中心用鼠标图标提示“切换 / 关闭”；选中图标有约 0.34 秒的弹簧放大、轻微上浮、蓝色光晕和一次性波纹。
- v1.6.0 新增当前用户安装器、干净卸载、旧迁移副本自动清理、日志轮转，以及“关闭 / 普通权限 / 管理员权限”三种开机自启动模式。
- v1.6.1 修复“已运行的应用又被启动一份”：两个圆盘选中目标时，会先查找该应用已有的顶层窗口（包括最小化到任务栏的微信），恢复并置于前台；只有找不到窗口时才启动。即使存在窗口但置前失败，也只报告错误，不再启动第二份。
- v1.6.2 修复切换应用/游戏时的卡顿：窗口枚举、置前等待和毛玻璃抓屏不再同步阻塞 WPF 界面线程（全局低级输入钩子可以持续处理消息）；前景是全屏游戏/全屏视频时跳过桌面抓屏与模糊，直接使用柔和粉蓝渐变玻璃，并跳过打开动画。

![QuickWheel 毛玻璃轮盘](docs/images/wheel-preview.png)

系统快捷方式圆盘：

![系统快捷方式圆盘](docs/images/shortcut-wheel-preview.png)

## 下载与安装

从本仓库的 **Releases** 下载当前版本 v1.6.2：

| 文件 | 用途 |
|---|---|
| `QuickWheel-Setup-v1.6.2.exe` | 当前用户安装器（推荐） |
| `QuickWheel-v1.6.2-win-x64.zip` | 免安装便携版 |
| `SHA256SUMS.txt` | 上述文件的 SHA-256 校验值 |

> **当前发布包没有数字签名。** 从网络下载后，Windows SmartScreen 或 UAC 可能提示“未知发布者”。请先用 `SHA256SUMS.txt` 核对文件，确认来自本仓库 Releases 后再运行；SmartScreen 提示中可点“更多信息 → 仍要运行”。项目不提供自签名证书，也不建议关闭系统安全防护。

### 安装器

- 默认**只为当前用户安装**到 `%LOCALAPPDATA%\Programs\QuickWheel`，不需要管理员权限。
- **不创建桌面快捷方式，也不固定到任务栏**；只在开始菜单创建一个 `QuickWheel` 快捷方式。程序本身常驻托盘。
- 可在安装完成页勾选“启动 QuickWheel（托盘运行）”，也可以之后从开始菜单启动。
- 安装器界面为简体中文，安装过程和卸载过程默认无管理员授权提示。

### 便携版

解压 `QuickWheel-v1.6.2-win-x64.zip` 到纯英文路径（例如 `C:\Tools\QuickWheel`），保持文件夹完整并双击 `QuickWheel.exe`。完整路径包含中文时，程序会把运行文件复制到 `%LOCALAPPDATA%\Programs\QuickWheel\app\` 的 ASCII 副本并自动清理过旧的副本。

## 使用

1. 按住 **CapsLock** 约 0.28 秒（默认值）；短按仍是普通大小写切换。
2. 滑动鼠标选择方向：光标隐藏，移动量累计为虚拟摇杆，推到轮盘边缘即停止累计，停住保持当前高亮。
3. 松开触发键，启动/切换到选中项；**两个圆盘都会先查找已有窗口**，恢复并切到前台（包括最小化到任务栏的微信等应用）；没有匹配窗口时才启动新实例。
4. 轮盘显示期间按 **左键** 切换圆盘，按 **右键** 或 **Esc** 取消。确认、取消或异常退出后光标会恢复并回到出现前的位置。

第一次启动默认开启**普通权限**开机自启动（当前用户 Run 启动项，不请求管理员）。可按需改为管理员权限或关闭，见下文。

## 设置与截图

打开设置：双击托盘里的轮盘图标，或右键托盘图标 →“打开设置…”。设置窗口和快捷方式编辑器使用浅色 iOS 风格界面。

![设置窗口](docs/images/settings.png)

![快捷方式编辑器](docs/images/shortcut-editor.png)

可调整轮盘模式（屏幕居中 · 隐藏光标 / 跟随鼠标）、触发键、长按阈值、中心死区、轮盘半径、开机自启动方式，以及第二个圆盘的快捷方式列表。改动点击“保存设置”后立即生效并写入 `%APPDATA%\QuickWheel\config.json`。

### 开机自启动与权限

| 模式 | 写入位置 | 需要管理员 | 说明 |
|---|---|---|---|
| **普通权限（推荐，全新安装默认）** | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\QuickWheel` | 否 | 登录后以普通权限启动；日常选向足够使用 |
| **管理员权限** | 当前用户任务计划 `QuickWheel Autostart`（ONLOGON + 最高权限） | 保存/修改时可能 UAC | 需要在任务管理器等管理员窗口前台也能呼出轮盘时选择 |
| **关闭** | 移除以上两项 | 存在管理员任务时可能 UAC | 不随 Windows 登录启动 |

三种模式互斥保存；不会改动其它启动项或任务。手动启动仍是普通权限；托盘菜单另有“以管理员身份重新启动…”。旧版仅含 `AutoStart=true` 的配置会自动按管理员模式解释，不会丢失原有自启动；旧版 `AutoStart=false` 按关闭解释。

### 设置编辑器里的快捷方式

默认 8 项：此电脑、回收站、任务管理器、控制面板、设置、终端、PowerShell、设备管理器。每项可改名称、启动目标、参数与图标来源；支持文件浏览、上移/下移、恢复默认，最多 24 项。在编辑器点“确定”只改设置草稿，仍要回主窗口点“保存设置”。

## 隐私与数据

- **不联网、不收集数据、不写遥测、不自动更新。**
- 毛玻璃需要抓取轮盘背后的桌面区域用于本机内存中的模糊合成；该图不落盘、不上传，隐藏轮盘时丢弃。如果系统禁止屏幕抓取，会退化为柔和的粉蓝玻璃渐变。v1.6.2 起，检测到前景是全屏游戏/全屏视频时会主动跳过抓屏与模糊，直接使用该渐变玻璃，避免游戏中的 GPU 读回和额外模糊开销。
- 配置、日志：`%APPDATA%\QuickWheel\`
- 日志约 768 KB 轮转，保留 `quickwheel.log.old` 一个历史文件。
- 便携版或从含中文路径启动时，迁移副本在 `%LOCALAPPDATA%\Programs\QuickWheel\app\`；启动时保留当前和最近一份其他副本，清理更旧的指纹目录。

## 卸载

在 Windows“设置 → 应用 → 已安装的应用”中卸载 QuickWheel（或运行安装目录下的 `unins000.exe`）。卸载器会停止正在运行的 QuickWheel，并清理：

- 安装目录和开始菜单快捷方式（从未创建桌面或任务栏快捷方式）；
- `HKCU\...\Run\QuickWheel` 普通启动项；
- `QuickWheel Autostart` 计划任务（存在才删除；如需权限会按 Windows 正常流程请求 UAC）；
- `%LOCALAPPDATA%\Programs\QuickWheel\app`、`%ProgramData%\QuickWheel\app`、`%PUBLIC%\QuickWheel\app` 下的旧迁移副本。

**默认保留** `%APPDATA%\QuickWheel` 里的配置与日志；如需彻底删除个人设置，可在卸载后手动删除该文件夹。卸载后的详细行为见 [使用说明](docs/使用说明.txt)。

## 系统要求与已知限制

- Windows 10 / 11 x64；目前只在 Windows 11 build 26200、2560×1440、125% 缩放下完整实测，Windows 10 未实测。
- 多显示器 / 混合 DPI、UWP、Windows 10 的任务栏 UIA 结构未完整覆盖；屏幕居中模式固定在主显示器中心。
- 圆盘应用仅显示图标，名称只在中心显示；过长名称会省略，相似图标可能不易区分。
- 现有窗口匹配只枚举可见的顶层窗口（最小化到任务栏的窗口仍可见，会正常恢复）；完全隐藏到托盘且不可见的窗口不会参与匹配，这类程序仍按原逻辑启动，由程序自身的单实例机制决定是否恢复到前台。
- 桌面背景是打开瞬间的模糊快照，不是实时视频。抓屏失败回退和关闭系统动画的实机效果未单独验证。
- 普通权限无法接收发往管理员窗口的全局输入钩子；管理员模式或“以管理员身份重新启动…”用于该场景。以管理员运行时，从轮盘启动的程序可能继承管理员权限。
- 本机 UAC 为管理员直接提权，未在标准 UAC 弹窗环境中实测取消授权；未真实重启 Windows 验证登录触发。
- 设置窗口 1000×900 DIP、编辑器 900×820 DIP，在较小工作区/高缩放下可能超出屏幕。
- 详细限制和 FAQ 见 [docs/使用说明.txt](docs/使用说明.txt)。

## 构建与测试

需要 .NET 8 SDK（实测 8.0.428）和 Inno Setup 6（编译安装器；实测 6.7.4）。发布版自包含 .NET 8.0.34，使用者不需要安装 .NET 或 Inno Setup。

```powershell
# 还原/构建/运行核心测试
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -DotnetPath "C:\Program Files\dotnet\dotnet.exe"

# 生成自包含便携版、Inno Setup 安装器与 SHA256SUMS.txt
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 `
  -DotnetPath "C:\Program Files\dotnet\dotnet.exe" `
  -InnoSetupPath "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
```

输出位于 `dist/`：`QuickWheel-Setup-v<版本>.exe`、`QuickWheel-v<版本>-win-x64.zip`、`QuickWheel-win-x64/` 和 `SHA256SUMS.txt`。版本号统一来自仓库根目录的 [VERSION](VERSION)。

### 端到端自测（会模拟按键/鼠标并打开/关闭资源管理器窗口）

```powershell
# 先退出正在运行的 QuickWheel。默认 CapsLock、阈值 320 ms
.\dist\QuickWheel-win-x64\QuickWheel.exe --self-test docs\verification\my-selftest.json --threshold 320 --include-explorer-launch
# F9、阈值 300 ms
.\dist\QuickWheel-win-x64\QuickWheel.exe --self-test docs\verification\my-selftest-f9.json --hotkey F9 --threshold 300 --include-explorer-launch
```

核心测试、最终 CapsLock/F9 自测、安装/卸载（含受限权限安装、全新默认普通自启动、旧管理员自启迁移、旧副本清理、日志轮转）验证记录保存在本机 `docs/verification/`（不提交进 Git）。UI 预览也可离屏渲染：

```powershell
.\dist\QuickWheel-win-x64\QuickWheel.exe --render-preview out\wheel.png --select 2 --size 840
.\dist\QuickWheel-win-x64\QuickWheel.exe --render-preview out\motion.png --select 2 --motion 0.2 --size 840

# 只测试“恢复并置前已有任务栏窗口”（不启动应用；退出码 0= switched, 2=app not found, 3=no window, 4=failed）
.\dist\QuickWheel-win-x64\QuickWheel.exe --activate-existing "微信"
```

### GitHub Actions

`.github/workflows/build.yml` 在 push / pull request / 手动触发时使用 `windows-latest` + .NET 8 + Inno Setup 构建并测试，上传安装器、便携 zip 和 `SHA256SUMS.txt` 作为工件；推送 `v*` 标签（例如 `v1.6.2`）时会把这些资产附到对应 GitHub Release。没有签名密钥时不尝试签名。

## 目录结构

```
VERSION                     当前版本（发布脚本读取）
src/QuickWheel.Core/        配置、策略、WheelMotion 等纯 .NET 逻辑
src/QuickWheel/             WPF 应用（托盘、全局钩子、轮盘、设置界面）
tests/QuickWheel.Core.Tests/ 核心测试（零第三方测试框架）
installer/                  Inno Setup 脚本、卸载清理脚本、中文语言文件
scripts/                    build.ps1 / publish.ps1
docs/                       使用说明与界面截图
.github/workflows/          GitHub Actions 构建/发布流程
```

## 代码签名

当前 v1.6.2 的安装器和 exe **未进行数字签名**。发布时会提供 `SHA256SUMS.txt`，请以校验值为准。项目计划在仓库公开并满足条件后申请 [SignPath Foundation](https://signpath.org/) 的免费开源代码签名；在真正拿到受信任签名之前，不会把发布包描述为已签名，也不会分发自签名证书。签名相关流程见 [SECURITY.md](SECURITY.md)。

## 许可

[MIT](LICENSE)。欢迎通过 Issue 报告问题；安全问题请按 [SECURITY.md](SECURITY.md) 私下报告。
