# M15 游戏判定收紧 + OSD 卡片排版

## 背景
用户反馈：返回桌面时（后台开着 360 桌面助手），小长条被误判成"进入游戏"，切成 OSD 卡片。

## 判定收紧（Core/GameWatcher.cs）
1. **扩展样式排除**：命中 `WS_EX_LAYERED / WS_EX_TRANSPARENT / WS_EX_TOOLWINDOW / WS_EX_NOACTIVATE` 任一即排除。
   桌面助手、壁纸工具、覆盖层基本都是这些扩展样式。
2. **根窗口校验**：`GetAncestor(hwnd, GA_ROOT) == hwnd`，子窗口/内嵌控件不算。
3. **桌面壳白名单**：进程名或类名含 `360 / desktop / zhuomian / wallpaper / rainmeter / taskbar / tray`
   直接排除；原有 `Progman / WorkerW / Shell_TrayWnd / Shell_SecondaryTrayWnd / explorer / dwm` 保留。
4. **1.5 秒驻留**：同一候选窗口连续站住 1500ms 才算进游戏，避免切桌面瞬间的窗口闪现误触。
5. 仍保留主判据 `SHQueryUserNotificationState() == QUNS_RUNNING_D3D_FULL_SCREEN`。

## 诊断
- 翻转时写 `%APPDATA%\SysDeck\gamedetect.log`（>300KB 清空重写），只记真正的进出。
- `SysDeck.exe --gametest`：连判 8 次，结果写 `%TEMP%\sysdeck-gametest.txt`，含 `Describe()` 细节
  （hwnd / pid / 进程 / 类名 / 样式 / 扩展 / 覆盖% / 系统状态 / 结论）。
- `tools/fake-fullscreen.ps1 -Mode plain|layered -Seconds N`：造假全屏窗口复现。

## 实测
- 普通无边框全屏（覆盖 100%，扩展 0x00050000）→ 判为游戏。
- 同尺寸加 `WS_EX_LAYERED`（扩展 0x000D0000）→ 判为非游戏。
- Win+D 切桌面 → 日志无记录，不再误切 OSD。

## OSD 卡片排版
- 温度从"右对齐贴卡片右缘"改为**紧跟数值内联**（`数值 + 2px + 温度`），不再和火箭挤在一起。
- 数值列宽度按模板取 `max(实测, 模板)`，`8% → 18%` 时后面的温度不会左右跳。
- 宽度由 `OsdDesiredWidth()` 按同样的内联算法累加得出，卡片宽度不再留大片空白。

## 产物
- `tools/M0/out/m18/ui-mini-game.png`：内联温度的 OSD 卡片（180×102）。
