using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SysDeck.Core
{
    public sealed class CacheTarget
    {
        public string Name { get; init; } = string.Empty;
        public string Directory { get; init; } = string.Empty;
        public string[]? Patterns { get; init; }
        public bool Selected { get; set; } = true;
        public long SizeBytes { get; set; }
        public int FileCount { get; set; }

        /// <summary>安全等级：安全 / 谨慎。</summary>
        public string Safety { get; init; } = "安全";

        /// <summary>给用户看的说明，写清楚什么时候不能点。</summary>
        public string Note { get; init; } = string.Empty;

        /// <summary>这些进程在运行时跳过该项（避免删到正在使用的缓存）。</summary>
        public string[]? BlockedByProcess { get; init; }

        /// <summary>该服务运行中时跳过该项（Windows 更新下载目录）。</summary>
        public string? BlockedByService { get; init; }

        public string Status { get; set; } = string.Empty;

        public string SizeText => SizeBytes <= 0 ? "-" : Format.Bytes(SizeBytes);
    }

    /// <summary>缓存清理：只做“先量后删”，且不碰任何着色器缓存（D3DSCache / DXCache / GLCache）。</summary>
    public static class CacheCleaner
    {
        /// <summary>
        /// 保护目录：着色器缓存（清掉会让游戏重新编译）、程序单文件解压目录（\.net\，删了会让正在运行的程序出错）、
        /// SysDeck 自己的副本。
        /// </summary>
        private static bool IsProtected(string path)
        {
            var lower = path.ToLowerInvariant();
            if (lower.Contains("d3dscache") || lower.Contains("dxcache") || lower.Contains("glcache")) return true;
            if (lower.Contains("\\.net\\") || lower.Contains("/.net/")) return true;
            return lower.Contains("sysdeck");
        }

        public static List<CacheTarget> BuildTargets()
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new List<CacheTarget>
            {
                new()
                {
                    Name = "用户临时文件",
                    Directory = Path.GetTempPath(),
                    Safety = "安全",
                    Note = "占用中的自动跳过（已排除 .NET）"
                },
                new()
                {
                    Name = "Windows 临时文件",
                    Directory = @"C:\Windows\Temp",
                    Safety = "安全",
                    Note = "系统临时目录，占用中的自动跳过"
                },
                new()
                {
                    Name = "Windows 更新下载缓存",
                    Directory = @"C:\Windows\SoftwareDistribution\Download",
                    Safety = "谨慎",
                    Note = "更新时别清；服务运行则跳过",
                    BlockedByService = "wuauserv",
                    BlockedByProcess = new[] { "TiWorker", "TrustedInstaller", "MoUsoCoreWorker" }
                },
                new()
                {
                    Name = "缩略图 / 图标缓存",
                    Directory = Path.Combine(local, @"Microsoft\Windows\Explorer"),
                    Patterns = new[] { "thumbcache_*.db", "iconcache_*.db" },
                    Safety = "安全",
                    Note = "占用跳过，重启资源管理器后重建"
                },
                new()
                {
                    Name = "Edge 网页缓存",
                    Directory = Path.Combine(local, @"Microsoft\Edge\User Data\Default\Cache"),
                    Safety = "安全",
                    Note = "浏览器运行时自动跳过",
                    BlockedByProcess = new[] { "msedge" }
                },
                new()
                {
                    Name = "Chrome 网页缓存",
                    Directory = Path.Combine(local, @"Google\Chrome\User Data\Default\Cache"),
                    Safety = "安全",
                    Note = "浏览器运行时自动跳过",
                    BlockedByProcess = new[] { "chrome" }
                }
            };
        }

        /// <summary>返回跳过原因；null 表示可以清。</summary>
        public static string? BlockReason(CacheTarget target)
        {
            foreach (var name in target.BlockedByProcess ?? Array.Empty<string>())
            {
                try
                {
                    // Process 对象要放掉：每个都带进程句柄，攒起来就是句柄泄漏
                    var procs = Process.GetProcessesByName(name);
                    try
                    {
                        if (procs.Length > 0) return $"{name} 正在运行";
                    }
                    finally
                    {
                        foreach (var p in procs) p.Dispose();
                    }
                }
                catch
                {
                    // 查进程失败按可用处理
                }
            }

            if (!string.IsNullOrEmpty(target.BlockedByService) && ServiceRunning(target.BlockedByService!))
                return "Windows 更新服务正在运行";

            return null;
        }

        private static bool ServiceRunning(string name)
        {
            try
            {
                // 绝对路径：相对名会先搜程序所在目录，exe 旁预置 sc.exe 就能借管理员上下文运行
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), $"query {name}")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var process = Process.Start(info)!;

                // 两条流必须并行读：顺序 ReadToEnd 的写法，子进程把 stderr 写满 4KB 管道后
                // 两边互等，这个调用就永远不返回（而且原来 WaitForExit 也没超时）。
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(3000))
                {
                    try { process.Kill(); } catch { }
                    return false;
                }

                var output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
                return output.IndexOf("RUNNING", StringComparison.Ordinal) >= 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 自己走目录，遇到 junction / 符号链接就跳过。
        /// Framework 的 EnumerateFiles(AllDirectories) 会跟进重解析点，%TEMP% 里一旦有链接
        /// 就会删到目录外，甚至绕圈，所以不能直接用。
        /// </summary>
        private static IEnumerable<FileInfo> Enumerate(string directory, string pattern, bool recursive)
        {
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(directory));

            while (stack.Count > 0)
            {
                var current = stack.Pop();

                FileInfo[] files;
                try { files = current.GetFiles(pattern); }
                catch { files = Array.Empty<FileInfo>(); }

                foreach (var file in files) yield return file;

                if (!recursive) continue;

                DirectoryInfo[] subs;
                try { subs = current.GetDirectories(); }
                catch { continue; }

                foreach (var sub in subs)
                {
                    try
                    {
                        if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    }
                    catch
                    {
                        continue;
                    }

                    stack.Push(sub);
                }
            }
        }

        private static IEnumerable<FileInfo> Files(CacheTarget target)
        {
            return target.Patterns == null
                ? Enumerate(target.Directory, "*", true)
                : target.Patterns.SelectMany(p => Enumerate(target.Directory, p, false));
        }

        public static void Measure(CacheTarget target)
        {
            long size = 0;
            var count = 0;

            try
            {
                if (!Directory.Exists(target.Directory))
                {
                    target.SizeBytes = 0;
                    target.FileCount = 0;
                    return;
                }

                foreach (var file in Files(target))
                {
                    if (IsProtected(file.FullName)) continue;
                    size += file.Length;
                    count++;
                }
            }
            catch (Exception)
            {
                // 目录不可读时保留已累计的部分
            }

            target.SizeBytes = size;
            target.FileCount = count;
            target.Status = BlockReason(target) is { } reason ? "跳过：" + reason : string.Empty;
        }

        public static (long freed, int deleted, int failed, string? skipped) Clean(CacheTarget target)
        {
            var reason = BlockReason(target);
            if (reason != null) return (0, 0, 0, reason);

            long freed = 0;
            var deleted = 0;
            var failed = 0;

            if (!Directory.Exists(target.Directory))
                return (0, 0, 0, null);

            try
            {
                foreach (var file in Files(target))
                {
                    if (IsProtected(file.FullName)) continue;
                    try
                    {
                        var length = file.Length;
                        file.IsReadOnly = false;
                        file.Delete();
                        freed += length;
                        deleted++;
                    }
                    catch (Exception)
                    {
                        failed++;
                    }
                }
            }
            catch (Exception)
            {
                failed++;
            }

            return (freed, deleted, failed, null);
        }
    }
}



