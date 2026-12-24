# Luminous 壁纸性能规范

本文档面向在 Luminous 中创作、修改或评审动态壁纸的开发者，规定壁纸在 Windows 桌面常驻运行时应遵守的性能约束。适用于内置 HTML 壁纸，以及通过「导入 Web 场景包 / HTML」加载、由 `Assets/frame.html` 承载的场景。

文中的 **必须（MUST）** 项是合入或发布的硬性条件；**应当（SHOULD）** 项默认遵守，偏离时需给出实测依据；**建议（MAY）** 项按场景取用。

## 1. 设计目标

壁纸是长期驻留桌面、与其他应用共享硬件资源的后台程序，不是独占运行的游戏或演示页。创作时应同时满足：

1. 在用户设置的帧率上限内稳定出帧，不因显示器刷新率更高而超额渲染。
2. 暂停、隐藏预览、锁屏或全屏应用覆盖时停止有效绘制。
3. 单帧成本可预期：避免隐藏层重绘、全屏 GPU 读回、重复创建昂贵对象。
4. 视觉复杂度随分辨率有界增长，不依赖无上限的超采样、模糊、噪声叠加。
5. 运行数小时后 CPU、GPU、内存和事件监听器不持续增长。

## 2. 必须遵守的规则

### 2.1 遵守 `maxFps`：不能用裸 `requestAnimationFrame` 驱动绘制

宿主会把用户设置的帧率上限通过 `luminous:config.fps` 下发。显示器可能是 120 Hz 或 240 Hz，`requestAnimationFrame` 的回调频率**不等于**用户设置的帧率。每个壁纸必须维护 `maxFps`，只在下一次绘制时间到达时执行一帧的实际工作。

```js
let maxFps = 60;       // 宿主配置到达前的保守默认值
let lastDrawTs = 0;
let paused = false;

function frame(ts) {
  requestAnimationFrame(frame);
  if (paused) return;
  if (lastDrawTs && ts - lastDrawTs < 1000 / maxFps - 1.5) return;
  const dt = lastDrawTs ? Math.min(0.05, (ts - lastDrawTs) / 1000) : 0.016;
  lastDrawTs = ts;

  // 所有状态更新、Canvas/WebGL 绘制、DOM 更新集中在这里完成。
}
requestAnimationFrame(frame);

window.addEventListener('message', e => {
  const d = e.data;
  if (!d || typeof d !== 'object') return;
  if (d.type === 'luminous:config' && typeof d.fps === 'number') {
    maxFps = Math.max(24, d.fps);
  }
});
```

要求：

- **不得**为了「更流畅」而自行把绘制频率提高到 `maxFps` 以上，也不得忽略 `luminous:config`。
- 一个壁纸只能有一条主动画循环。不要再开第二条 `requestAnimationFrame` 循环去绘制光效、粒子或游戏逻辑。
- 帧率门控必须位于**全部绘制、重排、WebGL draw、昂贵 DOM 写入之前**；不得先画完再把结果丢掉。
- 同时收到多个配置时，以最新的 `fps` 为准。配置来自宿主，不是可由壁纸覆盖的常量。
- 用户可以选择 30 / 60 / 120 FPS。30/60 档位同样必须生效，不能只在 120 档做限速。

### 2.2 `paused` / 隐藏时停止有效工作

收到 `{ type: 'luminous:pause', paused: true }` 后：

- raf 回调可以继续空转等待恢复，但**不得**执行绘制、物理步进、WebGL `drawArrays`、Canvas 清屏或 DOM 动画更新。
- 必须暂停或清除由壁纸自行创建的 `setInterval`、`setTimeout` 动画、CSS 无限动画（如旋转、闪烁）和 CSS 过渡状态。
- 壁纸自己的音频处理、粒子生成、布局计算也必须在 `paused` 时停止；`luminous:audio` 事件只能保存最新状态，不得在回调里继续昂贵的绘制。
- 收到 `paused: false` 时重置 `lastDrawTs = 0`，避免用暂停期间的巨大 `dt` 触发物理爆炸或一次性补画。
- 除响应 `luminous:pause` 外，还应当检查 `document.hidden`，在隐藏的预览页面中直接返回。

后台预览默认被宿主暂停；不要让隐藏的预览、隐藏的弹层、`opacity: 0` 的 DOM 叠加层继续参与合成或动画。

### 2.3 绘制分辨率必须有上限

- Canvas 的 backing store 只能是「显示尺寸 × 有效像素比」，不得在每帧重复放大尺寸或创建新的大 Canvas。
- 按 `luminous:config.quality` 控制内部分辨率；它通常为 `0.75 / 1.0 / 1.5 / 2.0`。不要把 `quality` 再乘一次 `devicePixelRatio`，否则在 150% 缩放的屏幕上可能直接放大到 3×。
- 推荐做法与内置场景一致：

```js
function resize() {
  const native = window.devicePixelRatio || 1;
  const dpr = quality < 0.85
    ? Math.max(1, native * 0.85)
    : Math.min(3, Math.max(native, quality));
  canvas.width = Math.max(1, Math.floor(innerWidth * dpr));
  canvas.height = Math.max(1, Math.floor(innerHeight * dpr));
  // WebGL: gl.viewport(0, 0, canvas.width, canvas.height);
}
```

- 只在 `resize` / 质量变化时重设尺寸，不要在每帧重新分配纹理、Canvas 或字体对象。
- 全屏逐像素效果（光线步进、体积极光、密集模糊）应优先通过减少采样层数、噪声倍频或内部渲染尺寸来控制像素预算，而不是继续提高超采样倍数。
- 对于高 DPI 屏幕，超采样到超过面板物理像素只应用于确实能从额外锐度获益的效果；以超出预算的 GPU 占用换取轻微边缘改善是不可接受的。

### 2.4 禁止逐帧 GPU / Canvas 读回

以下操作不得出现在动画循环中：

- `getImageData()`、`toDataURL()`、`readPixels()`（除非是用户主动触发的单次导出功能）。
- 每帧新建全屏 `ImageData`、全屏离屏 Canvas、全屏渐变。
- 在每帧读取 `offsetWidth` / `offsetHeight` / `getBoundingClientRect()` 后立即写入样式；这会强制同步布局。

Canvas2D 的 `getImageData()` 可能让 Chromium 转为软件画布路径，CPU 占用可上升一个数量级。需要采样、导出或检测像素时，应在用户操作时一次性完成，或改用纹理/离屏缓存的更新路径。

### 2.5 停止在不可见层上做重复工作

- 只有实际可见的元素才能更新样式、改写高度/宽度或触发重绘。
- **不得**在 `opacity: 0`、`visibility: hidden` 或已被场景 `customMusic` / `customClock` 接管的共享叠加层上继续更新均衡器、文字或其他 DOM。
- 隐藏层含有 `backdrop-filter: blur(...)`、大范围 `filter`、`box-shadow` 时尤其危险：每次子元素尺寸变化都可能触发整层重新模糊。应先判断叠加层是否可见，再更新子元素。
- 不用的 CSS 动画应暂停或移除类名；不要让它们继续驱动合成器。

### 2.6 高频数据只做状态更新，昂贵工作留给渲染帧

`luminous:pointer`、`luminous:audio` 和 `luminous:media` 是宿主推送的遥测事件：

- 事件回调只更新轻量状态（数值、最新频谱数组、布尔值），**不得**在回调中直接绘制、触发布局或创建新 Canvas/WebGL 程序。
- `luminous:audio` 仅在音频活跃时约每 30 ms 到达一次。不要在回调里做 FFT、字符串拼接、DOM 全量重建或创建新对象/数组；归一化、平滑、可视化应集中在限频后的 `frame()` 中。
- 通用状态值变化才更新 DOM；媒体标题、艺术家、当前曲目未变时不要重复写入 `textContent`。
- 指针位置已经由宿主归一化到 `0..1`，不需要注册 `mousemove`。桌面壁纸窗口是鼠标穿透的，不应依赖 DOM 鼠标事件。
- 只有在场景确实需要指针交互时才在 schema 中声明 `interactive: true`。声明后宿主会提高指针采样频率；纯装饰场景必须设为 `false`。
- 壁纸应通过 `luminous:audio` / `luminous:media` 使用宿主提供的音频与媒体遥测，不要自行创建 `AudioContext`、轮询系统媒体或执行音频采集。

### 2.7 长生命周期资源管理

- 在初始化时一次性创建可复用对象（路径、渐变模板、离屏缓存、纹理、粒子池），不要每帧分配。
- 粒子、尾迹、涟漪、烟尘、文字飘字等瞬时数组必须有上界，及时删除过期元素；禁止只增不减。
- 滚动区域、输入监听、`ResizeObserver`、定时器在页面卸载/销毁时要解除。事件不得在每次点击/每帧重复注册。
- 大块 bitmap/Canvas 以 `devicePixelRatio` 定尺寸并缓存；不要长期保留未使用的全尺寸副本。
- 所有资源必须离线自带；不要依赖远程字体、图片或脚本的加载延迟。

## 3. 协议与性能约定

壁纸由 `Assets/frame.html` 承载并以 iframe 方式运行。宿主消息通过 `window.postMessage` 到达场景，常用协议如下：

| 消息 | 关键字段 | 到达频率 | 场景应做什么 |
|---|---|---|---|
| `luminous:config` | `speed`、`fps`、`quality` | 加载/设置变化 | 更新上限与分辨率；必须处理 `fps` |
| `luminous:props` | `values` | 参数修改时 | 更新场景参数，避免重建整页 |
| `luminous:params` | `values` | 同上（兼容别名） | 与 `props` 内容相同，二者监听其一即可 |
| `luminous:pointer` | `x`、`y`、`active`、`down` | 宿主交互采样约 16 ms | 只记录状态，不在回调中重活 |
| `luminous:audio` | `level`、`bass`、`mid`、`high`、`beat`、`active`、`bands[]`、`energy` | 音频活跃时约每 30 ms | 保存最新帧；可视化在帧循环中做 |
| `luminous:media` | `title`、`artist`、`album`、`playing`、`accent` | 状态变化时 | 仅在文本实际变化时更新 DOM |
| `luminous:pause` | `paused` | 暂停/恢复时 | 必须停止/恢复有效工作 |

场景在初始化完成后应通过 `parent.postMessage` 上报 schema：

```js
parent.postMessage({
  type: 'luminous:schema',
  interactive: false,   // 不需要指针交互就必须为 false
  customClock: true,    // 自绘时钟时启用，避免宿主叠加层重复绘制
  customMusic: true,    // 自绘音乐显示时启用，共享胶囊会隐藏
  controls: []
}, '*');
```

`customClock` / `customMusic` 不仅影响视觉一致性，也避免同一信息被宿主叠加层和场景各画一遍。若自绘音乐显示，应同时保证共享胶囊隐藏时不再收到无用的 EQ 样式更新（`Assets/frame.html` 已做保护，新代码不得回退）。

## 4. 参考预算与验收线

### 4.1 参考测试环境

- 屏幕：2560 × 1600，显示器刷新率 120 Hz 或 240 Hz
- 逻辑处理器：18
- 全局设置：120 FPS、超清 2.0、仅桌面实例（主窗口后台托盘）、无音频或持续播放音频
- 指标取 **Luminous.exe + 归属于 LuminousWallpaper 的全部 msedgewebview2 子进程** 的总和

### 4.2 建议验收线

在满足「稳定运行、无崩溃、视觉正确」的前提下：

- **CPU**：稳定后 10 秒平均 ≤ **0.5 个逻辑核**（约全机 2.8%）；短时单次采样受调度影响波动，建议取 3 次 10 秒采样的中位数。
- **GPU**：`GPU Engine` 的 3D 引擎平均利用率 ≤ **60%**。允许瞬时尖峰，但不得长时间贴近 85%–100%。
- **绘制帧率**：实际绘制次数不得高于 `maxFps`；在活跃、可见时建议达到上限的 90% 以上（30→≥27、60→≥54、120→≥108）。
- **暂停/隐藏**：`paused: true` 或隐藏预览的目标页面绘制次数应为 0，CPU/GPU 回落至待机。
- **内存**：预热 30 秒后 10 分钟以上不应持续线性增长；瞬时缓存需有上界。

本轮优化后的内置动态壁纸在参考机上实测约 **0.24–0.43 逻辑核 CPU、7.4%–51% GPU 3D**；这些值是回归基准，不是允许新场景超标的上限。新增重型着色器/音频可视化时应以同档视觉质量为前提先优化再验收。

### 4.3 超标时的优化优先级

1. 先确认是否真正受 `maxFps` / `paused` / 隐藏状态约束；很多「音频卡顿」实际来自暂停时仍连续重绘。
2. 排除全屏读回、全屏 `shadowBlur` / `filter` / `backdrop-filter`、每帧创建渐变或对象。
3. 缓存静态背景、图元、文字、精灵；只画变化区域。
4. 着色器内按其实际有效区域提前分支，减少噪声倍频、体积层数与无效迭代。
5. 降低内部渲染分辨率或启用更便宜的效果档，而不是突破 CPU/GPU 预算。
6. 如仍需降低帧率，只能选择**低于** `maxFps` 的稳定档位，并应在变更中注明实测依据；不得静默忽略用户的帧率设置。

## 5. 分类型注意事项

### 5.1 Canvas 2D

- 避免每帧全屏 `shadowBlur`、大半径高斯模糊或大面积 `filter`；可用多层低透明度描边、预渲染光晕或缓存精灵近似。
- 径向渐变/光晕绘制应裁剪到其外接矩形，不要用全屏 `fillRect` 让透明区也参与栅格化。
- 像素画、低分辨率场景可先在 240×135 等小画布完成细节，但最终输出尺寸仍必须遵守 2.3 的像素预算；不要在 JS 中每帧对小画布之外的巨型画面重复 `fillRect`。
- 文字、HUD、计数器的 `measureText` 与字体设置可在参数变化时缓存，不要每帧重设字体与重排。
- 音频均衡器这类每帧更新元素高度的逻辑，必须在共享叠加层不可见时跳过；场景自己的音频可视化只更新必要节点。

### 5.2 WebGL

- 除需要透明混合或深度/模板测试的场景外，使用 `antialias: false`、`depth: false`、`preserveDrawingBuffer: false`，并避免开启不必要的 alpha。
- 仅在初始化时编译 shader、创建纹理和 buffer；每帧只设置 uniform 和一次 draw call。出现编译失败必须上报错误而不是无限重试。
- 常量和不变量（如 Schwarzschild 测地线的角动量平方 `h²`）应移到循环外；整数次幂用乘法代替 `pow`。
- 体积光、极光、体积雾等逐像素噪声必须限制层数与倍频；在掩码/权重近似为零的区域用一致的 early-out 或条件分支跳过。
- 使用 GPU 设备特有的扩展（如 `OES_standard_derivatives`）前必须 `getExtension()` 检测，并保留无扩展的回退路径。
- SSAA/高 DPR 超采样按第 2.3 节预算控制，不因为 GPU 暂时有余量就默认拉满。

### 5.3 DOM / CSS / SVG

- 只对 `transform`、`opacity` 做动画；避免每帧改动 `height`、`width`、`top`、`filter`。
- 避免在全屏或大区域叠加 `backdrop-filter`、`box-shadow`、`filter`；隐藏后应暂停其动画和样式写入。
- 共享时钟/音乐胶囊由 `Assets/frame.html` 统一管理。场景声明 `customClock` / `customMusic` 后不得再要求宿主叠加层绘制同样信息。
- 时间显示最多每秒/每分钟更新一次，文字未变化不要重新赋值。

### 5.4 交互与音频

- 仅 `interactive: true` 的场景才处理指针；不要为装饰性鼠标视差等轻量需求滥用交互标记。
- 指针事件的平滑、投喂、涟漪等逻辑只在 `frame()` 中按 `dt` 推进，不能在消息回调里直接创建粒子。
- 音频回调中只写入 `level / bass / mid / high / beat / active / bands`；不要在每次回调中重建 Canvas 或字符串数组。
- 音频静音或暂停后，场景应停止无意义的高频重绘；恢复时再按正常帧率启动。

## 6. 常见反例

| 反例 | 问题 | 正确做法 |
|---|---|---|
| 每个 `requestAnimationFrame` 都直接 `drawArrays` / `fillRect` | 在 240 Hz 屏幕上会以 240 Hz 满负载渲染，完全忽略 120/60/30 档 | 加入 `maxFps` 时间门控，仅到时间才绘制 |
| 五个场景只处理 `quality`，不处理 `fps` | 设置页帧率选项失效，笔记本/高刷屏功耗翻倍 | `luminous:config` 中同时更新 `maxFps` |
| 共享音乐胶囊隐藏时仍逐帧写 8 条 `style.height` | 隐藏的 `backdrop-filter` 层反复重排/重新合成，播放音频时 GPU/CPU 明显上升 | 用可见性条件保护均衡器更新 |
| 每帧对全屏 Canvas 调 `getImageData` / `readPixels` | GPU 同步读回、可能回退软件渲染 | 只在交互导出时读回，或改用 GPU 路径 |
| 每帧 `ctx.createRadialGradient` 绘制数十个光点 | GC 与光栅化成本高，渲染线程持续繁忙 | 预渲染光斑精灵并复用，或缓存渐变 |
| 每个像素都跑 16 层 4 倍频 FBM，无视权重为零的区域 | GPU 3D 占用接近 100%，移动设备/集显掉帧 | 降层数/倍频，加掩码 early-out，必要时降低内部渲染分辨率 |
| 暂停时只设置一个标志但不检查，或仍运行 CSS 动画 / `setInterval` | 桌面上看不见实际效果却持续耗电 | 暂停所有绘制和定时器，重置 `lastTs` 后恢复 |
| 每帧无界 `push` 粒子/事件监听 | 运行数小时后内存上升、GC 卡顿 | 固定池+上限+过期回收 |

## 7. 验收与测量方法

### 7.1 实际绘制帧率

不要用 rAF 回调次数代替帧率。WebGL 场景可在 DevTools 中临时包裹 `WebGLRenderingContext.prototype.drawArrays` 统计 2–3 秒内的调用次数：

```js
await new Promise(resolve => {
  const orig = WebGLRenderingContext.prototype.drawArrays;
  let draws = 0;
  WebGLRenderingContext.prototype.drawArrays = function () {
    draws++;
    return orig.apply(this, arguments);
  };
  const t0 = performance.now();
  setTimeout(() => {
    WebGLRenderingContext.prototype.drawArrays = orig;
    resolve({
      fps: draws * 1000 / (performance.now() - t0),
      visible: document.visibilityState
    });
  }, 3000);
});
```

Canvas2D 场景可统计主画布入口（如最终 `drawImage` / `drawArrays`），或在开发临时计数器中记录每帧实际渲染次数。隐藏的预览页面必须是 0。

### 7.2 建议测试矩阵

- 30 / 60 / 120 FPS 三档各运行一次，确认实际绘制不超过配置值。
- 质量最低/最高各采样一次，确认 resize / quality 变化后无重复分配或尺寸无限增长。
- 播放音频与静音两种状态；音频活跃时 CPU/GPU 不应长期翻倍。
- 主窗口可见与隐藏到托盘两种状态；隐藏预览必须停止绘制。
- 暂停/恢复 5 次，确认资源不累积、恢复后时间步长正常。
- 连续运行 10 分钟观察 CPU、GPU、内存不持续爬升。
- 修改多显示器 / DPI 缩放 / 窗口尺寸后重复以上核心项。

### 7.3 测量注意事项

- 必须将 `Luminous.exe` 与其 WebView2 子进程合计，只看 `Luminous.exe` 会漏掉主要渲染开销。
- 在启动后至少预热 5 秒再开始采样；采样时长建议每次 10 秒，重复 3 次取中位数。
- 不同轮次存在调度/频率波动，单次 0.05 核以内的 CPU 差异不应当作优化效果；GPU 3D 利用率与实际绘制帧率更有判别力。
- 测试时避免同时运行其他重型 GPU 应用或长时间屏幕录制；锁屏、息屏或全屏暂停状态下不能用于性能验收，因为 Luminous 会按设计停止渲染。

## 8. 提交前检查清单

- [ ] 只有一个主动画循环，实际绘制次数遵守 `maxFps`，30/60/120 档都生效。
- [ ] `paused` 时没有有效绘制、物理推进、WebGL draw、Canvas 清理、DOM 动画或 CSS 无限动画。
- [ ] 隐藏预览、隐藏共享叠加层、`customMusic` 场景不会持续更新样式或调用昂贵滤镜。
- [ ] Canvas backing store 有上限；`quality` 变化安全；resize 不重复分配泄漏对象。
- [ ] 动画循环中无 `getImageData` / `toDataURL` / `readPixels` / 强制同步布局。
- [ ] 每帧无新建全屏渐变、纹理、Canvas、大数组；粒子/瞬态数据有上限。
- [ ] 高频 `luminous:audio` / `luminous:pointer` 回调只更新轻量状态，不直接绘制。
- [ ] 仅真正需要交互的场景声明 `interactive: true`；自绘时钟/音乐已声明 `customClock` / `customMusic`。
- [ ] WebGL 着色器层数、噪声倍频和迭代有明确上限；零贡献区域已 early-out；扩展有回退。
- [ ] 已按第 7 节在参考环境完成 CPU、GPU、实际 FPS、音频与 pause/resume 验收。

## 9. 相关实现

- `Assets/frame.html`：宿主叠加层、消息转发与均衡器可见性保护。
- `Windows/LocalPage.cs`：WebView2 初始化、`luminous:config` 下发、音频/指针遥测投递。
- `Windows/AudioMediaBridge.cs`：WASAPI Loopback FFT 与音频帧生成频率。
- `Windows/Settings.cs`：帧率、质量档位与默认值定义。
- `Assets/2.html`：受 `maxFps` 约束、节省光环与音频可视化的参考实现。
