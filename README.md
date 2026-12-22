<div align="center">
  <img width="112" height="112" src="src/Lino.Windows/Assets/Lino.png" alt="Lino Browser logo">
  <h1>Lino Browser for Windows</h1>
  <p>轻量、原生、低干扰的 Windows 11 浏览器。</p>
  <p>
    <a href="https://github.com/WEP-56/Lino-Windows/releases/latest">下载 Windows 版</a>
    ·
    <a href="https://github.com/the-lino/LinoBrowser">上游 macOS 版</a>
  </p>
</div>

<p align="center">
  <a href="https://github.com/WEP-56/Lino-Windows/releases/tag/v0.1.15"><img src="https://badgen.net/badge/Release/v0.1.15/brightgreen" alt="Release v0.1.15"></a>
  <a href="https://www.microsoft.com/windows/windows-11"><img src="https://badgen.net/badge/Windows/11%20x64/blue" alt="Windows 11 x64"></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://badgen.net/badge/.NET/10/purple" alt=".NET 10"></a>
  <a href="https://developer.microsoft.com/microsoft-edge/webview2/"><img src="https://badgen.net/badge/Engine/WebView2/blue" alt="WebView2"></a>
  <a href="LICENSE"><img src="https://badgen.net/badge/License/GPL-3.0/green" alt="GPL-3.0"></a>
</p>

## 概述

Lino Browser for Windows 是 [Lino Browser](https://github.com/the-lino/LinoBrowser) 的非官方 Windows 移植版，采用 C#、WPF 与 Chromium WebView2 构建。保留 Lino 简洁的侧边栏、浏览空间和隐私体验，以 Windows 11 原生设计实现低干扰、轻量的日常浏览。

- 下载：[最新正式版](https://github.com/WEP-56/Lino-Windows/releases/latest)
- 当前版本：`0.1.15`
- 最新预览版：[v0.1.17 Preview](https://github.com/WEP-56/Lino-Windows/releases/tag/v0.1.17) · [扩展使用与兼容说明](docs/CONTROLLED-EXTENSIONS.md) · [新版新标签页](docs/reference/HOME-LAUNCHER.md)
- 升级提示：此版本不自动迁移旧版收藏和书签，请在升级前另存需要的网址。
- 平台：Windows 11 x64
- 原项目：[the-lino/LinoBrowser](https://github.com/the-lino/LinoBrowser)（macOS）

## 界面预览

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/lino-windows-dark.png">
    <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/lino-windows-light.png">
    <img width="100%" src="docs/screenshots/lino-windows-light.png" alt="Lino Browser for Windows 实机界面预览">
  </picture>
</p>
<p align="center">
  <a href="docs/screenshots/lino-windows-light.png">浅色主题实拍</a>
  ·
  <a href="docs/screenshots/lino-windows-dark.png">深色主题实拍</a>
</p>

## 下载与安装

| 版本 | 下载 | 说明 |
| --- | --- | --- |
| 安装版 | [Setup.exe](https://github.com/WEP-56/Lino-Windows/releases/download/v0.1.15/Lino-Windows-x64-Setup.exe) | 首次安装时选择目录，保留已安装版本的原路径 |
| 便携版 | [Portable.zip](https://github.com/WEP-56/Lino-Windows/releases/download/v0.1.15/Lino-Windows-x64-Portable.zip) | 解压后运行 `LinoBrowser.exe` |
| 其他文件 | [SHA-256 校验](https://github.com/WEP-56/Lino-Windows/releases/download/v0.1.15/SHA256SUMS.txt) · [对应源码](https://github.com/WEP-56/Lino-Windows/archive/refs/tags/v0.1.15.zip) | 验证下载文件，查看该版本的源代码 |

- 系统要求：Windows 11 x64、[Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)；发布包包含 .NET 运行时，无需另外安装 .NET SDK。
- 本项目是未签名的非官方移植版，首次运行可能触发 Windows SmartScreen 提示。请从本仓库 Releases 下载并核对校验值。
- 便携版与安装版共享当前 Windows 用户的浏览器数据目录，并非互相隔离的配置。当前没有自动更新功能，更新请手动下载新版本。
- 安装目录、自定义路径与升级说明：[Windows 安装指南](docs/WINDOWS-INSTALL.md)。

## 亮点

- **原生 Windows 界面**：Fluent 控件、深浅主题、系统窗口管理与可固定或浮出的侧边栏；可使用紧凑的居中地址栏。
- **浏览空间（Space）**：隔离 Cookie 与网站存储；支持独立的标签、收藏、固定标签和浏览偏好。
- **代理与网络**：按 Space 选择固定代理，管理命名节点、域名直连例外、订阅导入及手动刷新；可按需获取验证过的 sing-box，使用受支持的 VLESS、VMess、Shadowsocks、Trojan、Hysteria2、HTTP/SOCKS5 路由和部分双跳组合。
- **隐私与广告过滤**：独立的网站语言与时区设置、固定代理出口时区选项、可选的 WebRTC 防泄漏、网络规则、元素隐藏及有限的内置 Scriptlets。
- **AI Agent 接口**：本机 `lino-agent` CLI 与 stdio MCP 服务。经用户授权后读取当前页面的有限可见内容，执行受支持的点击、填写、选择、滚动与导航操作，连接可撤销。
- **标签管理与性能**：跨应用链接拖入侧栏/地址栏、标签排序、分离与合并（同一配置与 Space）；自动休眠后台标签，悬停显示网页预览及相关浏览器进程的真实内存占用。
- **浏览与数据管理**：搜索引擎自定义、地址建议、原生新标签页（预览版）、快捷方式、书签、历史记录、导入、页内查找及下载管理。
- **密码与媒体**：WebView2 保存/自动填充、按 Space 隔离的本地密码库；媒体卡片、悬浮播放器、受支持站点的媒体控制及原生视频画中画。

Windows 版使用 Chromium 而非 macOS 版的 WebKit。完整设备指纹模拟、部分代理组合与 Scriptlets、实体认证器/Windows Hello 的完整验证、真实透明菜单及签名自动更新仍未全部对齐。详见 [功能对齐与验证范围](docs/reference/WINDOWS-PARITY-STATUS.md)。

## 快速开始

本地开发需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 与 WebView2 Evergreen Runtime。

```powershell
git clone https://github.com/WEP-56/Lino-Windows.git
cd Lino-Windows
dotnet run --project src/Lino.Windows/Lino.Windows.csproj
```

构建自包含的 Windows x64 目录：

```powershell
./scripts/build-windows.ps1 -Runtime win-x64
```

## 开发与文档

| 文档 | 内容 |
| --- | --- |
| [移植验收表](docs/PORTING.md) · [上游 v1.3.0 对齐清单](docs/reference/UPSTREAM-1.3-PARITY.md) | Windows 移植取舍、功能与验证边界 |
| [网络与隐私](docs/PRIVACY-NETWORK.md) · [Scriptlets](docs/SCRIPTLET-SUBSET.md) · [代理时区](docs/PROXY-TIMEZONE.md) | 网络、隐私和过滤范围 |
| [Agent CLI / MCP](src/Lino.Agent/README.md) | 本机 Agent 接入、授权及支持操作 |
| [标签性能](docs/PERFORMANCE.md) · [本地密码库](docs/LOCAL-PASSWORD-VAULT.md) · [本地资料库](docs/LOCAL-LIBRARY.md) | 功能使用与边界 |
| [Windows 原生验证](docs/WINDOWS-CI.md) · [安装指南](docs/WINDOWS-INSTALL.md) · [更新信任](docs/WINDOWS-UPDATE-TRUST.md) | 构建、原生测试与打包 |

## 许可证与致谢

Lino Browser for Windows 采用 [GPL-3.0](LICENSE) 许可证，基于 [the-lino/LinoBrowser](https://github.com/the-lino/LinoBrowser) 移植；上游 Lino 是 [Ora Browser](https://github.com/the-ora/browser) 的修改版分支。保留原项目的应用图标与开源归属。本项目未获原作者背书，不代表官方 Windows 发行版。

第三方库分别遵循其原有许可证，详见 [上游及第三方归属](UPSTREAM-NOTICES.md) 和 [Windows 版依赖许可](licenses/WINDOWS-NOTICES.md)。
