using System.Drawing;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>
    /// 轻量提示窗：和主界面同一套分层玻璃，不再弹系统 MessageBox。
    /// 只有一条「知道了」，点击或右上角关闭即可。需要「取消/确认」请用 <see cref="ConfirmForm"/>。
    /// </summary>
    public sealed class NoticeForm : GlassDialog
    {
        private const float BodyTop = 44f;
        private const float LineHeight = 21f;
        private const float FooterGap = 14f;
        private const float FooterArea = 48f;

        private readonly string[] _lines;
        private readonly string _lead;

        /// <param name="lead">顶部加粗的一句话，可为空。</param>
        /// <param name="lines">正文行，逐行绘制。</param>
        public NoticeForm(string title, string lead, params string[] lines)
            : base(title, 420f, BodyTop + FooterGap + FooterArea +
                (string.IsNullOrEmpty(lead) ? 0f : LineHeight + 6f) + lines.Length * LineHeight)
        {
            _lead = lead ?? string.Empty;
            _lines = lines;

            // 提示窗不跟着主窗/二级页跑，统一摆在主屏正中间（关于、优化结束这类弹窗都要求居中）。
            // 必须在首次显示前就摆好位置；等 Shown 再挪会出现"先闪在别处、再瞬移"。
            StartPosition = FormStartPosition.Manual;
            var area = Screen.PrimaryScreen!.WorkingArea;
            Location = new Point(
                area.Left + (area.Width - Width) / 2,
                area.Top + (area.Height - Height) / 2);

            AddButton("ok", "知道了", true, 84f);
            FinishInit();
        }

        protected override void DrawBody(Graphics g)
        {
            var y = BodyTop;

            if (_lead.Length > 0)
            {
                TextOut(g, _lead, FBold, Ink, new RectangleF(18f, y, LogicalWidth - 36f, LineHeight));
                y += LineHeight + 6f;
            }

            foreach (var line in _lines)
            {
                TextOut(g, line, FBody, InkSoft, new RectangleF(18f, y, LogicalWidth - 36f, LineHeight));
                y += LineHeight;
            }
        }

        /// <summary>
        /// 普通窗显示 + 自动抢前台（P5）：不再自设 TopMost，保留 ModalOpen 登记让长条/球的置顶重申让路。
        /// Show 抛异常时计数必须释放（try/catch），关闭时注销一次。所有 NoticeForm 都应走这里，不要直接 Show。
        /// </summary>
        public NoticeForm ShowAndActivate(IWin32Window owner)
        {
            if (owner is Control control) Invoker = control;
            GlassDialog.PushModal();
            bool popped = false;
            void PopOnce() { if (!popped) { popped = true; GlassDialog.PopModal(); } }
            FormClosed += (_, _) => PopOnce();
            try { Show(owner); }
            catch { PopOnce(); throw; }
            BringToFront();
            TryActivateAutomatically(this, "NoticeForm");
            return this;
        }

        protected override void Execute(string key)
        {
            if (key == "ok") Close();
        }
    }
}


