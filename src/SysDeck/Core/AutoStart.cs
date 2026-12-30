using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace SysDeck.Core
{
    /// <summary>
    /// 开机自启：计划任务（最高权限 + 登录触发），登录时不弹 UAC。
    /// 任务计划服务不接受未签名的自编译 exe 直接当动作（0x80004005），
    /// 内联拼 cmd.exe /c start 也一样被拒；只有让它去调一个 .cmd 文件才认，
    /// 所以在 %APPDATA%\SysDeck 下生成 start-sysdeck.cmd，任务指向这个文件。
    /// </summary>
    public static class AutoStart
    {
        private const string TaskName = "SysDeck";

        public static string LastError { get; private set; } = string.Empty;

        private static string Schtasks => Path.Combine(Environment.SystemDirectory, "schtasks.exe");

        /// <summary>启动脚本放在 AppData 而不是安装目录：安装目录可能在只读位置，也会被更新覆盖。</summary>
        private static string Launcher => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SysDeck", "start-sysdeck.cmd");

        /// <summary>
        /// 自检沙箱：只在本进程里改一个标记文件，绝不碰真的计划任务。
        /// 自检要验"开了能查到、关了能清掉"这套逻辑，可真的去 schtasks 会被安全软件拦一个弹窗
        /// （360 这种会直接问用户"要不要允许创建计划任务"），跑回归的人每次都得点一次。
        /// </summary>
        internal static bool Sandbox;

        private static string SandboxMarker => Path.Combine(Path.GetTempPath(), "sysdeck-autostart-sandbox.txt");

        // IsEnabled 被岛面板每 900ms 重绘调用，同步 schtasks /query 实测约 120ms，
        // 不能跑在 UI 线程上：返回缓存值，过期（30 秒）在后台线程刷新。
        // 首次调用还没有缓存，同步查一次拿到真值；Enable/Disable 成功后立即更新缓存，
        // 开关状态当场就是对的。外部改了计划任务，面板最迟 30 秒后反映。
        private static volatile bool _cachedEnabled;
        private static volatile bool _hasCache;
        private static long _cacheAtMs;
        private static int _refreshing;

        private static bool Query() => Run("/query", "/tn", TaskName) == 0;

        private static void StoreCache(bool value)
        {
            _cachedEnabled = value;
            _cacheAtMs = Environment.TickCount;
            _hasCache = true;
        }

        /// <summary>开关路径专用：直接查真值并更新缓存（不在 900ms 热路径上）。</summary>
        public static bool IsEnabledFresh()
        {
            if (Sandbox) return File.Exists(SandboxMarker);
            StoreCache(Query());
            return _cachedEnabled;
        }

        public static bool IsEnabled()
        {
            if (Sandbox) return File.Exists(SandboxMarker);
            if (!_hasCache)
            {
                StoreCache(Query());
                return _cachedEnabled;
            }
            var age = Environment.TickCount - _cacheAtMs;
            if ((age < 0 || age >= 30000) && Interlocked.Exchange(ref _refreshing, 1) == 0)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { StoreCache(Query()); }
                    catch { _cacheAtMs = Environment.TickCount; }   // 失败也推进时间戳，别每 900ms 排一个 schtasks
                    finally { Interlocked.Exchange(ref _refreshing, 0); }
                });
            }
            return _cachedEnabled;
        }

        public static bool Enable(string exePath)
        {
            if (Sandbox)
            {
                try
                {
                    File.WriteAllText(SandboxMarker, exePath ?? string.Empty);
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = "沙箱写标记失败：" + ex.Message;
                    return false;
                }
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Launcher)!);
                File.WriteAllText(Launcher,
                    "@echo off\r\nrem 由 SysDeck 生成，登录时由计划任务调用；删了自启就失效\r\nstart \"\" \"" + exePath + "\"\r\n",
                    System.Text.Encoding.Default);
            }
            catch (Exception ex)
            {
                LastError = "写启动脚本失败：" + ex.Message;
                return false;
            }

            var created = Run("/create", "/tn", TaskName, "/tr", Launcher, "/sc", "onlogon", "/rl", "highest", "/f") == 0;
            if (created) StoreCache(true);
            return created;
        }

        public static bool Disable()
        {
            if (Sandbox)
            {
                try { if (File.Exists(SandboxMarker)) File.Delete(SandboxMarker); } catch { }
                return !File.Exists(SandboxMarker);
            }

            var ok = true;
            if (Query()) ok = Run("/delete", "/tn", TaskName, "/f") == 0;   // 删除前查真值，不信缓存
            try { if (File.Exists(Launcher)) File.Delete(Launcher); } catch { }
            if (ok) StoreCache(false);
            return ok;
        }

        /// <summary>.NET Framework 没有 ArgumentList，这里手动按命令行规则加引号。</summary>
        internal static string Quote(string argument)
        {
            if (argument.Length == 0) return "\"\"";
            if (argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return argument;
            return "\"" + argument.Replace("\"", "\\\"") + "\"";
        }

        private static int Run(params string[] arguments)
        {
            try
            {
                var info = new ProcessStartInfo(Schtasks)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                foreach (var argument in arguments)
                {
                    var quoted = Quote(argument);
                    info.Arguments = info.Arguments.Length == 0 ? quoted : info.Arguments + " " + quoted;
                }

                using var process = Process.Start(info)!;

                // stdout/stderr 一起读（顺序读会互锁），并且给个死线：
                // schtasks 在任务计划服务抽风时会一直不返回，它跑在开机自启路径上，
                // 没有超时就是"开机后卡住没反应"。
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(5000))
                {
                    try { process.Kill(); } catch { }
                    LastError = "schtasks 超时";
                    Diag.Write("schtasks 超时：" + string.Join(" ", arguments));
                    return -1;
                }

                var output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();

                LastError = process.ExitCode == 0 ? string.Empty : output.Trim();
                return process.ExitCode;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return -1;
            }
        }
    }
}


