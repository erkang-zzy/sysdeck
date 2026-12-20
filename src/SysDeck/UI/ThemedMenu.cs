using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>
    /// 托盘图标 / 任务栏小球的右键菜单：跟主界面同一套主题自绘（圆角、浅色深色都跟得上），
    /// 每一项都带一点内边距，菜单不至于挤成一行行小字。
    /// </summary>
    internal static class ThemedMenu
    {
        /// <summary>量菜单展开耗时用：设了 SYSDeck_MENUTIME=1 才写 %LOCALAPPDATA%\SysDeck\menu-time.log。</summary>
        internal static class Timing
        {
            // 程序是提权跑的，环境变量不一定传得进来，所以另外认一个标记文件
            private static readonly string Marker = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "menu-time.on");
            private static readonly bool On = Environment.GetEnvironmentVariable("SYSDeck_MENUTIME") == "1" || System.IO.File.Exists(Marker);
            private static readonly string File = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "menu-time.log");
            private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

            internal static long Now => Clock.ElapsedMilliseconds;

            internal static void Write(string text)
            {
                if (!On) return;
                try
                {
                    var dir = System.IO.Path.GetDirectoryName(File);
                    if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.AppendAllText(File, Now + "ms  " + text + "\r\n", new System.Text.UTF8Encoding(true));
                }
                catch (Exception ex) { Console.WriteLine("menutime: " + ex.Message); }
            }
        }

        private static readonly System.Collections.Generic.Dictionary<ToolStripMenuItem, long> Opening = new();

        internal static ContextMenuStrip Create()
        {
            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                ShowCheckMargin = false,
                DropShadowEnabled = false,
                Font = new Font("Noto Sans SC", 9f),
                Padding = new Padding(5, 5, 5, 5),
                Renderer = new Renderer()
            };

            menu.Opening += (_, _) => { Timing.Write("根菜单 Opening"); ApplyColors(menu); };
            // 记住弹出时的位置：换完主题要按原位再拉起来，位置不能靠猜
            menu.Opened += (_, _) => { Round(menu); menu.Tag = menu.Bounds.Location; Timing.Write("根菜单 Opened"); };
            menu.SizeChanged += (_, _) => Round(menu);
            Smooth(menu);
            ApplyColors(menu);
            return menu;
        }

        /// <summary>自绘菜单开双缓冲：第一次铺满一屏字的时候不闪，体感就是"不卡"。</summary>
        private static void Smooth(ToolStrip strip)
        {
            try
            {
                typeof(ToolStrip).GetProperty("DoubleBuffered",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?.SetValue(strip, true, null);
            }
            catch { /* 反射拿不到就算了，不影响功能 */ }
        }

        /// <summary>
        /// 刷配色：以前每次拉开菜单都把几十个菜单项的 ForeColor/BackColor 重设一遍，
        /// 每设一次 WinForms 就量一次字、失效一次布局——一级级点下来就是"轻微卡顿"。
        /// 主题没换过就直接跳过。
        /// </summary>
        private static int _paintedVersion = -1;

        private static void ApplyColors(ContextMenuStrip menu)
        {
            if (_paintedVersion == Theme.Version) return;
            _paintedVersion = Theme.Version;

            var pal = Theme.P;
            menu.BackColor = pal.PlateTop;
            menu.ForeColor = pal.TextBody;
            foreach (ToolStripItem item in menu.Items) Paint(item, pal);
        }

        private static void Paint(ToolStripItem item, Palette pal)
        {
            item.ForeColor = pal.TextBody;
            item.BackColor = Color.Transparent;
            if (item is not ToolStripMenuItem owner) return;
            foreach (ToolStripItem child in owner.DropDownItems) Paint(child, pal);
        }

        private static void Round(Control menu)
        {
            if (menu.Width <= 0 || menu.Height <= 0) return;
            using var path = Path(new RectangleF(0f, 0f, menu.Width, menu.Height), 8f);
            var old = menu.Region;
            menu.Region = new Region(path);
            old?.Dispose();
        }

        internal static GraphicsPath Path(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(0.5f, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f)) * 2f;
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        /// <summary>一条菜单项：统一的内边距，点下去干活，干完把整串菜单收掉。</summary>
        internal static ToolStripMenuItem Item(string text, Action action)
        {
            var item = new ToolStripMenuItem(text) { Padding = new Padding(2, 4, 2, 4) };
            item.Click += (_, _) =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Core.Diag.Write($"菜单点击「{item.Text.Trim()}」");
                // 动作里可能弹确认框、可能直接退出程序：这期间先摘掉全局鼠标/键盘钩子。
                // 钩子回调跑在我们的 UI 线程上，线程一忙整机输入就被拖住，收尾阶段尤其明显。
                OutsideClick.Suspend();
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Core.Diag.Write($"菜单点击「{item.Text.Trim()}」抛异常：{ex.GetType().Name} {ex.Message}");
                }
                finally
                {
                    OutsideClick.Resume();
                }
                Core.Diag.Write($"菜单点击「{item.Text.Trim()}」动作完成 {Core.Diag.Ms(sw)}ms");
                CloseRoot(item);
            };
            return item;
        }

        /// <summary>
        /// 让菜单别自己消失：默认的 ToolStripDropDown 一遇到别的窗口抢焦点（我们自己那些置顶小窗很爱抢）
        /// 就整串收起来，菜单一长根本点不中。改成 AutoClose=false，再自己监听"点了菜单外面才关"。
        /// </summary>
        internal static void KeepOpen(ContextMenuStrip menu)
        {
            menu.AutoClose = false;
            menu.Opened += (_, _) =>
            {
                Relax(menu);
                OutsideClick.Attach(menu);
            };
            menu.Closed += (_, _) => OutsideClick.Detach(menu);
            // 菜单被直接销毁（程序退出时常见）也要把钩子摘干净，不能指望 Closed 一定到
            menu.Disposed += (_, _) => OutsideClick.DetachAll();
            // 子菜单是按需展开的，每次展开都重新松一遍
            menu.Opening += (_, _) => Relax(menu);
        }

        /// <summary>
        /// 预热：第一次展开子菜单时，WinForms 要现建下拉窗、现算布局、现量字，
        /// 这些都在鼠标点下去那一刻做，就是"点一下卡一下"。
        /// 启动后把每一级的下拉窗都提前建好、量好（只建不显示，屏幕上不会闪任何东西），
        /// 之后每次弹出都是热路径。
        /// </summary>
        internal static void Prewarm(ContextMenuStrip root)
        {
            if (root.IsDisposed) return;
            Warm(root);
        }

        private static void Warm(ToolStrip strip)
        {
            if (strip.IsDisposed) return;
            try
            {
                strip.CreateControl();                  // 建句柄（隐藏，不显示）
                strip.PerformLayout();
                _ = strip.GetPreferredSize(Size.Empty); // 把字量和行高算一遍
            }
            catch { /* 预热失败无所谓，别影响正常使用 */ }

            foreach (ToolStripItem child in strip.Items)
            {
                if (child is not ToolStripMenuItem owner || !owner.HasDropDownItems) continue;
                Warm(owner.DropDown);
            }
        }

        private const string Mutual = "keepopen";

        private static void Relax(ToolStrip item)
        {
            foreach (ToolStripItem child in item.Items)
            {
                if (child is not ToolStripMenuItem owner) continue;
                // 叶子项没有子菜单：别碰它的 DropDown，一碰 WinForms 就现造一个空下拉窗
                if (!owner.HasDropDownItems) continue;
                Smooth(owner.DropDown);
                owner.DropDown.AutoClose = false;
                // AutoClose=false 之后就没人管"兄弟菜单互斥"了，得自己来：
                // 展开一个就把同级的其它子菜单（连同它们的下级）收掉
                if (!ReferenceEquals(owner.DropDown.Tag, Mutual))
                {
                    owner.DropDown.Tag = Mutual;
                    owner.DropDownOpening += (_, _) =>
                    {
                        Opening[owner] = Timing.Now;
                        CloseSiblings(owner);
                    };
                    owner.DropDownOpened += (_, _) =>
                    {
                        if (Opening.TryGetValue(owner, out var start))
                        {
                            Timing.Write("展开 " + owner.Text + " 用时 " + (Timing.Now - start) + "ms");
                            Opening.Remove(owner);
                        }
                    };
                }
                Relax(owner.DropDown);
            }
        }

        private static void CloseSiblings(ToolStripMenuItem item)
        {
            if (item.Owner is not ToolStrip strip) return;
            foreach (ToolStripItem sibling in strip.Items)
            {
                if (ReferenceEquals(sibling, item)) continue;
                if (sibling is ToolStripMenuItem other && other.DropDown.Visible) CloseDeep(other);
            }
        }

        /// <summary>先收下面的，再收自己：不然父母先没了，子菜单会短暂浮空。</summary>
        private static void CloseDeep(ToolStripMenuItem item)
        {
            foreach (ToolStripItem child in item.DropDownItems)
                if (child is ToolStripMenuItem nested && nested.DropDown.Visible) CloseDeep(nested);
            item.DropDown.Close();
        }

        private static void CloseRoot(ToolStripItem item)
        {
            var chain = new System.Collections.Generic.List<ToolStripDropDown>();
            for (var drop = item.Owner as ToolStripDropDown; drop != null; drop = drop.OwnerItem?.Owner as ToolStripDropDown)
                chain.Add(drop);

            var root = chain.Count > 0 ? chain[chain.Count - 1] as ContextMenuStrip : null;

            // 子下拉窗（尤其正开着的那几级）先直接隐身，再关根菜单：
            // 只 Close 根时 WinForms 常把这些子窗留在屏幕上，之后它们变成拦点击的"挡板"，
            // 用户看到的就是"菜单卡死、点哪儿都没反应"。收完再补两轮延迟复查，防止被重开。
            HideDropdowns(chain, chain.Count - 1);

            try
            {
                if (root != null) root.Close(ToolStripDropDownCloseReason.ItemClicked);
                else if (chain.Count == 1) chain[0].Close(ToolStripDropDownCloseReason.ItemClicked);
            }
            catch { }

            // 这一次点击还在 WinForms 的菜单吸管里，很多关闭会被吞掉；
            // 等输入处理彻底结束后（60ms 后）再确认一遍，那时关得掉。
            ArmSweep(chain, root);
        }

        private static System.Windows.Forms.Timer? _sweepTimer;

        private static void ArmSweep(System.Collections.Generic.List<ToolStripDropDown> chain, ContextMenuStrip? root)
        {
            _sweepTimer?.Stop();
            _sweepTimer?.Dispose();
            var timer = new System.Windows.Forms.Timer { Interval = 60 };
            _sweepTimer = timer;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();
                if (ReferenceEquals(_sweepTimer, timer)) _sweepTimer = null;
                Sweep(chain, root);
            };
            timer.Start();
        }

        /// <summary>把下拉窗真的从屏幕上去掉：先按到可见性，不行就直接走 Win32 藏窗口。</summary>
        private static void HideDropdowns(System.Collections.Generic.List<ToolStripDropDown> chain, int count)
        {
            for (var i = 0; i < count && i < chain.Count; i++)
            {
                var drop = chain[i];
                try { drop.Visible = false; } catch { }
                if (!drop.Visible) continue;
                try { drop.Close(ToolStripDropDownCloseReason.ItemClicked); } catch { }
                if (!drop.Visible) continue;
                try
                {
                    if (drop.IsHandleCreated) ShowWindow(drop.Handle, SwHide);
                }
                catch { }
            }
        }

        private const int SwHide = 0;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int cmd);

        /// <summary>推迟一拍再确认一遍：还有没收回的直接隐身，绝不把挡板留在屏幕上。</summary>
        private static void Sweep(System.Collections.Generic.List<ToolStripDropDown> chain, ContextMenuStrip? root)
        {
            HideDropdowns(chain, chain.Count);

            if (root != null && root.Visible)
            {
                try { root.Close(ToolStripDropDownCloseReason.ItemClicked); } catch { }
            }

            Core.Diag.Write($"菜单收起：链长={chain.Count} 首轮残留=" +
                System.Linq.Enumerable.Count(chain, d => d.Visible));
        }

        /// <summary>「主题」子菜单：三套主题，当前那套前面打勾，换完立刻生效。</summary>
        internal static ToolStripMenuItem ThemeMenu(Action<ThemeKind> apply)
        {
            var root = new ToolStripMenuItem("主题") { Padding = new Padding(2, 4, 2, 4) };
            var kinds = new[] { ThemeKind.Frost, ThemeKind.Night, ThemeKind.Sand };

            foreach (var kind in kinds)
            {
                var target = kind;
                var item = Item(Theme.NameOf(kind), () =>
                {
                    // 点完主题别让菜单跟着关掉：等它收完按原位置再拉起来，子菜单直接展开，方便连着对比
                    var menu = root.Owner as ContextMenuStrip;
                    var pos = menu?.Tag is Point p ? p : menu?.Bounds.Location ?? Point.Empty;
                    apply(target);
                    if (menu != null) Reopen(menu, root, pos);
                });
                item.Tag = kind;
                root.DropDownItems.Add(item);
            }

            root.DropDownOpening += (_, _) =>
            {
                foreach (ToolStripItem raw in root.DropDownItems)
                {
                    if (raw is not ToolStripMenuItem item || item.Tag is not ThemeKind kind) continue;
                    item.Text = (Theme.Kind == kind ? "✓  " : "     ") + Theme.NameOf(kind);
                }
            };

            return root;
        }

        /// <summary>菜单被点关掉了：等它收干净，按原位置重新弹出来，并把主题子菜单展开。</summary>
        private static void Reopen(ContextMenuStrip menu, ToolStripMenuItem root, Point location)
        {
            var timer = new System.Windows.Forms.Timer { Interval = 90 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();

                if (menu.IsDisposed || root.IsDisposed || root.DropDown.IsDisposed) return;
                if (menu.Visible) return;

                menu.Show(location);
                root.ShowDropDown();
            };
            timer.Start();
        }

        /// <summary>
        /// 只负责一件事：菜单开着的时候，鼠标点到菜单外面（或按 Esc）就把菜单关掉。
        ///
        /// 早先这里挂的是 WH_MOUSE_LL / WH_KEYBOARD_LL 全局钩子，代价很隐蔽：低层钩子的回调
        /// 跑在装钩子的线程（我们的 UI 线程）上，只要那一刻 UI 线程在忙——比如退出时释放传感器、
        /// 弹确认框——整机的鼠标输入都得排队等我们，用户看到的就是"移动鼠标卡住"。
        /// 实测还发现菜单收掉后钩子会漏挂（AutoClose=false 时 Closed 不一定触发）。
        /// 现在改成 35ms 轮询按键状态：不碰输入链，任何时候都不会拖住鼠标。
        /// </summary>
        internal static class OutsideClick
        {
            private static ContextMenuStrip? _root;
            private static ContextMenuStrip? _suspended;
            private static System.Windows.Forms.Timer? _poll;
            private static bool _leftDown;
            private static bool _escDown;

            internal static void Poke() { if (_root is { } r) CloseLater(r); }

            /// <summary>当前是否在盯（自检 / 退出前检查用，语义沿用"有没有在监听外面点击"）。</summary>
            internal static bool IsHooked => _poll != null;

            internal static void Attach(ContextMenuStrip root)
            {
                _root = root;
                StartPoll();
            }

            internal static void Detach(ContextMenuStrip root)
            {
                if (!ReferenceEquals(_root, root)) return;
                _root = null;
                StopPoll();
            }

            /// <summary>立刻停止监听并断开引用：退出流程一开始就调它，别让任何东西留到进程收尾。</summary>
            internal static void DetachAll()
            {
                _root = null;
                _suspended = null;
                StopPoll();
            }

            /// <summary>动作执行期间暂停监听（可能弹确认框、可能直接退出程序），菜单还开着再接着盯。</summary>
            internal static void Suspend()
            {
                if (_root == null) return;
                _suspended = _root;
                StopPoll();
            }

            internal static void Resume()
            {
                var root = _suspended;
                _suspended = null;
                if (root is not { IsDisposed: false }) return;
                if (!root.Visible) return;
                _root = root;
                StartPoll();
            }

            private static void StartPoll()
            {
                if (_poll != null) return;
                _leftDown = Down(VkLButton);
                _escDown = Down(VkEscape);
                _poll = new System.Windows.Forms.Timer { Interval = 35 };
                _poll.Tick += (_, _) => Poll();
                _poll.Start();
            }

            private static void StopPoll()
            {
                var timer = _poll;
                _poll = null;
                _leftDown = false;
                _escDown = false;
                if (timer == null) return;
                try { timer.Stop(); timer.Dispose(); } catch { /* 收尾阶段随手 */ }
            }

            private static void Poll()
            {
                var root = _root;
                // 菜单被收起来（或被销毁）就停：不然这个 35ms 的定时器会在后台一直空转
                if (root is not { IsDisposed: false } || !root.Visible) { StopPoll(); return; }

                // 只在"刚按下"那一拍判一次：按住不放不会连着收层
                var left = Down(VkLButton);
                if (left && !_leftDown && !Inside(root, Cursor.Position)) CloseLater(root);
                _leftDown = left;

                var esc = Down(VkEscape);
                if (esc && !_escDown) CloseLater(root);
                _escDown = esc;
            }

            private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

            private static void CloseLater(ContextMenuStrip root)
            {
                try
                {
                    if (root.IsDisposed) return;
                    root.BeginInvoke(new Action(() =>
                    {
                        if (root.IsDisposed) return;
                        // 点外面一次只收一层：先收最深那级，收完还想收就再点一次
                        var deepest = Deepest(root);
                        if (deepest != null) deepest.Close();
                        else root.Close();
                    }));
                }
                catch
                {
                    // 菜单已经收了就算了
                }
            }

            /// <summary>从根往下找最深的一个还开着的子菜单；没有就返回 null。</summary>
            private static ToolStripDropDown? Deepest(ToolStrip strip)
            {
                ToolStripDropDown? found = null;
                foreach (ToolStripItem item in strip.Items)
                {
                    if (item is not ToolStripMenuItem owner) continue;
                    var drop = owner.DropDown;
                    if (!drop.Visible) continue;
                    found = Deepest(drop) ?? drop;
                }
                return found;
            }

            /// <summary>点的地方是不是落在菜单（含展开的子菜单）里。</summary>
            private static bool Inside(ContextMenuStrip root, Point screen)
            {
                if (root.Visible && root.Bounds.Contains(screen)) return true;
                return InsideAny(root, screen);
            }

            private static bool InsideAny(ToolStrip strip, Point screen)
            {
                foreach (ToolStripItem item in strip.Items)
                {
                    if (item is not ToolStripMenuItem owner) continue;
                    var drop = owner.DropDown;
                    if (!drop.Visible) continue;
                    if (drop.Bounds.Contains(screen)) return true;
                    if (InsideAny(drop, screen)) return true;
                }
                return false;
            }

            private const int VkLButton = 0x01;
            private const int VkEscape = 0x1B;

            [DllImport("user32.dll")]
            private static extern short GetAsyncKeyState(int vKey);
        }

        private sealed class Renderer : ToolStripRenderer        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                var pal = Theme.P;
                using var fill = new SolidBrush(pal.PlateTop);
                e.Graphics.FillRectangle(fill, new Rectangle(Point.Empty, e.ToolStrip.Size));
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                var pal = Theme.P;
                using var pen = new Pen(Color.FromArgb(pal.Light ? 64 : 30, pal.Edge), 1f);
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected && !e.Item.Pressed) return;

                var pal = Theme.P;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                var rect = new RectangleF(2f, 1f, e.Item.Width - 4f, e.Item.Height - 2f);
                using var path = Path(rect, 5f);
                // 浅底上white 根本看不见，浅色主题改用强调色淡淡铺一层
                var color = pal.Light
                    ? Color.FromArgb(e.Item.Pressed ? 46 : 28, pal.Accent)
                    : Color.FromArgb(e.Item.Pressed ? pal.CellPress : pal.CellHover, 255, 255, 255);
                using var fill = new SolidBrush(color);
                g.FillPath(fill, path);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                var pal = Theme.P;
                var color = !e.Item.Enabled ? pal.TextFaint
                    : e.Item.Selected ? pal.TextStrong
                    : pal.TextBody;
                var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont ?? e.Item.Font, e.TextRectangle, color, flags);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                var pal = Theme.P;
                var y = e.Item.Height / 2;
                using var pen = new Pen(pal.Divider, 1f);
                e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                var pal = Theme.P;
                var r = e.ArrowRectangle;
                var cx = r.X + r.Width / 2f;
                var cy = r.Y + r.Height / 2f;
                using var pen = new Pen(e.Item.Selected ? pal.TextStrong : pal.TextMuted, 1.4f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.DrawLine(pen, cx - 1.6f, cy - 2.6f, cx + 1.4f, cy);
                e.Graphics.DrawLine(pen, cx + 1.4f, cy, cx - 1.6f, cy + 2.6f);
            }
        }
    }
}
