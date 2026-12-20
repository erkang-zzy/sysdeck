using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SysDeck.Core
{
    /// <summary>
    /// 轻量运行痕迹：只在排查"点了没反应 / 菜单卡住"这类问题时用。
    /// 写 %LOCALAPPDATA%\SysDeck\ui.log，超过 256KB 自动截断重来。
    /// </summary>
    internal static class Diag
    {
        private static readonly object Gate = new object();
        private static string? _file;

        private static string File_
        {
            get
            {
                if (_file != null) return _file;
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck");
                try { Directory.CreateDirectory(dir); } catch { }
                return _file = Path.Combine(dir, "ui.log");
            }
        }

        internal static void Write(string text)
        {
            try
            {
                lock (Gate)
                {
                    var path = File_;
                    if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
                    File.AppendAllText(path,
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text + Environment.NewLine,
                        new UTF8Encoding(false));
                }
            }
            catch
            {
                // 诊断自己不能影响主流程
            }
        }

        internal static long Ms(Stopwatch sw) => sw.ElapsedMilliseconds;
    }
}
