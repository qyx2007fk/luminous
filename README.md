# Luminous 流光壁纸 3.1.1

Luminous 在本机使用系统桌面图层播放壁纸。全部素材随应用提供，运行时无需联网、账号或服务器。

## 核心亮点（v3.1）

- **6 套电影级实时物理与互动旗舰壁纸**：
  1. **《雨窗·24时》**：WebGL 物理雨滴折射 + 24 小时现实昼夜光影变化 + 鼠标擦拭玻璃雾气。
  2. **《游墨·锦鲤水境》**：真实 2D 波动方程水面涟漪 + 骨骼游动 Boids 锦鲤（鼠标划过激起折射波纹、点击投喂聚拢）。
  3. **《声浪·极境星环》**：实时 32 频段系统音频 FFT 驱动液态极光星环 + 内置正在播放曲目居中展示。
  4. **《浮光·流体织梦》**：WebGL2 实时 Navier-Stokes GPU 流体动力学丝绸，支持 4 套大师低饱和配色、鼠标涡流搅动与低频能量注入。
  5. **《盛夏花火·2.5D》**：2.5D 立体景深视差 + 前景遮挡景深时钟 + 点击夜空实时升空绽放烟花与湖面倒影。
  6. **《暮雪森境·2.5D》**：2.5D 立体景深视差 + 三层散景飘雪随风舞动 + 暖色壁炉呼吸微光 + 前景松林遮挡景深时钟。
- **任意静态照片一键 2.5D 活体化**：导入任意本地 JPG / PNG 照片后，在「场景」面板点击 **`✨ 一键开启 2.5D 活体画境`**，即可实时赋予 2.5D 视差、玻璃雨滴、丁达尔体积光、景深时钟、音乐胶囊与电影调色。
- **双端实时音频频谱与灵动音乐胶囊**：Windows 原生 WASAPI Loopback 频谱采集 + 网易云/QQ音乐/Spotify 等正在播放检测；macOS 原生 CoreAudio Process Tap（macOS 14.2+）+ Accelerate vDSP FFT + MediaRemote / Apple Music / Spotify 媒体同步；静音时自动 0 占用休眠。
- **零拷贝离线全格式导入**：支持本地 **4K60 视频**（`MP4 / MOV / WebM`，最大 512 MB）、**多文件 Web 场景包**（`ZIP` 或含 `index.html` 目录，最大 256 MB）、**单文件 HTML**（最大 64 MB）与图片。
- **动态「场景」面板 & 智能节能**：每套壁纸通过 `luminous:schema` 自动呈现专属原生控件；支持**全屏游戏/应用自动 0 占用暂停**（「专注暂停」）、**开机后台静默自启动**、帧率（30/60/120 FPS）与画质（0.75×–2.0×）自由调节。

## 安装与使用

- **macOS 12 及以上**　解压 `Luminous-3.1.1-macOS.zip` 后将 `Luminous.app` 拖进「应用程序」。通用包适用于 Apple 芯片与 Intel。首次打开若提示未公证，前往「系统设置 → 隐私与安全性」确认打开即可。
- **Windows 10 / 11**　解压 `Luminous-3.1.1-Windows-Installer.zip` 后双击 **`Install-Luminous.bat`** 启动图形化一键安装向导（免管理员权限，约 5~10 秒完成安装并创建快捷方式与卸载入口）。

## 实现与构建

- macOS：`bash Mac/build.sh`（AppKit / AVFoundation / CoreAudio / Accelerate / WebKit）。
- Windows：双击 `Install-Luminous.bat` 或运行 `.\Windows\Install.ps1` / `.\Windows\build.ps1`（WPF / WebView2 / WASAPI Loopback / Win11 26H2 原生分层桌面）。
