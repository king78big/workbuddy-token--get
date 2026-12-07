/* WinUI 3 风格的基础控件。
 *
 * 为什么自己画：WinForms 原生控件是 Win32 那套方角灰底，跟 WinUI 3 差得远。
 * 这里只用 GDI+ 画圆角矩形、圆、药丸，不引任何第三方库，编译仍然是单文件 exe。
 *
 * 注意：目标是 .NET Framework 4.8 自带的 csc.exe（C# 5），
 * 所以不能写字符串插值、?.、nameof、表达式体成员。
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WbExtractor
{
    internal static class Theme
    {
        // WinUI 3 浅色主题的实际取值
        public static readonly Color Page = Color.FromArgb(0xF3, 0xF3, 0xF3);
        public static readonly Color Card = Color.FromArgb(0xFC, 0xFC, 0xFC);
        public static readonly Color Stroke = Color.FromArgb(0xE5, 0xE5, 0xE5);
        public static readonly Color Text = Color.FromArgb(0x1A, 0x1A, 0x1A);
        public static readonly Color Text2 = Color.FromArgb(0x5D, 0x5D, 0x5D);
        public static readonly Color Text3 = Color.FromArgb(0x8A, 0x8A, 0x8A);
        public static readonly Color Accent = Color.FromArgb(0x00, 0x5F, 0xB8);
        public static readonly Color AccentHover = Color.FromArgb(0x19, 0x6F, 0xC8);
        public static readonly Color Subtle = Color.FromArgb(0xF5, 0xF5, 0xF5);

        public static readonly Color OkBg = Color.FromArgb(0xDF, 0xF6, 0xDD);
        public static readonly Color OkFg = Color.FromArgb(0x0F, 0x7B, 0x0F);
        public static readonly Color BadBg = Color.FromArgb(0xFD, 0xE7, 0xE9);
        public static readonly Color BadFg = Color.FromArgb(0xC4, 0x2B, 0x1C);
        public static readonly Color WarnBg = Color.FromArgb(0xFF, 0xF4, 0xCE);
        public static readonly Color WarnFg = Color.FromArgb(0x9D, 0x5D, 0x00);
        public static readonly Color IdleBg = Color.FromArgb(0xEE, 0xEE, 0xEE);
        public static readonly Color IdleFg = Color.FromArgb(0x61, 0x61, 0x61);

        static string _ui = "Microsoft YaHei UI";
        static string _mono = "Consolas";
        static string _icon = "Segoe Fluent Icons";

        static HashSet<string> _families;

        public static bool HasFamily(string name)
        {
            if (_families == null)
            {
                _families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var col = new System.Drawing.Text.InstalledFontCollection())
                {
                    for (int i = 0; i < col.Families.Length; i++) _families.Add(col.Families[i].Name);
                }
            }
            return _families.Contains(name);
        }

        /// <summary>
        /// 挑字体。注意：new Font("不存在的族", 9f) 不会抛异常，WinForms 会静默回退到
        /// Microsoft Sans Serif，所以绝对不能用 try/catch 探测，必须查已安装族列表。
        /// 这一条踩过：图标全变豆腐块。
        /// </summary>
        public static void Probe()
        {
            if (!HasFamily("Microsoft YaHei UI")) _ui = "Segoe UI";
            if (!HasFamily("Consolas")) _mono = "Courier New";
            if (HasFamily("Segoe Fluent Icons")) _icon = "Segoe Fluent Icons";
            else if (HasFamily("Segoe MDL2 Assets")) _icon = "Segoe MDL2 Assets";
            else _icon = null;   // 没有图标字体就干脆不画图标，只留文字
        }

        // WinUI 用 px，WinForms 用 pt。96dpi 下 1px = 0.75pt。
        public static Font F(double px, bool bold)
        {
            return new Font(_ui, (float)(px * 0.75), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
        }
        public static Font Mono(double px) { return new Font(_mono, (float)(px * 0.75), FontStyle.Regular, GraphicsUnit.Point); }
        public static Font Icon(double px)
        {
            if (_icon == null) return F(px, false);
            return new Font(_icon, (float)(px * 0.75), FontStyle.Regular, GraphicsUnit.Point);
        }
        public static bool HasIcons { get { return _icon != null; } }
    }

    internal static class Draw
    {
        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            if (radius <= 0 || r.Width <= 0 || r.Height <= 0) { p.AddRectangle(r); return p; }
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, Rectangle r, int radius, Color c)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(r, radius))
            using (var b = new SolidBrush(c))
                g.FillPath(b, path);
        }

        public static void FillStroke(Graphics g, Rectangle r, int radius, Color fill, Color stroke)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(r, radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var pen = new Pen(stroke, 1f)) g.DrawPath(pen, path);
            }
        }

        public static Color AvatarColor(string seed)
        {
            if (string.IsNullOrEmpty(seed)) seed = "?";
            int h = 0;
            for (int i = 0; i < seed.Length; i++) h = (h * 31 + seed[i]) & 0x7FFFFFFF;
            Color[] pal = new Color[] {
                Color.FromArgb(0x4F, 0x6B, 0xD8), Color.FromArgb(0x2B, 0xA4, 0x71),
                Color.FromArgb(0xC2, 0x6A, 0x2B), Color.FromArgb(0x8B, 0x4F, 0xC2),
                Color.FromArgb(0xB8, 0x4A, 0x6B), Color.FromArgb(0x2B, 0x8C, 0xA4),
                Color.FromArgb(0x5C, 0x7A, 0x1F), Color.FromArgb(0xA4, 0x7B, 0x2B)
            };
            return pal[h % pal.Length];
        }
    }

    /// <summary>圆角卡片：填充 + 1px 描边。</summary>
    internal class CardPanel : Panel
    {
        public int Radius = 10;
        public Color FillColor = Theme.Card;
        public Color StrokeColor = Theme.Stroke;

        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Page;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.FillStroke(e.Graphics, r, Radius, FillColor, StrokeColor);
        }
    }

    /// <summary>WinUI 风格的按钮：圆角、可选主色、图标 + 文字、悬停/按下反馈。</summary>
    internal class PillButton : Control
    {
        public bool Primary;
        /// <summary>红色描边按钮（危险操作，如删除）。</summary>
        public bool Danger;
        public string Glyph = "";
        public string Caption = "";
        public int Radius = 5;

        bool _hover, _down;
        bool _enabled = true;

        public PillButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Height = 32;
        }

        public new bool Enabled
        {
            get { return _enabled; }
            set
            {
                _enabled = value;
                Cursor = value ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        /// <summary>给按钮挂一条悬停提示（可多次调用，最后一次生效）。</summary>
        public void SetToolTipOnce(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var tt = new ToolTip();
            tt.SetToolTip(this, text);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        public int MeasureWidth()
        {
            using (var g = CreateGraphics())
            {
                float w = 0;
                if (!string.IsNullOrEmpty(Glyph))
                {
                    using (var f = Theme.Icon(13)) w += g.MeasureString(Glyph, f).Width + 6;
                }
                if (!string.IsNullOrEmpty(Caption))
                {
                    using (var f = Theme.F(13, false)) w += g.MeasureString(Caption, f).Width;
                }
                return (int)Math.Ceiling(w) + 26;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color fill, fg, stroke;
            if (!_enabled)
            {
                fill = Color.FromArgb(0xF0, 0xF0, 0xF0);
                fg = Color.FromArgb(0xA8, 0xA8, 0xA8);
                stroke = Color.FromArgb(0xE8, 0xE8, 0xE8);
            }
            else if (Primary)
            {
                fill = _down ? Theme.Accent : (_hover ? Theme.AccentHover : Theme.Accent);
                fg = Color.White;
                stroke = fill;
            }
            else if (Danger)
            {
                fill = _down ? Color.FromArgb(0xFC, 0xE8, 0xE8) : (_hover ? Color.FromArgb(0xFD, 0xF0, 0xF0) : Color.FromArgb(0xFD, 0xFD, 0xFD));
                fg = Theme.BadFg;
                stroke = Color.FromArgb(0xE8, 0xB4, 0xB4);
            }
            else
            {
                fill = _down ? Color.FromArgb(0xEC, 0xEC, 0xEC) : (_hover ? Color.FromArgb(0xF6, 0xF6, 0xF6) : Color.FromArgb(0xFD, 0xFD, 0xFD));
                fg = Theme.Text;
                stroke = Color.FromArgb(0xE1, 0xE1, 0xE1);
            }

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.FillStroke(g, r, Radius, fill, stroke);

            // 图标 + 文字 居中
            float totalW = 0;
            SizeF szGlyph = SizeF.Empty, szCap = SizeF.Empty;
            using (var fg2 = Theme.Icon(13))
            using (var fc = Theme.F(13, Primary))
            {
                if (!string.IsNullOrEmpty(Glyph))
                {
                    szGlyph = g.MeasureString(Glyph, fg2);
                    totalW += szGlyph.Width + 6;
                }
                if (!string.IsNullOrEmpty(Caption))
                {
                    szCap = g.MeasureString(Caption, fc);
                    totalW += szCap.Width;
                }
                float x = (Width - totalW) / 2f;
                float cy = Height / 2f;
                using (var b = new SolidBrush(fg))
                {
                    if (!string.IsNullOrEmpty(Glyph))
                    {
                        g.DrawString(Glyph, fg2, b, x, cy - szGlyph.Height / 2f - 1);
                        x += szGlyph.Width + 6;
                    }
                    if (!string.IsNullOrEmpty(Caption))
                        g.DrawString(Caption, fc, b, x, cy - szCap.Height / 2f - 1);
                }
            }
        }
    }

    /// <summary>圆形头像，里面放一个字符。</summary>
    internal class Avatar : Control
    {
        public string Letter = "?";
        public Color FillColor = Theme.Accent;

        public Avatar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = Math.Min(Width, Height) - 1;
            using (var b = new SolidBrush(FillColor)) g.FillEllipse(b, 0, 0, d, d);
            using (var f = Theme.F(14, true))
            using (var tb = new SolidBrush(Color.White))
            {
                var sz = g.MeasureString(Letter, f);
                g.DrawString(Letter, f, tb, (d - sz.Width) / 2f + 1, (d - sz.Height) / 2f + 1);
            }
        }
    }

    /// <summary>状态药丸（可用 / 失效 / 未体检）。</summary>
    internal class StatusPill : Control
    {
        public string Caption = "";
        public Color FillColor = Theme.IdleBg;
        public Color ForeColor2 = Theme.IdleFg;

        public StatusPill()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public int MeasureWidth()
        {
            using (var g = CreateGraphics())
            using (var f = Theme.F(11, false))
                return (int)Math.Ceiling(g.MeasureString(Caption, f).Width) + 16;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Draw.Fill(g, new Rectangle(0, 0, Width - 1, Height - 1), 9, FillColor);
            using (var f = Theme.F(11, false))
            using (var b = new SolidBrush(ForeColor2))
            {
                var sz = g.MeasureString(Caption, f);
                g.DrawString(Caption, f, b, (Width - sz.Width) / 2f, (Height - sz.Height) / 2f);
            }
        }
    }

    /// <summary>无边框的超链接样式文字。</summary>
    internal class FlatLink : Control
    {
        public string Caption = "";
        bool _hover;

        public FlatLink()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Height = 22;
        }

        public int MeasureWidth()
        {
            using (var g = CreateGraphics())
            using (var f = Theme.F(11, false))
                return (int)Math.Ceiling(g.MeasureString(Caption, f).Width) + 8;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var f = Theme.F(11, false))
            using (var b = new SolidBrush(Theme.Accent))
            {
                var sz = g.MeasureString(Caption, f);
                g.DrawString(Caption, f, b, 0, (Height - sz.Height) / 2f);
                if (_hover)
                {
                    using (var pen = new Pen(Theme.Accent, 1f))
                        g.DrawLine(pen, 0, Height - 4, sz.Width, Height - 4);
                }
            }
        }
    }

    /// <summary>转圈进度环（WinUI 的 ProgressRing）。</summary>
    internal class Spinner : Control
    {
        int _angle;
        Timer _t;

        public Spinner()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            _t = new Timer();
            _t.Interval = 55;
            _t.Tick += delegate { _angle = (_angle + 30) % 360; Invalidate(); };
        }

        public bool Active
        {
            get { return _t.Enabled; }
            set { _t.Enabled = value; Visible = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int pad = 3;
            var r = new Rectangle(pad, pad, Width - pad * 2 - 1, Height - pad * 2 - 1);
            using (var pen = new Pen(Color.FromArgb(0xE0, 0xE0, 0xE0), 2f)) g.DrawEllipse(pen, r);
            using (var pen = new Pen(Theme.Accent, 2f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawArc(pen, r, _angle, 100);
            }
        }
    }

    /// <summary>左侧列表的一行：头像 + 名称/副标题 + 状态药丸。</summary>
    internal class AccRow : Control
    {
        public Account Acct;
        public bool Selected2;
        public event EventHandler Picked;

        Avatar _av;
        StatusPill _pill;
        bool _hover;

        public AccRow(Account a)
        {
            Acct = a;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Height = 54;

            string disp = DisplayName(a);
            _av = new Avatar();
            _av.Letter = Initial(a);
            _av.FillColor = Draw.AvatarColor(a.uid + a.domain);
            _av.Size = new Size(34, 34);
            _av.Location = new Point(8, 10);
            _av.Enabled = false;
            Controls.Add(_av);

            _pill = new StatusPill();
            _pill.Caption = StatusCaption(a);
            _pill.FillColor = StatusBg(a);
            _pill.ForeColor2 = StatusFg(a);
            _pill.Height = 20;
            _pill.Width = _pill.MeasureWidth();
            Controls.Add(_pill);
        }

        public void Sync()
        {
            _av.Letter = Initial(Acct);
            _av.FillColor = Draw.AvatarColor(Acct.uid + Acct.domain);
            _pill.Caption = StatusCaption(Acct);
            _pill.FillColor = StatusBg(Acct);
            _pill.ForeColor2 = StatusFg(Acct);
            _pill.Width = _pill.MeasureWidth();
            Layout2();
            Invalidate();
        }

        void Layout2()
        {
            // 构造期 Height = 54 会先触发 OnResize，那时 _av / _pill 还没建好，
            // 不判空就会在 new AccRow() 里抛 NullReferenceException。
            if (_av != null) _av.Location = new Point(8, (Height - 34) / 2);
            if (_pill != null) _pill.Location = new Point(Width - _pill.Width - 10, (Height - _pill.Height) / 2);
        }

        protected override void OnResize(EventArgs e) { Layout2(); base.OnResize(e); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Picked != null) Picked(this, EventArgs.Empty);
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            if (Selected2)
                Draw.Fill(g, new Rectangle(4, 1, Width - 8, Height - 2), 6, Color.FromArgb(0xEA, 0xEA, 0xEA));
            else if (_hover)
                Draw.Fill(g, new Rectangle(4, 1, Width - 8, Height - 2), 6, Color.FromArgb(0xF3, 0xF3, 0xF3));

            int left = 52;
            int rightLimit = Width - (_pill.Visible ? _pill.Width + 18 : 10);

            using (var f1 = Theme.F(13, true))
            using (var f2 = Theme.F(11, false))
            using (var b1 = new SolidBrush(Theme.Text))
            using (var b2 = new SolidBrush(Theme.Text3))
            {
                string name = DisplayName(Acct);
                string sub = SubLine(Acct);
                var rc1 = new Rectangle(left, 9, Math.Max(10, rightLimit - left), 19);
                var rc2 = new Rectangle(left, 28, Math.Max(10, rightLimit - left), 17);
                var sf = new StringFormat();
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(name, f1, b1, rc1, sf);
                g.DrawString(sub, f2, b2, rc2, sf);
                sf.Dispose();
            }
        }

        public static string DisplayName(Account a)
        {
            if (!string.IsNullOrEmpty(a.nickname)) return a.nickname;
            if (!string.IsNullOrEmpty(a.uid)) return "uid " + a.uid;
            return "（未命名）";
        }

        public static string Initial(Account a)
        {
            string n = DisplayName(a);
            if (n.Length == 0) return "?";
            char c = n[0];
            if (char.IsDigit(c)) return n.Length >= 2 ? n.Substring(0, 2) : n;
            return c.ToString().ToUpperInvariant();
        }

        public static string SubLine(Account a)
        {
            string region = a.region == "intl" ? "国际站" : (a.region == "cn" ? "国内站" : "");
            string dom = a.domain == null ? "" : a.domain;
            if (region.Length > 0) return dom + " · " + region;
            return dom;
        }

        public static string StatusCaption(Account a)
        {
            if (a.status == "ok") return "可用";
            if (a.status == "bad") return "失效";
            return "未体检";
        }

        public static Color StatusBg(Account a)
        {
            if (a.status == "ok") return Theme.OkBg;
            if (a.status == "bad") return Theme.BadBg;
            return Theme.IdleBg;
        }

        public static Color StatusFg(Account a)
        {
            if (a.status == "ok") return Theme.OkFg;
            if (a.status == "bad") return Theme.BadFg;
            return Theme.IdleFg;
        }
    }
}
