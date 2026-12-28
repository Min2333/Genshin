# 同屏 v1.7.6

Windows 屏幕共享工具。每位成员可同时开屏和观看一名队友。画面采用 H.264，开启共享声音时另发 Opus 音轨。客户端把媒体上传到自建 LiveKit SFU，由服务器分发。网关处理入场、信令和备用媒体连接。使用此版本时，SFU 可以读取媒体内容。

本仓库包含可审查的源码、测试和构建脚本。客户端的测试地址取自文档保留网段，证书指纹为占位符。仓库不含线上配置、队伍密钥、现成安装包、第三方 SDK 二进制或 Oopz 原程序。

## v1.7.6 连接修复

v1.7.5 在新版 WebView2 上可能出现 N6 或 N13。网络检查显示 ICE 已连通，客户端却丢弃了采用 [DTLS 1.3 统一报头](https://www.rfc-editor.org/rfc/rfc9147.html#figure-3) 的加密数据报，导致音视频握手超时。四条线路现在会识别这种报头并原样转发。网卡、端口、来源进程和目标地址限制保持不变。无需降级浏览器或新增公网端口。

- 网络诊断增加 WebView2 内核主版本、各连接的 ICE 和 DTLS 状态。记录是采样时的快照，刚连接成功时，握手状态有时会晚一次更新。以实际收发和本次进房结果为准。
- 三人同时开屏时，前四秒留给带宽估算，避免刚建立连接就降低分辨率。持续过载仍会触发调节。
- 在 Windows 上用两个独立客户端和合成画面、声音，经同一台 SFU 交叉验证。旧版在内核 159 上复现超时。修复后，内核 159 通过主线双向音视频和 8443 断开重开测试。其他网络和设备仍需分别验证。

| 目录 | 内容 |
| --- | --- |
| `client/` | Windows 桌面程序、采集、安装与连接管理 |
| `client/app/` | WebView2 界面、观看和共享逻辑、离线测试 |
| `client/direct/` | Go 媒体传输进程及其单元测试 |
| `server/` | Ubuntu 网关、LiveKit 配置模板与本地测试，见[服务端说明](server/README.md) |
| `licenses/` | WebView2 和 LiveKit 客户端的上游许可文件 |

## 先跑基础测试

在仓库根目录打开 Windows PowerShell，确保 Node.js、Python 3.11 或更新版本及 OpenSSL 可用。Windows 可使用 Git for Windows 自带的 OpenSSL。测试只访问回环地址，无需 Oopz、真实队伍信息、云主机或已下载的 SDK。

```powershell
.\client\Test.ps1
```

其他平台可分别运行 `node client/app/tests/dynamic.cjs`、`node client/app/tests/sfu-client.cjs --stub` 和 `python3 server/test_gate.py`。这组测试覆盖自适应策略、模拟房间、网关鉴权、TLS 和转发协议。真实采集、硬件编码及跨网质量需要两台 Windows 电脑另测。

## 还原依赖

完整构建需要 Windows x64、Windows PowerShell 5.1、.NET Framework 4.8 及其 64 位 C# 编译器、系统 WinMetadata、Go 1.26 或更新版本。运行桌面程序需要 WebView2 Runtime。版本以 `client/app/version.js` 为准。

首次联网时可执行以下命令。Python 脚本只下载缺少的指定版本压缩包，Go 模块由 `go.mod` 和 `go.sum` 约束。

```powershell
python -X utf8 client/restore.py --download
Push-Location client/direct
go mod download
Pop-Location
```

离线还原时，将以下两个原始包放到根目录的 `artifacts/`，预先准备好 Go 模块缓存，再执行 `python -X utf8 client/restore.py`。

- `microsoft.web.webview2.1.0.2903.40.nupkg` 来自 NuGet
- `livekit-client-2.26.3.tgz` 来自 npm

也可通过 `--webview` 和 `--livekit` 指定本地文件。`--livekit` 还支持已解压的同版本 npm 包目录。`client/deps.lock.json` 记录 WebView2 压缩包 SHA-256、npm 包 SHA-512 完整性值，以及各用到文件的 SHA-256。已解压模式核对包名、版本和文件摘要。`python -X utf8 client/restore.py --check` 只核验已还原文件。构建脚本默认不下载依赖。

## 验证构建

```powershell
.\client\Build.ps1 -Verify
.\client\Test.ps1 -Full
```

第一条命令生成 `client/check.exe`，使用随机测试数据和示例地址。第二条包含验证构建，并增加带实际 SDK 的模拟房间和本地桥接测试。安装覆盖与回滚可另跑 `.\client\Test.ps1 -InstallerFixture`。该测试用合成的旧版本和模拟页面，在测试目录创建临时快捷方式，并在当前用户注册表使用独立测试协议。请勿将验证包发给队友。

## 仅维护者使用的正式构建

1. 按[服务端说明](server/README.md)在根目录 `private/` 下准备 `team.bin` 和 `SfuEndpoint.cs`，从受信任的服务器控制台核对证书指纹。保留 `client/SfuEndpoint.cs` 的测试占位值。
2. 运行 `.\client\Build.ps1 -Release`。构建脚本检查配置格式、依赖和嵌入资源，生成 `client/同屏.exe`。如需再次核验可运行 `.\client\Inspect.ps1 -File .\client\同屏.exe -Release`。
3. 只将验证后的安装包私发给授权队友。**安装包内含队伍密钥，拿到它的人可以进入同一个房间。** 不要提交 `private/`、构建产物、诊断报告或密钥。发布前核对待提交文件清单和内容。

## 第三方许可

Microsoft.Web.WebView2 1.0.2903.40 的 [LICENSE](licenses/WebView2-LICENSE.txt) 和 [NOTICE](licenses/WebView2-NOTICE.txt)、LiveKit Client 2.26.3 的 [Apache 2.0 许可证](licenses/LiveKit-Client-LICENSE.txt) 以及 [Go 运行时与依赖许可](client/Media-licenses.txt) 随仓库提供。服务端另行安装官方 LiveKit Server。上游许可仅适用于相应组件。本项目自有代码未另授开源许可。
