# Lino Browser for Windows

Lino Browser 的非官方 Windows 移植。以 [LinoBrowser macOS 源码](https://github.com/the-lino/LinoBrowser/tree/6350d4030cf241f60efd526d4f69f75fe7427d5c) 为基线。界面以真实原版与 Swift 源码为参照，窗口控制沿用 Windows 的位置和行为。

## Windows

解压便携包，运行 `LinoBrowser.exe`。需要 Windows 11 x64 和 [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。包内包含 .NET 运行时，不需要另装 .NET SDK。项目在本地应用数据目录保存浏览器配置，解压目录不是个人浏览器数据目录。

## 源码构建

使用 .NET 10 SDK。项目以 WPF 承载原生外壳和 WebView2 网页；不把应用界面塞进 HTML。开发版本在 Windows 上运行：

```powershell
dotnet run --project src/Lino.Windows/Lino.Windows.csproj
```

生成与验收包相同布局的 Windows 文件：

```powershell
./scripts/build-windows.ps1 -Runtime win-x64
```

跨平台 Core、页面地址解析、配置及持久化的离线验证可以在安装 SDK 的机器执行。编译 Windows PE 和 WPF 资源不代表已在 Windows 上验证渲染或网站兼容。

## 来源与许可

原版 Lino Browser（由 Ora Browser 派生）及本移植使用 GPL-3.0。保留原许可、归属及第三方说明，参见 [LICENSE](LICENSE) 与 [上游第三方声明](UPSTREAM-NOTICES.md)。Windows 版使用上游 Lino 应用图标。本项目未获得原作者背书，不冒充官方 Windows 发行版。macOS 与 Windows 渲染核心不同，细节以 [移植验收表](docs/PORTING.md) 为准。

## Windows 预发布

[Releases](https://github.com/WEP-56/Lino-Windows/releases) 提供 Setup 安装程序、Portable 免安装包及 SHA-256 校验文件。此 Windows 移植是非官方试用版，未签名，不提供自动更新；需要 Windows 11 x64 和 WebView2 Evergreen Runtime。免安装包也会使用当前 Windows 账户的 Lino 浏览器数据目录；匹配的 GPL-3.0 源码可从发布标签下载。

发布维护者在 GitHub Actions 手动运行 **Windows preview release**。默认仅在托管 Windows runner 构建，并验证解压与安装；仅显式选择发布才会把该次验证通过的产物上传为预发布，无需在用户电脑构建或运行。

后续 Windows Setup 构建将提供安装目录选择：首次安装可浏览或填写完整路径并明确确认；已安装版本保留原路径升级。如需迁移请先卸载再安装到新路径。Portable 不变，详见 [Windows 安装说明](docs/WINDOWS-INSTALL.md)。

## Windows CI

在 Actions 中查看 **Windows proxy and Agent validation**。每次推送 `main`
或提交 PR，会检查配置、实际 Windows 用户级命名管道与 MCP stdio，并尝试在
Windows runner 上用合成网页验证正式 WebView2 的分 Space 代理及 Agent 审批。
日常 CI 只运行测试，不上传便携包、不创建 Release；发布需使用上面的独立手动流程。

两组验证分别报告。没有可用桌面或 Evergreen Runtime 不代表原生测试通过；
托管 runner 也不代表已验证真实 Windows 11 的云母、DPI 或鼠标手感。
代理原生测试当前覆盖固定路由与失败边界，不代表用户名密码认证、订阅或
原版全部协议已实现。Agent 测试也不等于原版的连接管理与工作空间选择已齐全。
