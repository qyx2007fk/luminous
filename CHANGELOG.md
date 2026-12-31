# Luminous 更新日志

本文件记录 Luminous 面向用户的主要版本变更，最新版本在前。

## [未发布]

### 修复（Windows）

- **动态壁纸设为锁屏后只显示静态画面**：
  - 锁定会话（Win+L / 动态锁 / 自动锁定）时，若当前锁屏来自动态壁纸，Luminous 会注册 `Luminous.scr` 安全屏保并在锁定后主动发送 `SC_SCREENSAVE` 立即触发（不依赖锁屏空闲计时器，失败时自动重试）：在锁屏画面之上按原生分辨率、全显示器实时播放 WebGL / 2.5D / HTML / 视频动画，不再只是单张离屏静帧。
  - 首次启用前自动记录用户的 `SCRNSAVE.EXE / ScreenSaveActive / ScreenSaveTimeOut / ScreenSaverIsSecure`；解锁、退出应用、切换到静态锁屏或还原原系统锁屏时立即恢复，应用异常退出后下次 `/s` 或启动主程序也会自愈还原。
  - 保留原有 WinRT 高清静帧锁屏作为登录界面（LogonUI 安全桌面）与静态壁纸 / 本地图片的兜底方案；静态图片仍即时生效。
  - 构建、安装与便携包新增 `Luminous.scr`；卸载脚本会删除锁定标记并还原原屏保设置。
  - 动态锁屏需要 Luminous 主程序在后台运行；安全登录界面本身仍由 Windows 绘制静态背景，第三方动画无法覆盖该安全桌面。
  - 新增 `Lockscreen\dynamic.log` 生命周期日志（注册、触发、屏保启动/退出、解锁还原），便于排查锁定后仍为静态的情况。
  - 修复 `LockScreenManager` 静态字段初始化顺序：`Shared` 早于 `StateSerializer` / 日志锁初始化，应用重启后读取锁屏状态会失败并回退为空状态，导致已保存的动态锁屏场景丢失。
  - 优化锁屏鼠标交互：纯鼠标移动不再立即把锁屏永久留在静态画面；若 Windows 已退出安全屏保，指针停止约 1 秒后会自动重新拉起动画（纯鼠标移动且屏保桌面仍前置时则直接保持动画）。点击或按键仍会退出屏保并停止自动恢复，以免遮挡登录界面；退出原因写入 `screensaver.exit` 供监控使用。需要动画恢复后再次点击才能进入登录界面。

## [3.3] - 2026-12-25

### 新增（macOS & Windows）

- **macOS & Windows 双端独立锁屏壁纸支持**
  - **桌面（动态交互）** 与 **锁屏（高清静帧）** 现在可分别设置互不干扰，支持一键同步或完全独立配置（macOS 利用独立动态桌面图层与系统锁屏镜像机制；Windows 通过免管理员权限的原生 WinRT `Windows.System.UserProfile.LockScreen` 接口直接更新系统锁屏，不改动底层系统桌面壁纸）。
  - **支持全部壁纸类型截取高清原生分辨率锁屏帧**：
    - **内置 14 套 WebGL / 2.5D 旗舰场景 & 自定义 HTML / 场景包 / 2.5D 活体照片**：后台自动以主屏原生分辨率离屏渲染一帧干净画面（macOS 基于 `WKWebView`，Windows 基于 `CoreWebView2.CapturePreviewAsync`，自动隐藏时钟与音乐胶囊，避免冻结的旧时间与曲目遮挡系统锁屏时钟），并保留当前主题色、亮度、暗角与点光源设定。
    - **本地 4K 视频（MP4 / MOV / WebM）**：macOS 通过 `AVAssetImageGenerator` 直接抽取当前播放时刻原生高分辨率关键帧；Windows 离屏跳转至当前播放时刻并通过 WebView2 截帧（附带 Shell 高清缩略图降级与电影调色/暗角合成）。
    - **静态图片与任意本地相册图片**：支持直接从本地选择 `PNG / JPG / HEIC / WebP / TIFF`（Windows 另支持 `BMP`）图片设为锁屏，自动修正 EXIF / WIC 方向并独立保存副本。
  - **编辑器 & 托盘快捷入口**：主界面底部新增 **`锁屏壁纸 ▾`** 下拉菜单，macOS 菜单栏托盘与 Windows 系统托盘菜单均新增 **`锁屏壁纸`** 快捷入口，支持「将当前壁纸/桌面设为锁屏」「从本地选图设为锁屏…」「同时应用到桌面与锁屏」「还原原系统锁屏」。
  - **自动同步选项与原锁屏无损备份**：设置面板新增「应用桌面壁纸时自动同步锁屏壁纸」开关；首次修改前自动备份原有系统锁屏（macOS 记录各显示器原壁纸路径；Windows 同时备份 `OriginalImageFile`、原锁屏图像流字节及 Windows 聚焦/幻灯片模式状态），随时支持一键无损还原；每次更新自动写入唯一文件名并清理旧缓存文件。

### 壁纸美工与内容升级

- **新增 2 套视听旗舰内置动态壁纸（全库扩充至 14 套）**：
  - **《深海·荧光水母》**（`12.html`）：午夜深海火山拱门峡谷定制摄影级底图 + 柔边羽化水下月光丁达尔光束 + 3 层景深 7 只实时物理脉动半透明荧光水母（渐细丝绸触须、鼠标靠近发光避让、点击荧光浮游爆裂与音频呼吸律动，内置 4 套深海荧光配色）。
  - **《霓虹·赛博雨巷》**（`13.html`）：午夜赛博雨巷定制实景底图 + 零循环预烘焙噪声单 Pass WebGL 着色器（透视湿路霓虹水波折射、路面雨滴涟漪环、三层视差斜雨丝、巷口飘散蒸汽与音频/点击驱动霓虹脉冲，全路径防 Windows ANGLE / D3D11 NaN，内置 4 套光影氛围）。
- **《声浪·极境星环》视觉与性能重构**（`2.html`）：升级为离屏预烘焙深空双星云底图、精密星轨刻度环、轨道流光节点与预渲染星尘精灵，彻底消除逐帧径向渐变分配与暂停时残留时钟定时器，严格遵守《壁纸性能规范》，并同步更新 `t2.jpg`、`t12.jpg`、`t13.jpg` 高清封面。

### 修复（Windows）

- **2.5D 活体照片与视频页 WebView2 消息桥接**：为 `Assets/photo.html` 与 `Assets/video.html` 补齐 `window.chrome.webview` 原生消息监听并跳过隐藏音乐胶囊的均衡器 DOM 写入，修复 Windows 下 2.5D 活体照片鼠标视差/音频律动及视频音乐胶囊频谱未生效的问题。
- **Windows v3.3 版本元信息与运行时缓存修复**：同步 `Windows/AssemblyInfo.cs`、`Windows/Luminous.manifest` 与 `Windows/Install.ps1` 版本号至 `3.3`（`3.3.0.0`），并修复 `LocalPage.EnsureRuntimeExtracted()` 在首次提取失败时提前缓存目录的问题。

## [3.2.6] - 2026-12-24

### 性能优化

- **《星际·黑洞视界》零循环精确广义相对论 LUT 重构（着色器开销降低约 90%）**
  - 利用史瓦西黑洞的球对称性，在页面初始化时一次性通过四阶龙格-库塔（RK4）求解精确空测地线方程 $d^2u/d\phi^2 = 1.5u^2 - u$，烘焙为 `512×256` 测地线查表纹理与 `1024×1` 光子环/偏折查表纹理（启动仅耗时约 28 ms），**片元着色器逐像素步进循环从 88 步降至 0 步**。
  - 将原吸积盘 36 次过程哈希噪声替换为启动时一次性生成的 `256×256` 四通道无缝 FBM 纹理（每交点仅 3 次硬件双线性采样），远场星区采用浮点级解析爱因斯坦引力偏折。
  - 将相机正交基与 4 套星域调色盘提升至 JS 每帧/切主题更新一次的 uniform，移除片元着色器全部动态主题分支与非整数 `pow()`（完全免疫 Windows ANGLE / D3D11 NaN），同时完整遵守 `WALLPAPER_PERFORMANCE.md`（`maxFps`、`paused`、`document.hidden`、`depth:false`、错误上报与 Retina 原生 PPI）。
  - 同画质本地 OpenGL 实测单帧渲染耗时由 `13.597s` 降至 `1.366s`（**提速约 10×**），完整保留上下引力透镜光弧、丝绸状旋转吸积盘与 3D 鼠标环绕视角。

## [3.2.5] - 2026-12-24

### 新增

- **Windows 系统托盘菜单焕新**
  - 左键单击系统托盘图标打开全新的 WPF 自绘菜单，旧版 WinForms 右键菜单已移除。
  - 自动跟随 Windows 浅色 / 深色主题；头部显示当前状态（未应用 / 已暂停 / 运行中），并提供「打开主界面」「设置」「暂停 / 继续播放」「恢复系统桌面」「退出 Luminous」等入口。
  - 按通知区域光标位置在多显示器间正确定位，支持点击外部或按 `Esc` 关闭，并带图标、悬停 / 按下 / 键盘焦点状态与淡入动效。

### 性能优化

- **Windows 音频响应场景降耗**
  - 隐藏的音乐胶囊不再逐帧写入均衡器 DOM，避免 Windows 上反复刷新模糊图层。
  - 音频与指针高频遥测改用 WebView2 原生消息（`PostWebMessageAsJson`）传递，替代逐帧 `ExecuteScriptAsync` 脚本求值。
  - 《声浪·极境星环》用分层光晕描边替代逐帧 `shadowBlur`。
- **内置壁纸渲染优化**
  - 《星际·黑洞视界》《极光·冰湖星夜》《摸鱼·像素萌宠》《摸鱼·禅堂木鱼》《摸鱼·云端筑塔》现在遵循用户设置的帧率上限。
  - 精简《雨窗·24时》《浮光·山湖晨曦》、黑洞、极光、木鱼、云端筑塔等着色器的热路径；雨窗改用屏幕空间导数计算雨滴折射梯度并按分钟缓存时段调色，山湖只在雾气可见时计算雾气噪声。
  - 锦鲤将焦散计算限制在可见范围内；木鱼余烬改用预渲染径向精灵复用，减少每帧渐变分配。
  - 三套 2.5D 壁纸（《盛夏花火·2.5D》《暮雪森境·2.5D》《暖阳和室·2.5D》）本次未改动。

### 修复

- **Windows 壁纸切换**：预览窗口暂停或最小化时延迟创建 WebView2 预览页，避免切换壁纸时 D3DImage 宿主抛出异常。
- **Windows 桌面显示**：在已提升的 Progman 布局中，如果 Explorer 缺少背景 `WorkerW`，会请求其重建，修复壁纸被不透明外壳覆盖、桌面仍显示系统壁纸的问题。
- **极光着色器**：修复《极光·冰湖星夜》在 Windows（ANGLE / D3D）上因 `pow(0.0, 1.32)` 产生 NaN 的问题。
- **诊断日志**：界面操作失败、桌面图层销毁失败及 Dispatcher 未处理异常现在会写入可选诊断日志（设置 `LUMINOUS_DEBUG_LOG=1` 启用）。

### 文档

- 新增《[壁纸性能规范](docs/WALLPAPER_PERFORMANCE.md)》文档，覆盖帧率上限、暂停与可见性、分辨率预算、遥测频率、GPU / CPU 防护、测量流程与提交检查清单，并在 [README](README.md) 中提供入口。

### 提交记录

- `93ab00a` perf(windows): reduce audio-reactive wallpaper overhead
- `72123b5` perf(wallpapers): optimize rendering across remaining built-ins
- `6ac734f` docs: add wallpaper performance guidelines
- `ff88e4b` fix(windows): restore wallpaper switching and desktop visibility
- `58dc875` fix(wallpapers): prevent aurora shader NaN on Windows
- `7b2e3cc` feat(windows): redesign tray menu with left-click and system theme
