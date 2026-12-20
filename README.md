# SysDeck

Windows 桌面小管家：硬件读数常驻显示 + 内存/缓存优化。
内核直接以 SysPilot 0.2.6 为底（主窗 / 岛面板 / 桌面小长条 / 内存与缓存页 / 三套主题 / 自更新框架），
再往上加了游戏内 OSD 样式（全屏游戏时小长条自动变成竖排卡片）。

当前版本 **0.1.3**（任务栏透明加 Win11 硬闸：非 Win11 不注入、菜单与面板整条灰掉；新增 `--fakeoldos` 模拟验收）。

## 构建

```
dotnet build src\SysDeck\SysDeck.csproj -c Release
```

产物：`src\SysDeck\bin\Release\net48\SysDeck.exe`（单文件，约 3.7 MB，Costura 内嵌依赖）。

运行前先 `Stop-Process -Name SysDeck -Force`，否则 exe 被占用、编译覆盖会失败。

## 自检快照（改界面必跑）

```
SysDeck.exe --snapshot "$env:TEMP\sysdeck-snap"
```

需要临时目录前缀（程序只认 `%TEMP%` 下的路径），一次性导出主窗、岛面板、小长条、内存页、缓存页、详情页、确认框等 20+ 张界面图与几何断言文本，跑完自动还原配置。
其它自检开关：`--selftest`（全量断言）、`--leaktest`、`--poptest`、`--balltest <dir>`、`--starttest <dir>`、`--hovertest <dir>`、`--fpsprobe <秒>`、`--hwsplit`。

## 配置

`%APPDATA%\SysDeck\settings.json`（SysPilot 同一套，键名未改）。主题：0 毛玻璃 / 1 暗夜 / 2 暖砂（默认 2）。

M1–M7 那版用的是 `settings.ini`，现在已经不读它了。

## 目录

```
src/SysDeck/Core/   FastStats、HardwareMonitor(LHM)、CacheCleaner、MemoryOptimizer、
                    NetworkMonitor、DiskInfo、FpsMonitor/EtwFps、LatencyMonitor、
                    AppSettings、AutoStart、Updater、CaptureGuard
src/SysDeck/UI/     MainForm（主窗）、IslandPanel（岛面板）、MiniBar（桌面小长条）、
                    BallForm、DetailForm、MemoryForm、CacheForm、Glass/GlassDialog、
                    Theme（三套）、Glyph、ThemedMenu、NoticeForm、ConfirmForm
docs/               研究报告、决策记录、M0 验证、M1–M7 自写版记录、M8 换芯记录
tools/              M0 探针、内存测量/曲线脚本、界面快照（tools/M0/out/m22）
```

## 已知限制

- 风扇转速：本机联想 LNVNB161216 没有 SuperIO、EC 也不暴露，界面固定 `--`；换开放 SuperIO 的机器才有数。
- 独占全屏下任何窗口都盖不上（系统合成器限制），游戏内读数的方案见功能融合阶段。
- 自更新源还没配：`Updater.BaseUrl` 为空，检查更新只会提示"未配置更新源"，不会联网。
- 任务栏透明（TranslucentTB 那类）不做：Win11 任务栏是 XAML 岛，实测对它打亚克力无效，不注入 explorer 无从下手。

## 开发约定

- 版本号三段式，patch 逢十进一；未经明确指令不改版本号、不打包、不发版。
- 发版前先跑自检并做代码自查。
- 只借鉴公开接口与实现思路，不复制 GPL 代码。
