using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace SysDeck.Core
{
    /// <summary>远端 version.json 的内容。字段全部是平铺的，缺一个就当作无效。</summary>
    public sealed class UpdateInfo
    {
        public string Version = string.Empty;
        public int Code;
        public string Url = string.Empty;
        public long Size;
        public string Sha256 = string.Empty;

        /// <summary>用发布私钥对 sha256 字符串签的名（Base64）。没有签名的一律当无效清单。</summary>
        public string Sign = string.Empty;
        public string Notes = string.Empty;
    }

    /// <summary>
    /// 自更新：检查 → 下载校验 → 退出 → 替换 → 重启，失败回滚。
    /// 只认写死的 https 源，不做任何跳转跟随，包必须与 version.json 里的 SHA-256 一致。
    /// </summary>
    public static class Updater
    {
        // SysDeck 目前还没有自己的更新源（SysPilot 那个源只发 SysPilot 的包，绝不能拉过来）。
        // 留空就是"不联网"：手动检查只会提示未配置，启动时也不会静默请求。
        public const string BaseUrl = "";
        private const string ManifestName = "version.json";
        private const int TimeoutMs = 12000;

        /// <summary>最近一次失败的说明，给自检和提示窗用。</summary>
        public static string LastError { get; private set; } = string.Empty;

        static Updater()
        {
            // net48 默认不一定会协商 TLS 1.2，不显式开会在某些机器上直接"基础连接已关闭"
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            try { ServicePointManager.Expect100Continue = false; } catch { }
        }

        public static string InstallDir => AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        public static string ExePath => Path.Combine(InstallDir, "SysDeck.exe");

        /// <summary>
        /// 更新用的临时目录放在 %LOCALAPPDATA%\SysDeck\update，不落在 exe 旁边：
        /// 主程序放桌面上时，安装目录里不该凭空多出 update、.bak 这些文件。
        /// </summary>
        public static string UpdateDir
        {
            get
            {
                var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(root, "SysDeck", "update");
            }
        }

        /// <summary>更新时的旧版本副本，也放临时目录里，更新成功后直接删。</summary>
        public static string RollbackPath => Path.Combine(UpdateDir, "SysDeck.previous.exe");

        /// <summary>更新包、以及它的签名文件（内容是清单里的 sig）。</summary>
        public static string PackagePath => Path.Combine(UpdateDir, "SysDeck.exe.new");
        public static string PackageSigPath => PackagePath + ".sig";

        /// <summary>替身进程：把自身复制到 update 目录再跑，避免"自己替换自己"时文件被占用。</summary>
        public static string ApplyExePath => Path.Combine(UpdateDir, "SysDeckApply.exe");

        /// <summary>
        /// 本机是否带更新源（同目录有 SysDeckRelease.exe）。别人只拿一个 exe 去用的时候没有，
        /// 那种情况下不自动联网、也不尝试拉起服务，只保留手动「检查更新」。
        /// </summary>
        public static bool HasLocalSource => File.Exists(Path.Combine(InstallDir, "SysDeckRelease.exe"));

        public static Version AppVersion => typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);

        public static string VersionText
        {
            get { var v = AppVersion; return v.Major + "." + v.Minor + "." + v.Build; }
        }

        /// <summary>major*10000 + minor*100 + patch，整数比大小，避开 "0.1.9 比 0.1.10 大" 的字符串坑。</summary>
        public static int CurrentCode
        {
            get { var v = AppVersion; return v.Major * 10000 + v.Minor * 100 + v.Build; }
        }

        /// <summary>拉 version.json 并解析。网络、HTTP、JSON、字段任一环节不对都返回 false。</summary>
        public static bool TryCheck(out UpdateInfo? info, out string error)
        {
            info = null;
            error = string.Empty;

            if (string.IsNullOrEmpty(BaseUrl))
            {
                error = "SysDeck 还没有配置更新源";
                return false;
            }

            var text = HttpGetText(BaseUrl + ManifestName + "?t=" + DateTime.Now.Ticks, out error);
            if (text == null) return false;

            try
            {
                var json = new JavaScriptSerializer { MaxJsonLength = 1 << 20 };
                var dict = json.Deserialize<Dictionary<string, object>>(text);
                if (dict == null) { error = "version.json 不是对象"; return false; }

                var item = new UpdateInfo
                {
                    Version = Field(dict, "version"),
                    Code = (int)ToLong(Field(dict, "versionCode")),
                    Url = Field(dict, "url"),
                    Size = ToLong(Field(dict, "size")),
                    Sha256 = Field(dict, "sha256").Trim().ToLowerInvariant(),
                    Sign = Field(dict, "sig").Trim(),
                    Notes = Field(dict, "notes")
                };

                if (item.Version.Length == 0) { error = "缺少 version"; return false; }
                if (item.Code <= 0) { error = "versionCode 无效"; return false; }
                if (item.Sha256.Length != 64) { error = "sha256 格式不对"; return false; }
                if (item.Size <= 0) { error = "size 无效"; return false; }
                if (item.Sign.Length == 0) { error = "清单没有签名，拒收"; return false; }
                if (!VerifySignature(item.Sha256, item.Sign)) { error = "清单签名校验失败"; return false; }

                if (item.Url.Length == 0) item.Url = BaseUrl + "SysDeck.exe";
                if (item.Url.StartsWith("/", StringComparison.Ordinal)) item.Url = BaseUrl + item.Url.TrimStart('/');
                if (!item.Url.StartsWith(BaseUrl, StringComparison.OrdinalIgnoreCase))
                {
                    error = "包地址不在允许的源上：" + item.Url;
                    return false;
                }

                info = item;
                return true;
            }
            catch (Exception ex)
            {
                error = "解析 version.json 失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>下载并边写边算 SHA-256；大小或哈希不符就把文件删掉。</summary>
        public static bool TryDownload(UpdateInfo info, string targetPath, out string error)
        {
            error = string.Empty;

            // 没签名或签名不对，连下载都不做
            if (!VerifySignature(info.Sha256, info.Sign))
            {
                error = "清单签名无效，拒绝下载";
                return false;
            }

            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            try
            {
                using var resp = GetResponseFollowingWhitelistRedirect(info.Url);
                if (resp.StatusCode != HttpStatusCode.OK)
                {
                    error = "下载返回 HTTP " + (int)resp.StatusCode;
                    return false;
                }

                long written = 0;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var source = resp.GetResponseStream())
                using (var file = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[64 * 1024];
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        file.Write(buffer, 0, read);
                        hash.AppendData(buffer, 0, read);
                        written += read;
                    }
                }

                if (written != info.Size)
                {
                    TryDelete(targetPath);
                    error = "大小不符：期望 " + info.Size + "，实际 " + written;
                    return false;
                }

                if (!LooksLikeExe(targetPath))
                {
                    TryDelete(targetPath);
                    error = "下载到的不是可执行文件";
                    return false;
                }

                var actual = ToHex(hash.GetHashAndReset());
                if (!string.Equals(actual, info.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(targetPath);
                    error = "SHA-256 校验失败";
                    return false;
                }

                // 把签名一起落盘：替身进程替换前会再验一次，没有签名就不许换
                try { File.WriteAllText(targetPath + ".sig", info.Sign, Encoding.ASCII); }
                catch (Exception ex)
                {
                    TryDelete(targetPath);
                    error = "签名文件写入失败：" + ex.Message;
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                TryDelete(targetPath);
                error = "下载失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 把自己复制成 update\SysDeckApply.exe 再带参启动：替身跑，本体退出后就不占文件了。
        /// 目标 exe 的完整路径随参数传过去，替身的工作目录不在安装目录也能找对地方。
        /// </summary>
        public static bool LaunchApply(string packagePath, out string error)
        {
            error = string.Empty;
            try
            {
                Directory.CreateDirectory(UpdateDir);

                var self = Process.GetCurrentProcess().MainModule?.FileName ?? ExePath;
                var apply = ApplyExePath;
                File.Copy(self, apply, true);

                var args = "--apply-update \"" + packagePath + "\" " +
                           Process.GetCurrentProcess().Id + " \"" + ExePath + "\"";

                var psi = new ProcessStartInfo(apply, args)
                {
                    WorkingDirectory = InstallDir,
                    UseShellExecute = false
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                error = "拉起更新进程失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 更新进程本体：等旧进程退出 → exe 改名 .bak → 新包落位 → 启动。
        /// 任何一步失败都把 .bak 改回去，新版本启动即崩溃也会回滚。
        /// </summary>
        public static int ApplyUpdate(string packagePath, int oldPid, string targetExe, out string detail)
        {
            detail = string.Empty;

            // 替身带着参数跑，而本进程是管理员权限：只能替换本程序自己的 exe，包只能来自更新目录，
            // 而且包必须带得上签名。否则任何本机程序都能借我们做一次「管理员身份覆盖任意 exe 并执行」。
            string exe;
            string pkg;
            try
            {
                exe = Path.GetFullPath(targetExe ?? string.Empty);
                pkg = Path.GetFullPath(packagePath ?? string.Empty);
            }
            catch (Exception ex)
            {
                detail = "路径无效：" + ex.Message;
                return 3;
            }

            if (!string.Equals(Path.GetFileName(exe), "SysDeck.exe", StringComparison.OrdinalIgnoreCase) || !IsOurExe(exe))
            {
                detail = "目标不是本程序的 exe，拒绝执行：" + exe;
                return 3;
            }

            var updateDir = Path.GetFullPath(UpdateDir) + Path.DirectorySeparatorChar;
            if (!pkg.StartsWith(updateDir, StringComparison.OrdinalIgnoreCase))
            {
                detail = "更新包不在更新目录，拒绝执行：" + pkg;
                return 3;
            }

            if (!VerifyPackageSignature(pkg, out var sigError))
            {
                detail = sigError;
                return 3;
            }

            packagePath = pkg;

            // 旧版本副本也放更新目录，不在 exe 旁边留任何东西
            var bak = RollbackPath;

            try
            {
                if (oldPid > 0)
                {
                    try
                    {
                        var old = Process.GetProcessById(oldPid);
                        if (!old.WaitForExit(20000))
                        {
                            detail = "旧进程 20 秒内没有退出";
                            return 2;
                        }
                    }
                    catch (ArgumentException)
                    {
                        // 已经退出了
                    }
                }

                if (!File.Exists(packagePath))
                {
                    detail = "新包不见了：" + packagePath;
                    return 3;
                }

                if (!LooksLikeExe(packagePath))
                {
                    detail = "新包不是有效的 exe：" + packagePath;
                    return 3;
                }

                if (!WaitUnlocked(exe, 12000))
                {
                    detail = "SysDeck.exe 一直处于占用状态";
                    return 4;
                }

                try { if (File.Exists(bak)) File.Delete(bak); } catch { }

                try
                {
                    File.Move(exe, bak);
                }
                catch (Exception ex)
                {
                    detail = "备份旧版本失败：" + ex.Message;
                    return 5;
                }

                try
                {
                    File.Copy(packagePath, exe, true);
                    File.SetLastWriteTime(exe, DateTime.Now);
                }
                catch (Exception ex)
                {
                    detail = "写入新版本失败：" + ex.Message;
                    Restore(bak, exe);
                    return 6;
                }

                Process? started = null;
                try
                {
                    started = Process.Start(new ProcessStartInfo(exe)
                    {
                        WorkingDirectory = Path.GetDirectoryName(exe) ?? InstallDir,
                        UseShellExecute = false,
                        ErrorDialog = false
                    });
                }
                catch (Exception ex)
                {
                    detail = "启动新版本失败：" + ex.Message;
                    Restore(bak, exe);
                    return 7;
                }

                // 新版本要是开机就崩（3 秒内带着非 0 退出码结束），直接把旧版本换回来
                if (started != null)
                {
                    try
                    {
                        if (started.WaitForExit(4000))
                        {
                            var code = started.ExitCode;
                            started.Dispose();
                            if (code != 0)
                            {
                                detail = "新版本启动即退出（" + code + "），已回滚";
                                Restore(bak, exe);
                                return 8;
                            }
                        }
                    }
                    catch { }
                }

                // 新版起来没崩，回滚点和包都没用了：安装目录里始终只有那一个 exe
                try { if (File.Exists(bak)) File.Delete(bak); } catch { }
                TryDelete(packagePath);
                TryDelete(PackageSigPath);

                // 替身自己就住在更新目录里，这一删多半会失败，留给下次启动的 CleanupResidue
                try { Directory.Delete(UpdateDir, true); } catch { }
                detail = "ok";
                return 0;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return 9;
            }
        }

        /// <summary>
        /// 顺手把本机的更新源拉起来（安装目录里有 SysDeckRelease.exe 才做）。
        /// 计划任务在部分机器上注册会被系统直接拒掉，改成由程序自己起，效果一样。
        /// </summary>
        public static void EnsureServer()
        {
            try
            {
                var exe = Path.Combine(InstallDir, "SysDeckRelease.exe");
                var root = Path.Combine(InstallDir, "release");
                if (!File.Exists(exe) || !Directory.Exists(root)) return;

                // 已经在监听就别再起一个（连一下就知道）
                try
                {
                    using var probe = new System.Net.Sockets.TcpClient();
                    var task = probe.ConnectAsync("127.0.0.1", 8010);
                    if (task.Wait(400) && probe.Connected) return;
                }
                catch { }

                Process.Start(new ProcessStartInfo(exe, "\"" + root + "\" 8010")
                {
                    WorkingDirectory = InstallDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
            }
            catch
            {
                // 起不来只是没法自更新，不影响监控本身
            }
        }

        /// <summary>
        /// 启动时清掉上次残留的包、回滚点和空的更新目录；
        /// 顺手把老版本留在安装目录里的 update\ 和 .bak 清掉（0.1.30 起不再往 exe 旁边写东西）。
        /// </summary>
        public static void CleanupResidue()
        {
            try
            {
                if (!Directory.Exists(UpdateDir))
                {
                    // 没有就算了，但老的残留还是要清
                }
                else
                {
                    foreach (var file in Directory.GetFiles(UpdateDir))
                    {
                        if (file.EndsWith(".new", StringComparison.OrdinalIgnoreCase) ||
                            file.EndsWith(".new.sig", StringComparison.OrdinalIgnoreCase) ||
                            file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                            file.EndsWith(".previous.exe", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(file, ApplyExePath, StringComparison.OrdinalIgnoreCase))
                            TryDelete(file);
                    }
                    if (Directory.GetFileSystemEntries(UpdateDir).Length == 0) Directory.Delete(UpdateDir, true);
                }

                // 迁移：以前版本把 update 和 .bak 写在 exe 旁边，这里替它们收尾。
                // 但 exe 旁名为 update 的目录未必是我们的（程序放桌面/项目目录时很常见）：
                // 根目录是 junction/符号链接跳过；目录里只要有白名单外的文件就整目录跳过；
                // 只删确切的已知残留文件名，目录空了才删目录，绝不整目录递归删。
                try
                {
                    var legacyUpdate = Path.Combine(InstallDir, "update");
                    if (Directory.Exists(legacyUpdate) &&
                        (File.GetAttributes(legacyUpdate) & FileAttributes.ReparsePoint) == 0)
                    {
                        var known = new[] { "SysDeck.exe.new", "SysDeck.exe.new.sig",
                                            "SysDeck.previous.exe", "SysDeckApply.exe" };
                        var entries = Directory.GetFileSystemEntries(legacyUpdate);
                        var onlyKnown = true;
                        foreach (var entry in entries)
                        {
                            var name = Path.GetFileName(entry);
                            var match = false;
                            foreach (var k in known)
                                if (string.Equals(name, k, StringComparison.OrdinalIgnoreCase)) match = true;
                            if (!match || Directory.Exists(entry)) onlyKnown = false;
                        }
                        if (onlyKnown)
                        {
                            foreach (var name in known)
                            {
                                var file = Path.Combine(legacyUpdate, name);
                                if (File.Exists(file)) TryDelete(file);
                            }
                            if (Directory.GetFileSystemEntries(legacyUpdate).Length == 0)
                                Directory.Delete(legacyUpdate, false);
                        }
                    }
                }
                catch { }
                try { if (File.Exists(ExePath + ".bak")) TryDelete(ExePath + ".bak"); } catch { }
            }
            catch { }
        }

        private const string AppProductName = "SysDeck";

        /// <summary>目标文件是不是本程序的 exe——替身是提权跑的，不能让它被借去覆盖别的程序。</summary>
        private static bool IsOurExe(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var vi = FileVersionInfo.GetVersionInfo(path);
                return string.Equals(vi.ProductName, AppProductName, StringComparison.Ordinal)
                    || string.Equals(vi.CompanyName, "zzy", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>更新包必须带 .sig，且签名要对得上包里实际内容的 SHA-256。</summary>
        private static bool VerifyPackageSignature(string packagePath, out string error)
        {
            error = string.Empty;
            try
            {
                var sigPath = packagePath + ".sig";
                if (!File.Exists(sigPath))
                {
                    error = "更新包没有签名文件，拒收";
                    return false;
                }

                var sig = File.ReadAllText(sigPath).Trim();
                if (sig.Length == 0)
                {
                    error = "签名文件是空的，拒收";
                    return false;
                }

                if (!VerifySignature(Sha256Hex(packagePath), sig))
                {
                    error = "更新包签名校验失败，拒收";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "校验更新包签名出错：" + ex.Message;
                return false;
            }
        }

        private static string Sha256Hex(string path)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return ToHex(sha.ComputeHash(fs));
        }

        private static void Restore(string bak, string exe)
        {
            try
            {
                for (var i = 0; i < 10; i++)
                {
                    try { if (File.Exists(exe)) File.Delete(exe); } catch { }
                    try { if (File.Exists(bak)) File.Move(bak, exe); } catch { }
                    if (File.Exists(exe) && !File.Exists(bak)) break;
                    Thread.Sleep(300);
                }
                Process.Start(new ProcessStartInfo(exe)
                {
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? InstallDir,
                    UseShellExecute = false,
                    ErrorDialog = false
                });
            }
            catch { }
        }

        private static HttpWebRequest BuildRequest(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = TimeoutMs;
            req.ReadWriteTimeout = TimeoutMs;
            req.AllowAutoRedirect = false;          // 不自动跳转：只允许下面手动跟一次白名单主机
            req.UserAgent = "SysDeck/" + VersionText;
            req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            return req;
        }

        /// <summary>
        /// 发请求并手动跟最多一次跳转，只允许跳到 GitHub Release 资产主机（https）。
        /// 自建源不跳转时行为与原来一致；换 GitHub 源时资产 302 不再直接失败。
        /// 跳转目标仍要过后面的大小/SHA-256/签名校验，白名单只是防跳去任意站点。
        /// </summary>
        private static HttpWebResponse GetResponseFollowingWhitelistRedirect(string url)
        {
            var resp = (HttpWebResponse)BuildRequest(url).GetResponse();
            var code = (int)resp.StatusCode;
            if (code != 301 && code != 302 && code != 307 && code != 308) return resp;

            var location = resp.Headers["Location"];
            resp.Close();
            if (string.IsNullOrEmpty(location)
                || !Uri.TryCreate(location, UriKind.Absolute, out var target)
                || target.Scheme != Uri.UriSchemeHttps
                || !(target.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                     || target.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                     || target.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("更新源跳转到不允许的地址：" + (location ?? "(空)"));

            return (HttpWebResponse)BuildRequest(target.ToString()).GetResponse();
        }

        private static string? HttpGetText(string url, out string error)
        {
            error = string.Empty;
            try
            {
                using var resp = GetResponseFollowingWhitelistRedirect(url);
                if (resp.StatusCode != HttpStatusCode.OK)
                {
                    error = "HTTP " + (int)resp.StatusCode;
                    return null;
                }

                using var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// 只认完整 PE：MZ 头 + e_lfanew 指向 "PE\0\0" + x86/x64 机器码。
        /// 只看 MZ 不够——结构假的文件一旦被塞进安装目录，Windows 会弹"不支持的 16 位应用程序"并卡在那儿。
        /// </summary>
        private static bool LooksLikeExe(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                if (new FileInfo(path).Length < 1024) return false;

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var head = new byte[1024];
                var read = fs.Read(head, 0, head.Length);
                if (read < 128) return false;
                if (head[0] != 0x4D || head[1] != 0x5A) return false;                 // MZ

                var pe = BitConverter.ToInt32(head, 0x3C);
                if (pe < 0x40 || pe > read - 6) return false;
                if (head[pe] != 0x50 || head[pe + 1] != 0x45 || head[pe + 2] != 0 || head[pe + 3] != 0) return false;  // PE\0\0

                var machine = BitConverter.ToUInt16(head, pe + 4);
                return machine == 0x014C || machine == 0x8664 || machine == 0xAA64;
            }
            catch
            {
                return false;
            }
        }

        private static bool WaitUnlocked(string path, int timeoutMs)
        {
            var end = Environment.TickCount + timeoutMs;
            while (Environment.TickCount < end)
            {
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    return true;
                }
                catch (IOException) { Thread.Sleep(200); }
                catch (UnauthorizedAccessException) { Thread.Sleep(200); }
            }
            return false;
        }

        private static string Field(Dictionary<string, object> dict, string key)
        {
            return dict.TryGetValue(key, out var value) && value != null ? Convert.ToString(value) ?? string.Empty : string.Empty;
        }

        private static long ToLong(string text)
        {
            return long.TryParse(text, out var value) ? value : 0;
        }

        /// <summary>
        /// 发布公钥：只放公钥，私钥留在开发机 %SysDeck%\keys 里，不进任何发布产物。
        /// 清单里的 sha256 先用它验签，再用验过的 sha256 校验下载到的包，两层都对才替换。
        /// </summary>
        private const string UpdatePublicKeyXml =
            "<RSAKeyValue><Modulus>wcqv8gHu5oTyX8DxhHDUAQHBG7p5QT4ZdK71LGiYlYcQTBh1RiO7ilILp9rwczHbNxqg1q1Yaha4gMJTkxbvFA+tr632kb7rqHRvLGXtiqSoUrawhcx77XAZNqk6WL93UGwygFlnDdmuuK1KNAZiNq4CMdWSUi2vSjAEPs9RIgnrq072fIfzmVAthJ+aAWX9vyUnYZkyMMbu0XPR/+ig5gWeH0hOjadAq2RSj6xtTa3o14iP+aUJoo9stOONRH2D+akBpFWXuPjWzGmJN/BrSPSBrvCUxhgcVLilkzQaXoD7pB5iqWqijhGE6CsYTCjNccPyf/FrbPq7oSFWDLu+9Q==</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        /// <summary>验签：签名对象是 sha256 的 64 位小写十六进制字符串。</summary>
        public static bool VerifySignature(string sha256Hex, string signatureBase64)
        {
            try
            {
                if (sha256Hex.Length != 64 || signatureBase64.Length == 0) return false;

                var signature = Convert.FromBase64String(signatureBase64);
                using var rsa = new RSACryptoServiceProvider();
                rsa.FromXmlString(UpdatePublicKeyXml);
                var data = Encoding.ASCII.GetBytes(sha256Hex.ToLowerInvariant());
                return rsa.VerifyData(data, "SHA256", signature);
            }
            catch
            {
                return false;
            }
        }

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}