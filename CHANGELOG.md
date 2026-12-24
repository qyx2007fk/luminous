# Luminous 更新日志

本文件记录 Luminous 面向用户的主要版本变更，最新版本在前。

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
