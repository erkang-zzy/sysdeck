using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>
    /// 两按钮玻璃确认框（「先不清理 / 开始清理」这类）。
    /// 单独成类，避免和 <see cref="NoticeForm"/> 的 params 构造混在一起，导致参数被当成按钮文字。
    /// 正文一行放不下时会省略号截断，鼠标停上去用气泡显示完整内容。
    /// </summary>
    public sealed class ConfirmForm : GlassDialog
    {
        private const float BodyTop = 44f;
        private const float LineHeight = 21f;
        private const float FooterGap = 14f;
        private const float FooterArea = 48f;

        private readonly string _lead;
        private readonly string[] _lines;

        /// <summary>确认框要跑 ShowDialog，必须能激活，否则模态循环拿不到前台。</summary>
        protected override bool AllowActivation => true;

        private readonly List<RectangleF> _lineRects = new();
        private readonly List<string> _lineTexts = new();
        private readonly List<bool> _lineClipped = new();
        private readonly ToolTip _tip = new() { InitialDelay = 350, AutoPopDelay = 20000, ReshowDelay = 80, ShowAlways = true };
        private int _noteStart;
        private string _tipShown = string.Empty;

        /// <summary>完整说明（可以比 <see cref="_lines"/> 长）。设了它，鼠标停在正文上会显示全文。</summary>
        public string Detail { get; set; } = string.Empty;

        public ConfirmForm(string title, string lead, string okText, string cancelText, params string[] lines)
            : base(title, 420f, BodyTop + FooterGap + FooterArea +
                (string.IsNullOrEmpty(lead) ? 0f : LineHeight + 6f) + lines.Length * LineHeight)
        {
            _lead = lead ?? string.Empty;
            _lines = lines;

            // 后加的按钮靠右：取消在左，确认在右
            AddButton("cancel", string.IsNullOrEmpty(cancelText) ? "取消" : cancelText, false, 84f);
            AddButton("ok", string.IsNullOrEmpty(okText) ? "确定" : okText, true, 84f);
            FinishInit();
        }

        /// <summary>打开确认框，点确认返回 true。</summary>
        public static bool Ask(IWin32Window owner, string title, string lead, string okText, string cancelText,
            params string[] lines)
        {
            using var dialog = new ConfirmForm(title, lead, okText, cancelText, lines);
            dialog.TopMost = true;   // 和自家窗口同一 topmost 波段，别被 owner 盖住
            GlassDialog.PushModal();
            try { return dialog.ShowDialog(owner) == DialogResult.OK; }
            finally { GlassDialog.PopModal(); }
        }

        protected override void DrawBody(Graphics g)
        {
            _lineRects.Clear();
            _lineTexts.Clear();
            _lineClipped.Clear();

            var y = BodyTop;
            var width = LogicalWidth - 36f;

            if (_lead.Length > 0)
            {
                var rect = new RectangleF(18f, y, width, LineHeight);
                TextOut(g, _lead, FBold, Ink, rect);
                Remember(g, _lead, FBold, rect);
                y += LineHeight + 6f;
            }

            _noteStart = _lineRects.Count;

            foreach (var line in _lines)
            {
                var rect = new RectangleF(18f, y, width, LineHeight);
                TextOut(g, line, FBody, InkSoft, rect);
                Remember(g, line, FBody, rect);
                y += LineHeight;
            }
        }

        // 用 96 DPI 的离屏位图量字宽：正文是按逻辑坐标画的，直接拿带缩放变换的 g 去量会把高 DPI 算错
        private static readonly Bitmap MeasureSurface = new(1, 1);

        private void Remember(Graphics g, string text, Font font, RectangleF rect)
        {
            using var surface = Graphics.FromImage(MeasureSurface);
            using var format = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
            var measured = surface.MeasureString(text, font, new SizeF(4000f, 100f), format).Width;
            _lineRects.Add(rect);
            _lineTexts.Add(text);
            _lineClipped.Add(measured > rect.Width + 0.5f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (!Ready || _lineRects.Count == 0)
            {
                HideTip();
                return;
            }

            var scale = UiScale <= 0f ? 1f : UiScale;
            var p = new PointF(e.X / scale, e.Y / scale);

            var text = string.Empty;
            for (var i = 0; i < _lineRects.Count; i++)
            {
                if (!_lineRects[i].Contains(p)) continue;
                if (i >= _noteStart && Detail.Length > 0) text = Detail;
                else if (_lineClipped[i]) text = _lineTexts[i];
                break;
            }

            if (text == _tipShown) return;
            _tipShown = text;

            HideTip(false);
            if (text.Length > 0)
            {
                var cursor = PointToClient(Cursor.Position);
                _tip.Show(text, this, cursor.X + 12, cursor.Y + 18, 20000);
            }
        }

        protected override void OnMouseLeave(System.EventArgs e)
        {
            HideTip();
            base.OnMouseLeave(e);
        }

        protected override void OnFormClosed(System.Windows.Forms.FormClosedEventArgs e)
        {
            HideTip();
            _tip.Dispose();
            base.OnFormClosed(e);
        }

        private void HideTip(bool forget = true)
        {
            if (forget) _tipShown = string.Empty;
            try { _tip.Hide(this); } catch { }
        }

        protected override void Execute(string key)
        {
            if (key == "ok")
            {
                DialogResult = DialogResult.OK;
                Close();
            }
            else if (key == "cancel")
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }
    }
}