# SysDeck

一个常驻托盘的系统仪表 + 内存清理器，把三件事合到一个小程序里：任务栏细条读数、桌面悬浮卡片、游戏内 OSD；视觉照 SysPilot「暖砂」风格。

- 底座：SysPilot v0.2.6 的采集与清理核心（.NET Framework 4.8 / WinForms）
- 当前阶段：**M4 已完成**（任务栏条自动换边 + 单行紧凑、桌面小长条、定时阈值清理）
- 当前版本：0.1.0（尚未发布）
- 目标：小而精，单 exe；常驻内存 ≤ 60 MB；空闲 CPU ≤ 0.5%

## 功能

| 模块 | 说明 | 状态 |
|---|---|---|
| 任务栏条 | 独立置顶窗（A 方案），磨砂玻璃底板，单行 32px 高、宽度按内容自适应；Win11 图标居中时贴图标区左边，Win10 居左时塞任务列表与托盘之间的空隙 | 可用 |
| 弹层 | 点条展开：内存大字、进度条、可释放量、风扇、一键清理、隐藏/退出；点面板外收起 | 可用 |
| 桌面小长条 | 托盘菜单开启，细横条（约 300×32），可拖动、记住位置；CPU/GPU/RAM + 温度，右端「加速」「顶」两个开关 | 可用 |
| 游戏内 OSD | 写 RTSS 共享内存（1 号槽，owner=SysDeck），RTSS 负责绘制；每秒刷新，RTSS 未运行时静默重试 | 已通链路，待真实游戏补验 |
| 深度清理 | 复用 SysPilot「一键加速」三段：工作集 → 系统缓存 → 注册表缓存 | 可用（管理员下完整） |\n| 定时阈值清理 | 照 SysPilot：每 15 秒查一次，内存 ≥ 阈值且距上次 ≥ 间隔（默认 30 分钟）就静默清缓存；全屏时跳过 | 可用 |
| 任务栏透明 | 不自己做，协同 TranslucentTB（GPL，外部程序） | 由用户安装 |

## 构建

```powershell
dotnet build -c Debug    # 调试版：asInvoker，方便自动起停
dotnet build -c Release  # 发布版：requireAdministrator（深度清理 + 全传感器）
```

产物：`src/SysDeck/bin/<Config>/net48/SysDeck.exe`

## 配置

`%APPDATA%\SysDeck\settings.ini`

```ini
auto_clean=1          # 自动深度清理
threshold=80          # 触发阈值（内存占用 %）\nclean_interval=30     # 自动清理最小间隔（分钟）
show_net=1            # 任务栏条显示网速
width=340             # 任务栏条宽度上限（实际按内容自适应）
widget=0              # 桌面悬浮窗
widget_x=-1           # 桌面小长条位置（-1 = 默认右上）
widget_y=-1
widget_top=1          # 悬浮窗置顶
rtss_osd=1            # 游戏内 OSD（RTSS）
```

## 目录

```
docs/      研究报告、决策记录、M0 验证记录、M1-M2/M3/M4 实现记录
src/       主程序
tools/     M0 探针（传感器 / RTSS / 任务栏方案）
keys/      更新签名密钥（私钥不进仓库）
```

## 已知限制

- 风扇转速已接（主板/控制器下的 Fan 传感器），但本机联想 LNVNB161216 没有 SuperIO、EC 也不暴露，界面固定显示 `--`；换台式机/开放 SuperIO 的机器才有数。
- Win11 任务栏透明需要注入 explorer，不做；请配 TranslucentTB。
- `DesktopOverlayHost64.exe` 在本机透明色键失效，所以桌面/任务栏全部自绘，RTSS 只用于游戏内。
- 非管理员运行时 CPU 温度可能读不到（Release 版自动提权）。

## 开发约定

- 版本号三段式，patch 逢十进一，minor 不进位（需明确指令）。
- 未经明确指令不改版本号、不打包、不发版。
- 每次发版前先跑自检并做代码自查。
- 只借鉴公开接口与实现思路，不复制 GPL 代码。
