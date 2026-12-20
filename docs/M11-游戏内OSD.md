# M11 · 游戏内 OSD（走 RTSS 共享内存）

## 为什么是这条路

真独占全屏（Exclusive Fullscreen）下任何普通窗口都盖不上去：DWM 把这块画面整个交给了游戏，
桌面合成被旁路。RTSS 之所以能在独占全屏里显示，是因为它不是"盖一个窗口"，而是
**注入游戏进程、hook 住 Present，在游戏自己的后台缓冲里把字画进去**——所以它天然在所有模式
（独占 / 无边框 / 窗口）里都跟着游戏跑。

自研注入要 MSVC 工具链 + 代码签名证书 + 逐 API（D3D9/11/12/Vulkan/OpenGL）适配，工程量巨大，
而且无签名模块被反作弊判定的概率比 RTSS 更高。所以这里按用户确认的路线：
**我们只算数、只写文本，渲染交给 RTSS**。

## 实现

### 写入端 `Core/RtssOsd.cs`

打开名为 `RTSSSharedMemoryV2` 的内存映射（读写），先读头校验：

| 偏移 | 字段 | 用途 |
| --- | --- | --- |
| 0 | `dwSignature` | `'RTSS'` / `'SSTR'` |
| 4 | `dwVersion` | 需 ≥ 0x00020000 |
| 20 | `dwOSDEntrySize` | 每个 OSD 槽的大小（本机 RTSS 7 为 299520） |
| 24 | `dwOSDArrOffset` | 槽数组起点 |
| 28 | `dwOSDArrSize` | 槽数量（本机 8） |
| 32 | `dwOSDFrame` | 帧计数，写成功后 +1 |
| 36 | `dwBusy` | 写锁 |

槽内结构（按 `SDK/Include/RTSSSharedMemory.h` 的 `RTSS_SHARED_MEMORY_OSD_ENTRY`）：

| 槽内偏移 | 字段 | 长度 |
| --- | --- | --- |
| 0 | `szOSD` | 256 |
| 256 | `szOSDOwner` | 256 |
| 512 | `szOSDEx` | 4096 |

写入顺序：置 `dwBusy` → 写 `szOSDEx` + `szOSD` + owner（`SysDeck`）→ 清 `dwBusy` → `dwOSDFrame++`。
只用 1 号及以后的槽，0 号留给 RTSS 自己 / Afterburner；任何异常就释放映射，下一秒重连。

`EnsureOpen()` 是懒连接：RTSS 后启动、或者中途重启，都能自己接上，不需要重启 SysDeck。

### 调度端 `Core/OsdService.cs`

1 秒一个定时器：没连上先 `EnsureOpen()`，文本和上次一样就不重复写（少碰内存、少占锁），
对外暴露 `Status`（已关闭 / 未检测到 RTSS / 已连上 RTSS，写入中）。

### 文本内容

复用设置页「显示内容」那一组勾选：CPU、GPU、内存、磁盘、网络、FPS、延迟。
FPS / 延迟只有拿到数才出，避免游戏外挂一排空值。

**全部用 ASCII 标签**（`CPU 9%  54C` / `RAM 50%  7.9/15.9 GB` / `NET DN … UP … / PING 32 ms`）：
RTSS 的 OSD 槽是 ANSI 字符串、用自带字体光栅化，中文会变成问号。实测写入中文得到 `?? 57%`，
所以不做中文，宁可短。

## 设置入口

岛面板新增「游戏内 OSD（RTSS）」一块：标题 + 右侧小开关 + 一行状态字。

- 关闭：`打开后由 RTSS 在游戏里画，真独占全屏也能显示`
- 开着但没连上：`未检测到 RTSS：装好并启动 RTSS 后自动接上`
- 连上：`已连上 RTSS，正在写入（位置字号在 RTSS 里调）`

面板因此从 352×470 长到 **352×514**，右侧竖滑条的下端同步从 416 移到 460。

## 顺带修的两个存档 bug

1. `AppSettings` 只写了 `OsdEnabled` 的字段，**Load / Save 里都没接**——开关点完一重启就丢。
   补上 `case "OsdEnabled"` 与 Save 行。
2. 更早的问题：`Theme` 只在 Load 里有分支，Save 从来不写——主题选了重启回默认。
   这次一起补上（`"Theme"` 行）。

## 验证

`tools\rtss-probe.ps1` 直接读共享内存，把每个非空槽的 owner 和文本打出来。

```
sig=0x52545353 ver=0x00020015 osdEntrySize=299520 off=96 size=8 frame=3521
  slot[1] owner=SysDeck text=CPU 9%  54C | GPU 10%  43C | RAM 50%  7.9/15.9 GB
```

`dwOSDFrame` 从 3502 涨到 3521，说明 RTSS 认了我们的写入、帧计数在走。
RTSS 具体把它画在哪个角、多大字号，是 RTSS 自己 profile 里的事，我们不改。

## 已知边界

- **必须装 RTSS 并让它跑起来**。没装就是开关能点、状态显示"未检测到 RTSS"，其它功能不受影响。
- 中文不支持（见上）。要中文只能走自研注入。
- 反作弊：注入可见，但 RTSS 是被广泛使用的覆盖层，BattlEye 官方 FAQ 明确只封真外挂；
  EAC 有过内部白名单；Vanguard 全禁 RTSS；CS2 需要 `-allow_third_party_software`。
  这些风险用户已确认接受。
