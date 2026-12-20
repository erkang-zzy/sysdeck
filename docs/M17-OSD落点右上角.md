# M17 OSD 落点改到右上角

## 为什么
原来 OSD 卡片落在屏幕顶部正中。顶部正中和正中央是 HUD 最挤的地方——很多游戏把 boss 血条、任务提示摆在那儿，
正中央又正好压在视线焦点上。主流 OSD（RTSS / NVIDIA / Steam / Xbox Game Bar）几乎都贴角。

## 改动（UI/MiniBar.cs）
- 新增 `OsdMarginLogical = 12f` 和 `OsdLocation(size, area)`：贴屏幕右上角，离顶边、右边各 12px（按 DPI 缩放）。
- `FitToItems()`：游戏态改尺寸时按右边缘锚定，宽度变化不会让卡片横着飘。
- `SetGameMode()` 后调 `PlaceOsdIfGame()`：进游戏挪到右上角，退出游戏回顶部正中。

## 实测
1920 宽屏、125% DPI：`bounds={X=1725,Y=15,Width=180,Height=124}`，右边距 15px、顶边距 15px（= 12 逻辑像素）。
样张 `tools/M0/out/m20/ui-mini-game.png`。
