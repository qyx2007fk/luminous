# Luminous 流光壁纸 3.0

Luminous 在本机使用系统桌面图层播放壁纸。全部素材随应用提供，运行时无需联网、账号或服务器。

## 使用

- **macOS 12 及以上**　解压后将 Luminous 拖进「应用程序」。通用包适用于 Apple 芯片与 Intel。构建脚本使用 ad hoc 本地签名，未做 Apple 公证。若系统拦截，可在首次尝试打开后前往「系统设置 → 隐私与安全性」确认打开。
- **Windows 10 / 11**　解压 `Luminous-3.0-Windows-Installer.zip` 后，直接双击 **`Install-Luminous.bat`** 启动图形化一键安装向导（免管理员权限，自动安装、创建桌面与开始菜单快捷方式、注册系统卸载入口并启动程序；也可勾选顺便在桌面生成绿色便携包）。建议 Windows 10 22H2 或 Windows 11，.NET Framework 4.7.2 及以上。动态场景与视频功能需要系统已安装 Microsoft Edge WebView2 Runtime。发布包未签名。
- **全格式本地导入**　在「壁纸库」选择内置场景，或点击「＋ 导入壁纸」导入本地 **4K60 视频**（`MP4 / MOV / WebM`，最大 512 MB）、**多文件 Web 场景包**（`ZIP` 或含 `index.html` 的目录，最大 256 MB）、**单文件 HTML**（最大 64 MB）或 **静态图片**（`JPG / PNG`）。
- **全新「场景」动态参数面板**　支持实时为动态场景与视频壁纸开启**极简时钟**、切换 5 种**电影调色**（原色 / 暖金 / 青橙 / 冷雾 / 暗夜）与调节**暗角聚焦**；第三方或自定义场景可通过 `luminous:schema` 协议声明专属参数控件，编辑器将自动渲染原生滑块、开关与选项并持久保存。
- 「动效」提供 12 种叠加粒子，可调速度和强度。精选 6 套高精细度动态 HTML 预设壁纸（夏夜花火、暖阳和室、雪夜森境、星际黑洞、暮海波光、极境极光），默认纯净沉浸、60 FPS 流畅播放、零闪烁平滑切场。
- 「鼠标」可选择星尘、霓虹、涟漪、花火，设置轨迹大小、长度和视角跟随幅度。
- 「光照」中点击预览图添加固定光源，每张最多 4 盏，可调整色调、强度、范围与整画面亮度。
- 点击右上角「设置」（macOS 亦支持 `⌘,` 或菜单栏入口，Windows 亦支持系统托盘入口）可调节**目标帧率**（`30 / 60 / 120 FPS`）、**渲染画质**（`0.75× / 1.0× / 1.5× / 2.0×`），并新增**全屏应用或游戏自动暂停**（状态栏显示「专注暂停」）、**开机登录后台静默自启动**、**低电量自动暂停**、**隐藏编辑器暂停预览**与**启动时自动恢复桌面壁纸**。
- 点击「应用到桌面」在所有显示器上播放同一场景。关闭编辑器后壁纸继续运行。可从 Mac 菜单栏或 Windows 系统托盘重新打开、暂停、恢复系统桌面或退出。

## 零拷贝离线引擎与场景协议

- **macOS**：采用 `AVQueuePlayer` + `AVPlayerLooper` 硬解播放原生视频壁纸（MP4 / MOV），采用 `WKURLSchemeHandler`（`luminous-host://` 与 `luminous-scene://`，支持 HTTP Range 206 流式分片）零拷贝离线加载多文件 Web 场景包与 WebM 视频，彻底解除 Base64 体积限制。
- **Windows**：采用 WebView2 虚拟主机映射（`https://luminous.host/` 与 `https://luminous.scene/`）零拷贝离线加载多文件 Web 场景包与硬解视频，完全阻断外网请求。
- **场景参数协议**：场景页面可通过 `parent.postMessage({ type: 'luminous:schema', interactive: true, controls: [...] }, '*')` 声明交互需求与控件清单，并监听 `luminous:props` / `luminous:config` / `luminous:pointer` / `luminous:pause` 消息实时响应。

## 实现与构建

macOS 使用 AppKit、AVFoundation、Core Animation 与 WebKit。Windows 使用 WPF、WebView2 与 Explorer 桌面层，兼容 Windows 10 与 Windows 11 24H2 / 26H2 桌面布局。

从源码根目录构建即可，素材已包含在 Assets 中。

- Mac 安装含 macOS SDK 和 Swift 5.7 或更新版本的 Xcode 工具后运行 `bash Mac/build.sh`。
- Windows 可直接双击安装包中的 `Install-Luminous.bat`（或运行 `.\Windows\Install.ps1`）进行图形化一键安装；如需仅打包绿色便携版，可在 PowerShell 中运行 `.\Windows\build.ps1`。
- Windows/WebView2 包含 Microsoft.Web.WebView2 SDK 1.0.3537.50 的 .NET 组件和对应架构加载器。许可证和说明见该目录的 LICENSE.txt 及 NOTICE.txt。
