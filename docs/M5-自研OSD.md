# M5 · 自研游戏内 OSD（并明确任务栏透明不做）

时间：2026-12-20

## 用户口径

- 「所有功能都要自己写，最后做出来的是我们自己的 exe 支持那几个软件总结出来的全部功能」——不安装、不调起 RTSS / TrafficMonitor / TranslucentTB / Mem Reduct。
- 「任务栏透明不做了。别的继续。」

## 结论与取舍

| 能力 | 落地方式 | 依赖 |
|---|---|---|
| 游戏内 OSD | 自研覆盖层 `UI/OsdOverlay.cs`（置顶、分层、点击穿透、不抢焦点、自绘暖砂玻璃） | 无 |
| 独占全屏 OSD | 系统合成器独占，任何窗口都盖不上去 | 保留 RTSS 兼容写入为可选 |
| 任务栏透明 | 明确放弃 | — |

任务栏透明放弃的依据：对 `Shell_TrayWnd` 调 `SetWindowCompositionAttribute(ACCENT_ENABLE_ACRYLICBLURBEHIND)` 后截图无任何变化（`tools/M0/out/tb-accent.png`），Win11 任务栏是 XAML 岛，不接受外部 accent；能做到的只有注入 explorer，风险与收益不成比例。

## 实现

`OsdOverlay : GlassForm`

- 窗口样式：`WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT`，`TopMost`；鼠标点击直接穿透到游戏。
- 绘制：复用 GlassForm 的 `CreateDIBSection + UpdateLayeredWindow` 通道；`AcrylicEnabled => false`（游戏画面上做模糊没意义，还多占一格合成），`PlateAlpha = 190`。
- 尺寸：宽按模板位数测量（`90%`→`100%` 不跳宽），高 48；两行内容：
  - 行 1：品牌标记 + `CPU 15% 52°` `GPU 24% 40°` `RAM 75%`
  - 行 2：`内存 11.3/15.9G · 转速 -- · ↑44K ↓35K`
- 显隐：800ms 轮询 `Fullscreen.TryGetForegroundFullscreenBounds()`，只有前台窗口盖住整块显示器才 `Show()` 并贴该显示器左上 26px；切回桌面自动 `Hide()`。
- 调试：Debug 版支持环境变量 `SYSDECK_OSD_FORCE=1` 强制摆在主屏左上角，方便没有游戏时验排版。
- 托盘菜单拆成两项：`游戏内 OSD（SysDeck 自绘）`、`游戏内 OSD · 兼容写入 RTSS`，互相独立；`settings.ini` 新增 `osd_overlay`，`rtss_osd` 默认改 0。
- 老配置迁移：文件里没有 `osd_overlay` 键时，强制 `osd_overlay=1`、`rtss_osd=0`，避免两个 OSD 叠在一起。

## 验证

1. 强制模式截图 `tools/M0/out/m5-osd.png` / `m5-osd-zoom.png`：两行数据、品牌标记、圆角与磨砂颗粒正常。
2. 真无边框全屏窗口（`tools/M0/fs-test.ps1`，1920×1080 无边框深色窗）叠加截图 `m5-osd-game.png`：OSD 压在全屏窗之上，枚举窗口确认前台仍是测试窗（未被抢焦点），`IsWindowVisible=1`。
3. 桌面状态截图 `m5-desktop.png`：OSD 自动隐藏，任务栏条/桌面条不受影响。
