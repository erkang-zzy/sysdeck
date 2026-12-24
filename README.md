# SysDeck

> Windows 桌面小管家：硬件读数钉在桌面上，内存和缓存顺手收拾干净。

![platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-0078D6?style=flat-square)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square)
![license](https://img.shields.io/badge/license-All%20Rights%20Reserved-red?style=flat-square)
![release](https://img.shields.io/github/v/release/erkang-zzy/sysdeck?style=flat-square)

读硬件要开 HWiNFO，改任务栏要装 TranslucentTB，清内存还得再来一个。SysDeck 把这三件事塞进同一个常驻进程：一条 32px 的小横条贴在桌面顶部，点开是完整面板，进游戏自动切精简版，任务栏透明在主窗里直接切档。

**下载**：[Releases](https://github.com/erkang-zzy/sysdeck/releases/latest) 取最新压缩包，解压即用，无需安装。

个人自用项目，无签名证书，首次运行 SmartScreen 会拦一下。

## 界面

<p align="center">
  <img src="docs/screenshots/mini-bar.png?v=0.1.7" width="668" alt="常驻小长条">
  <br><sub>常驻小长条。CPU / GPU 各带温度、功耗、频率三个细项，FPS 后面那个紫色的 L 是 1% Low；右端的箭头展开细项菜单，勾上即显示</sub>
</p>

<p align="center">
  <img src="docs/screenshots/island-panel.png?v=0.1.7" width="330" alt="岛面板">
  &nbsp;&nbsp;&nbsp;
  <img src="docs/screenshots/tray-menu.png?v=0.1.7" width="330" alt="右键菜单">
  <br><sub>左：岛面板，点小长条展开　右：右键菜单，鼠标穿透、任务栏分档与按场景切换</sub>
</p>

<p align="center">
  <img src="docs/screenshots/settings.png?v=0.1.7" width="330" alt="设置页">
  &nbsp;&nbsp;&nbsp;
  <img src="docs/screenshots/settings-menu.png?v=0.1.7" width="330" alt="显示项细项菜单">
  <br><sub>左：设置页按功能分卡片　右：点 CPU / GPU 格的箭头展开细项，温度、频率、功耗勾上即显示</sub>
</p>

## 功能

| 模块 | 说明 |
| --- | --- |
| 硬件读数 | CPU 占用/温度/频率/功耗，GPU 占用/温度/频率/功耗，内存、磁盘、网速、延迟、帧率 |
| 常驻显示 | 32px 横条，主项自选，CPU / GPU 各自再挂温度、频率、功耗三个细项（勾选即显示，左上优先排布省长度）；快捷一键深度加速，可收起成悬浮球；底板透明度独立可调，拉到全透时数值与图标仍带描边、压在壁纸上也认得出 |
| 帧率 | 抓 ETW 的 DXGI Present 事件，和 RTSS 同源；按不重叠的整秒结算，不是滑动平均，所以数字翻得跟小飞机一样快。1% Low 用整帧累加的 integral 口径（最慢的帧往回凑够总时长 1%），和小飞机同算法，几百毫秒的真卡顿会如实掉下去 |
| 鼠标穿透 | 全程关闭 / 全程开启 / 智能穿透三档，设置页和托盘右键都能切，改完立即生效。智能档下横条置顶展开时整条放行鼠标（点击直接落到下层窗口），光标在按钮上停 0.75 秒且几乎不动才接管这几下点击，手一移开立刻回到穿透 |
| 游戏态 | 检测到全屏游戏时自动切成顶部居中的 5 项精简条（CPU / GPU / 显存 / 内存 / FPS） |
| 内存优化 | 三段 Purge 加全机工作集修剪，带保护名单、全屏暂停、冷却与安全阀；可按内存占用比例或间隔自动清理 |
| 缓存清理 | 按白名单清浏览器与系统缓存，支持定时、按内存占用自动触发 |
| 任务栏透明 | 关 / 全透明 / 模糊 / 亚克力，可按桌面、有窗口、最大化等场景分别设定 |
| 主题 | 毛玻璃 / 暗夜 / 暖砂，设置页与各弹窗都不透明，不会透出后面的窗口 |

收成小长条时工作集在 40~90 MB 之间（一份 ETW 会话缓冲占大头，每 10 分钟自动把页面交还系统）；面板连续开合 60 次，句柄、GDI 对象与线程都持平，没有逐次泄漏。空载 CPU 占用不到单核的 15%。

## 系统要求

- Windows 10 / 11 x64。任务栏透明仅 Win11 可用，其它系统自动禁用
- .NET Framework 4.8（Win10 1809 起系统自带）
- 任务栏透明需要注入 explorer，不想用可以不注入，其余功能不受影响
- 帧率读取要管理员权限（程序本来就以管理员启动）；拿不到权限时自动退回其它方式，帧率可能显示 `--`

## 已知限制

- 风扇转速：本机联想 LNVNB161216 没有 SuperIO、EC 也不暴露，界面固定显示 `--`，换开放 SuperIO 的机器才有数
- GPU 频率与功耗：N 卡直读 NVML（和 nvidia-smi 同源，驱动报的实时值），A 卡与核显走 LibreHardwareMonitor。个别显卡不暴露这两项，界面显示 `--`，不报估算值
- CPU 功耗走 Intel RAPL，只对 Intel 平台有数；AMD 平台显示 `--`
- 1% Low 依赖真实出帧，没在跑游戏时不会给数（显示 `--`）
- 独占全屏下任何窗口都盖不住（系统合成器限制），无边框与窗口化全屏正常
- 任务栏透明是注入 explorer 的 XAML 改任务栏底色，行为接近外挂，会被部分安全软件提示；设置里可彻底关闭
- 自更新源尚未配置，检查更新只会提示"未配置更新源"，不会联网

## 许可

Copyright © 2026 ZhuanZ. 保留所有权利。

代码公开仅供阅读与学习，未授予任何使用、复制、修改、再分发或商用的许可；需要引用请自行实现。
