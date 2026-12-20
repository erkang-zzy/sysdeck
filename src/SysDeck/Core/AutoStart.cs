using System;
using System.Diagnostics;
using System.IO;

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

        public static bool IsEnabled() => Run("/query", "/tn", TaskName) == 0;

        public static bool Enable(string exePath)
        {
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

            return Run("/create", "/tn", TaskName, "/tr", Launcher, "/sc", "onlogon", "/rl", "highest", "/f") == 0;
        }

        public static bool Disable()
        {
            var ok = true;
            if (IsEnabled()) ok = Run("/delete", "/tn", TaskName, "/f") == 0;
            try { if (File.Exists(Launcher)) File.Delete(Launcher); } catch { }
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
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit();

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


