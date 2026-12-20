# M18 OSD 合并回横条：游戏里也是顶部正中一行

## 由来
M17 把竖排卡片挪到右上角后，用户提出：既然数据和小长条完全一样，那 OSD 不如也做成顶部中央一行，看数据不用偏视线。
想清楚之后确实如此——我们的 OSD 和横条是同一份 `_items`，竖排卡片只是换了排版，多一套绘制没有额外价值。

## 改动
- 删掉整套竖排卡片：`DrawOsdCard`、`OsdDesiredWidth`、`OsdRowIndices`、`OsdRowLogical/OsdPadY/OsdRightPad/OsdMaxRows`、
  `OsdLocation/OsdMarginLogical`、`PlaceOsdIfGame`（约 130 行）。
- 新增 `BarRows()`：平时画设置里勾的全部项；游戏态只挑 `CPU / GPU / 显存 / 内存 / FPS`（上限 5 项，`GameMaxRows`）。
- `DesiredWidth()` / 横条绘制循环都改成遍历 `BarRows()`，段间竖线按实际行数算；
  游戏态右侧不留图钉宽度，宽度自然缩到只包住这 5 项。
- 游戏态不画 `DrawPinButton` / `DrawDownHint`（那两处照旧用 `!_gameMode` 拦命中）。
- `RocketRect` 去掉游戏态分支：火箭永远在最左边。
- `CurrentHeightLogical()` / `FitWidthLogical()` 恢复单一分支，不再有竖排高度。
- 显存项顺序挪到 GPU 之后、内存之前，和小长条、OSD 的顺序一致。

## 结果
- 1920 屏 125% DPI：游戏态 `bounds={X=645,Y=0,Width=630,Height=32}`——顶部正中、一行、贴顶 0px。
- 内容：火箭 ｜ CPU 7% ｜ GPU 11% 42° ｜ 显存 0.8/6G ｜ 内存 47% ｜ FPS --。
- 出游戏恢复成带图钉、带下拉箭头的完整横条，位置一致（不再有"进游戏跳角落"的动作）。
- 样张：`tools/M0/out/m22/ui-mini-game.png`、`ui-mini.png`。

## 影响
M17 的右上角落点已被本版取代，`docs/M17-OSD落点右上角.md` 只作历史记录。
