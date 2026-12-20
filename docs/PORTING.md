# 移植验收表

基线：[LinoBrowser 6350d403](https://github.com/the-lino/LinoBrowser/tree/6350d4030cf241f60efd526d4f69f75fe7427d5c)（历史基线；当前目标见 [v1.3.0 对齐清单](reference/UPSTREAM-1.3-PARITY.md)）。[逐项原版验收门槛](reference/UPSTREAM-PARITY-GATES.md) 和 [视觉基线](reference/VISUAL-BASELINE.md) 区分原作者发布的 macOS 实图和源码量取的布局；旧版原图不能冒充当前 Windows 的实拍。

## Windows 实现取舍

- C# / .NET 10，使用 WPF 原生窗口承载控件和 WebView2。采用 WPF 而不是 WinUI 3，是为了让这份自定义界面可以在当前 Linux 构建机上编译完整的 Windows 原生窗口和 XAML，也避免把界面做成一个套壳网页。边框、窗口命令与系统 DPI 走 Windows 路径；不仿造红绿灯。
- WebView2 使用 Chromium，原版用 WebKit。因此网页兼容、渲染、系统播放和登录组件只能逐项在 Windows 验证，不承诺两种内核行为完全一致。
- 每个 Space 分离浏览器数据目录；浏览、收藏及会话数据使用 SQLite。便携版不访问系统代理设置、证书信任库或其它浏览器的凭据。
- Lino Agent 的传输是当前 Windows 用户的本地命名管道。MCP 通过标准输入输出接入，不为浏览器打开远程控制端口。

## 验收重点

| 项 | 验收动作 |
| --- | --- |
| 外壳 | 对照原版检查浅色、深色、空白首页、弹出搜索框、窄侧栏；检查 Windows 窗口按钮和多 DPI |
| 浏览 | 导航、前进后退、刷新、同站点新窗口、多标签、切换后页面状态、重启恢复 |
| Space | 两个 Space 打开同一站点时，Cookie/存储不混用；代理隔离时核对直连和失败行为 |
| 本地数据 | 收藏、历史、下载和搜索设置可查看，退出后保留，删除动作只作用于明确对象 |
| 浏览器安全 | 网站触发的外部导航、权限提示、下载目标路径及错误提示；不静默放行证书错误 |
| 产品边界 | 将当前实测能力和仍待实现/待 Windows 实测的项目分开，不用空菜单当成功 |

## 当前可交付范围

- 原生首页、设置、侧栏标签、搜索浮层、首次配置和 Windows 窗口控件；Space、收藏、固定标签、独立首页快捷方式及重启恢复。
- WebView2 真正接管网页、导航、弹窗、查找、媒体全屏、图标和下载；各 Space 使用独立浏览数据目录。隐私窗口不写入普通历史，用户主动保存的文件除外。
- 本地书签和历史保留独立资料库窗口，可导入明确选择的文件；下载统一从浏览器侧栏进入，提供当前 Space 的搜索、进度与原生暂停／恢复／取消；通过设置启用的本机 Agent CLI/MCP，默认只读。另有默认关闭的标签切换请求，仅对前台非隐私窗口当前 Space 的已加载标签有效，每次由用户确认。
- 原生侧栏可固定或临时浮出；右侧栏布局可显示 [浮动地址栏](reference/FLOATING-ADDRESS-BAR.md)。媒体卡可停靠或浮动，并提供可选的视频预览，不等同于系统 Picture-in-Picture。
- [网络与隐私](PRIVACY-NETWORK.md)：固定浏览器代理、离线网络规则与有限的站点样式过滤不是原版完整过滤／隧道引擎。未实现原版完整脚本规则、集成 sing-box 或设备身份模拟。Agent 不支持网页脚本、表单操作或后台导航。
- Windows 安装引导已采用 Velopack。另有独立的 [签名更新验证模块](WINDOWS-UPDATE-TRUST.md)，未接入浏览器，无自动更新、可信公共 feed 或签名发布。二者不是一回事。

## 验证边界

Windows CI 的离线阶段执行 Core、导入、窗口状态、Agent、隐私、快捷键、搜索、侧栏、下载、更新信任及媒体脚本回归，之后仅编译 Chrome／Engine／WindowSessions／Agent 四个原生验收程序。下载和签名更新信任可单独复跑：

```sh
dotnet run -c Release --project tests/Lino.Downloads.Checks
dotnet run -c Release --project tests/Lino.UpdateTrust.Checks
```

Windows 交互验收应在装有 WebView2 的 Windows 11 桌面运行 `./scripts/test-windows-native.ps1 -AgentExe <lino-agent.exe>`，并按视觉基线另做 100%／150% DPI、亮暗主题和原版对照截图。编译通过不代表已验证 Windows 网页渲染、代理故障、焦点和观感；没有 Windows 运行证据的项目继续保持待验收。
