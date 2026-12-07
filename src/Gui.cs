/* WinUI 3 那套界面的 WinForms 复刻。
 *
 * 布局照抄 MainWindow.xaml：
 *   行0  自定义标题栏（48px）：圆角图标块 + 标题 + 副标题
 *   行1  工具条卡片：开始提取 / 网页登录 / 全部体检 / 全部续期 / 复制 JSON / 导出文件
 *        + 客户端、密钥两行小字 + 转圈
 *   行2  左 52% 账号列表卡片（标题 + 计数 + 列表 / 空态）；右 48% 详情卡片
 *        详情：名称 + 副标题、两个到期小卡、ACCESS TOKEN 块、REFRESH TOKEN 块、
 *              标识键值、底部 体检 / 续期 / 复制该账号 JSON
 *   行3  状态栏：状态文字 + 打开账号目录
 *
 * 比原版多的东西（都是加，不是减）：
 *   - 「全部续期」「网页登录」两个按钮
 *   - 账号来自 .info 与 vault 两处，共 11 个
 *   - 网页登录用 CDP 读出登录后的 uid，再对回本机凭据取真令牌
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WbExtractor
{
    internal static class Gui
    {
        static Form _form;
        static CardPanel _bar, _leftCard, _rightCard;
        static PillButton _btnExtract, _btnLogin, _btnVerify, _btnRefresh, _btnCopyAll, _btnExport;
        static PillButton _btnDetailVerify, _btnDetailRefresh, _btnDetailCopy;
        static PillButton _btnDetailDelete;
        static PillButton _chipAll, _chipOk, _chipBad, _chipIdle;
        static string _filter = "all";   // all | ok | bad | idle
        static Spinner _ring;
        static Label _clientPath, _keyInfo, _status, _count, _loginLine;
        static Label _dName, _dSub, _dExp, _dRexp, _dToken, _dRefresh;
        static Panel _expBox, _rexpBox;
        static FlowLayoutPanel _meta;
        static Panel _detailHost, _placeholder, _emptyState;
        static Panel _listHost;
        static FlatLink _linkFolder;
        static List<Account> _accounts = new List<Account>();
        static Account _sel;
        static List<AccRow> _rows = new List<AccRow>();
        static string _keyId = "";
        static string _clientExe = "";
        static string _authDir = "";
        static bool _busy;
        static volatile bool _loginCancel;
        static volatile bool _loginRunning;
        static int _loginPort;

        public static int Run()
        {
            Theme.Probe();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            BuildForm();
            Application.Run(_form);
            return 0;
        }

        // ---------------------------------------------------------------- 布局

        static void BuildForm()
        {
            _form = new Form();
            _form.Text = "WorkBuddy 账号提取器";
            _form.BackColor = Theme.Page;
            _form.Font = Theme.F(13, false);
            _form.MinimumSize = new Size(940, 620);
            _form.ClientSize = new Size(1180, 740);
            _form.StartPosition = FormStartPosition.CenterScreen;
            _form.AutoScaleMode = AutoScaleMode.None;
            _form.KeyPreview = true;
            _form.FormClosing += delegate { _loginCancel = true; };
            _form.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = true; }
                else if (e.KeyCode == Keys.F5) { ThreadPool.QueueUserWorkItem(delegate { DoExtract(); }); e.Handled = true; }
            };

            // 行0 标题栏
            var titleBar = new Panel();
            titleBar.Height = 48;
            titleBar.Dock = DockStyle.Top;
            titleBar.BackColor = Theme.Page;
            titleBar.Paint += PaintTitleBar;
            _form.Controls.Add(titleBar);

            // 行3 状态栏（先加，Dock Bottom）
            var statusBar = new Panel();
            statusBar.Height = 34;
            statusBar.Dock = DockStyle.Bottom;
            statusBar.BackColor = Theme.Page;
            statusBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Stroke, 1f))
                    e.Graphics.DrawLine(pen, 0, 0, statusBar.Width, 0);
            };
            _form.Controls.Add(statusBar);

            _status = new Label();
            _status.AutoSize = false;
            _status.Dock = DockStyle.Fill;
            _status.Text = "就绪";
            _status.Font = Theme.F(11, false);
            _status.ForeColor = Theme.Text3;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.Padding = new Padding(16, 0, 0, 0);
            statusBar.Controls.Add(_status);

            _linkFolder = new FlatLink();
            _linkFolder.Caption = "打开账号目录";
            _linkFolder.Width = 92;
            _linkFolder.Height = 22;
            _linkFolder.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            _linkFolder.Top = 6;
            _linkFolder.Left = statusBar.Width - 108;
            _linkFolder.Click += delegate { OpenFolder(); };
            statusBar.Controls.Add(_linkFolder);
            statusBar.Resize += delegate { _linkFolder.Left = statusBar.Width - _linkFolder.Width - 16; };

            // 行1 工具条
            _bar = new CardPanel();
            _bar.Height = 68;
            _bar.Dock = DockStyle.Top;
            _bar.Margin = new Padding(16, 4, 16, 10);
            _form.Controls.Add(_bar);

            _btnExtract = AddBarBtn("开始提取", "\uE896", true, delegate { ThreadPool.QueueUserWorkItem(delegate { DoExtract(); }); });
            _btnLogin = AddBarBtn("网页登录", "\uE8FA", false, delegate { ThreadPool.QueueUserWorkItem(delegate { DoWebLogin(); }); });
            _btnVerify = AddBarBtn("全部体检", "\uE9D9", false, delegate { ThreadPool.QueueUserWorkItem(delegate { DoVerify(); }); });
            _btnRefresh = AddBarBtn("全部续期", "\uE72C", false, delegate { ThreadPool.QueueUserWorkItem(delegate { DoRefresh(); }); });
            _btnCopyAll = AddBarBtn("复制 JSON", "\uE8C8", false, delegate { CopyAll(); });
            _btnExport = AddBarBtn("导出文件", "\uE74E", false, delegate { Export(); });

            _btnVerify.Enabled = false;
            _btnRefresh.Enabled = false;
            _btnCopyAll.Enabled = false;
            _btnExport.Enabled = false;

            _clientPath = new Label();
            _clientPath.AutoSize = false;
            _clientPath.Text = "客户端：未检测";
            _clientPath.Font = Theme.F(11, false);
            _clientPath.ForeColor = Theme.Text2;
            _clientPath.AutoEllipsis = true;
            _bar.Controls.Add(_clientPath);

            _keyInfo = new Label();
            _keyInfo.AutoSize = false;
            _keyInfo.Text = "密钥：—";
            _keyInfo.Font = Theme.F(11, false);
            _keyInfo.ForeColor = Theme.Text3;
            _keyInfo.AutoEllipsis = true;
            _bar.Controls.Add(_keyInfo);

            _loginLine = new Label();
            _loginLine.AutoSize = false;
            _loginLine.Text = "";
            _loginLine.Font = Theme.F(10, false);
            _loginLine.ForeColor = Theme.Accent;
            _loginLine.AutoEllipsis = true;
            _bar.Controls.Add(_loginLine);

            _ring = new Spinner();
            _ring.Size = new Size(22, 22);
            _ring.Visible = false;
            _bar.Controls.Add(_ring);
            _bar.Resize += delegate { LayoutBar(); };

            // 行2 主体
            var body = new TableLayoutPanel();
            body.Dock = DockStyle.Fill;
            body.ColumnCount = 2;
            body.RowCount = 1;
            body.Padding = new Padding(16, 0, 16, 10);
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
            _form.Controls.Add(body);

            _leftCard = new CardPanel();
            _leftCard.Dock = DockStyle.Fill;
            _leftCard.Margin = new Padding(0, 0, 6, 0);
            body.Controls.Add(_leftCard, 0, 0);

            _rightCard = new CardPanel();
            _rightCard.Dock = DockStyle.Fill;
            _rightCard.Margin = new Padding(6, 0, 0, 0);
            body.Controls.Add(_rightCard, 1, 0);

            BuildLeft();
            BuildRight();

            body.BringToFront();

            // 不在启动时自动读取。
            // 原因：自动读会让用户一打开就看到账号，看起来像是程序「内置」了这些账号，
            // 也意味着任何拿到 exe 的人双击就能看到这台机器上的全部令牌。
            // 现在必须用户自己点「开始提取」才会读。
            _form.Shown += delegate
            {
                LayoutBar();
                SetStatus("就绪。点「开始提取」读取本机凭据。");
            };
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                DumpError("ThreadException", e.Exception);
                SetStatus("界面异常：" + e.Exception.Message);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                DumpError("Unhandled", e.ExceptionObject as Exception);
            };
        }

        static PillButton AddBarBtn(string caption, string glyph, bool primary, EventHandler onClick)
        {
            var b = new PillButton();
            b.Caption = caption;
            b.Glyph = glyph;
            b.Primary = primary;
            b.Height = 32;
            b.Click += onClick;
            _bar.Controls.Add(b);
            return b;
        }

        static void LayoutBar()
        {
            if (_bar == null) return;
            int x = 14;
            int cy = (_bar.Height - 32) / 2;
            var btns = new PillButton[] { _btnExtract, _btnLogin, _btnVerify, _btnRefresh, _btnCopyAll, _btnExport };
            for (int i = 0; i < btns.Length; i++)
            {
                var b = btns[i];
                if (b == null) continue;
                int w = b.MeasureWidth();
                if (b.Primary) w += 6;
                b.Width = w;
                b.Location = new Point(x, cy);
                x += w + 8;
            }
            int right = _bar.Width - 22;
            _ring.Location = new Point(right - 22, (_bar.Height - 22) / 2);
            int textLeft = x + 10;
            int textRight = right - 30;
            if (textRight - textLeft < 150) textRight = textLeft + 150;
            _clientPath.Location = new Point(textLeft, 14);
            _clientPath.Width = textRight - textLeft;
            _clientPath.Height = 15;
            _keyInfo.Location = new Point(textLeft, 30);
            _keyInfo.Width = textRight - textLeft;
            _keyInfo.Height = 15;
            _loginLine.Location = new Point(textLeft, 45);
            _loginLine.Width = textRight - textLeft;
            _loginLine.Height = 14;
        }

        static void BuildLeft()
        {
            var head = new Label();
            head.Text = "账号";
            head.Font = Theme.F(13, true);
            head.ForeColor = Theme.Text;
            head.AutoSize = false;
            head.Location = new Point(16, 12);
            head.Size = new Size(90, 20);
            _leftCard.Controls.Add(head);

            _count = new Label();
            _count.Text = "0 个";
            _count.Font = Theme.F(12, false);
            _count.ForeColor = Theme.Text3;
            _count.AutoSize = false;
            _count.TextAlign = ContentAlignment.MiddleLeft;
            _count.Location = new Point(_leftCard.Width - 80, 13);
            _count.Size = new Size(64, 18);
            _count.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _leftCard.Controls.Add(_count);

            _chipAll = AddChip("全部 0", "all", 16);
            _chipOk = AddChip("可用 0", "ok", 0);
            _chipBad = AddChip("失效 0", "bad", 0);
            _chipIdle = AddChip("未体检 0", "idle", 0);

            _listHost = new Panel();
            _listHost.Location = new Point(8, 66);
            _listHost.AutoScroll = true;
            _listHost.BackColor = Color.Transparent;
            _leftCard.Controls.Add(_listHost);

            _emptyState = new Panel();
            _emptyState.BackColor = Color.Transparent;
            _emptyState.Paint += PaintEmpty;
            _leftCard.Controls.Add(_emptyState);
            _emptyState.BringToFront();

            _leftCard.Resize += delegate
            {
                _listHost.Size = new Size(_leftCard.Width - 16, Math.Max(60, _leftCard.Height - 74));
                _count.Location = new Point(120, 14);
                _count.Size = new Size(Math.Max(60, _leftCard.Width - 136), 18);
                _emptyState.Size = new Size(_leftCard.Width, Math.Max(60, _leftCard.Height - 66));
                _emptyState.Location = new Point(0, 66);
                LayoutChips();
                LayoutRows();
            };
        }

        static PillButton AddChip(string caption, string key, int left)
        {
            var b = new PillButton();
            b.Caption = caption;
            b.Height = 24;
            b.Primary = (key == _filter);
            b.Tag = key;
            b.Location = new Point(left, 36);
            b.Click += delegate
            {
                _filter = key;
                UpdateCounts();
                RenderList();
                if (_sel != null && !VisibleAccounts().Contains(_sel)) Select(null);
            };
            _leftCard.Controls.Add(b);
            return b;
        }

        static void LayoutChips()
        {
            var list = new PillButton[] { _chipAll, _chipOk, _chipBad, _chipIdle };
            int x = 16;
            for (int i = 0; i < list.Length; i++)
            {
                var b = list[i];
                if (b == null) continue;
                int w = b.MeasureWidth() + 10;
                b.Width = w;
                b.Left = x;
                b.Top = 36;
                x += w + 6;
            }
        }

        static int CountOf(string key)
        {
            int n = 0;
            for (int i = 0; i < _accounts.Count; i++)
            {
                string st = _accounts[i].status;
                if (key == "all") n++;
                else if (key == "ok" && st == "ok") n++;
                else if (key == "bad" && st == "bad") n++;
                else if (key == "idle" && st != "ok" && st != "bad") n++;
            }
            return n;
        }

        static void UpdateCounts()
        {
            int ok = CountOf("ok"), bad = CountOf("bad"), idle = CountOf("idle");
            if (_chipAll != null) { _chipAll.Caption = "全部 " + _accounts.Count; _chipAll.Primary = (_filter == "all"); }
            if (_chipOk != null) { _chipOk.Caption = "可用 " + ok; _chipOk.Primary = (_filter == "ok"); }
            if (_chipBad != null) { _chipBad.Caption = "失效 " + bad; _chipBad.Primary = (_filter == "bad"); }
            if (_chipIdle != null) { _chipIdle.Caption = "未体检 " + idle; _chipIdle.Primary = (_filter == "idle"); }
            if (_count != null)
            {
                string tail = "";
                if (ok + bad > 0) tail = " · 可用 " + ok + " / 失效 " + bad;
                _count.Text = _accounts.Count + " 个" + tail;
            }
            LayoutChips();
            if (_chipAll != null) _chipAll.Invalidate();
            if (_chipOk != null) _chipOk.Invalidate();
            if (_chipBad != null) _chipBad.Invalidate();
            if (_chipIdle != null) _chipIdle.Invalidate();
        }

        static List<Account> VisibleAccounts()
        {
            var list = new List<Account>();
            for (int i = 0; i < _accounts.Count; i++)
            {
                var a = _accounts[i];
                if (_filter == "all") list.Add(a);
                else if (_filter == "ok" && a.status == "ok") list.Add(a);
                else if (_filter == "bad" && a.status == "bad") list.Add(a);
                else if (_filter == "idle" && a.status != "ok" && a.status != "bad") list.Add(a);
            }
            return list;
        }

        /// <summary>
        /// 从列表里移除选中的账号。只动内存里的列表，绝不删本机凭据文件 ——
        /// 那些文件是客户端自己在用的，删掉会连带把客户端的登录态弄坏。
        /// </summary>
        static void DeleteSelected()
        {
            var a = _sel;
            if (a == null) { SetStatus("先选一个账号再按删除。"); return; }
            string name = AccRow.DisplayName(a);
            int i = _accounts.IndexOf(a);
            if (i >= 0) _accounts.RemoveAt(i);
            _sel = null;
            ShowDetail(null);
            UpdateCounts();
            RenderList();
            SetStatus("已从列表移除「" + name + "」（只移出列表，本机凭据文件没动；点「开始提取」可以再读回来）");
        }

        static void PaintEmpty(object s, PaintEventArgs e)
        {
            var p = (Panel)s;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var fi = Theme.Icon(30))
            using (var bi = new SolidBrush(Color.FromArgb(90, 0x40, 0x40, 0x40)))
            {
                string glyph = "\uE8F1";
                var sz = g.MeasureString(glyph, fi);
                g.DrawString(glyph, fi, bi, (p.Width - sz.Width) / 2f, p.Height / 2f - 58);
            }
            using (var f1 = Theme.F(13, false))
            using (var b1 = new SolidBrush(Color.FromArgb(150, 0x1A, 0x1A, 0x1A)))
            using (var f2 = Theme.F(11, false))
            using (var b2 = new SolidBrush(Color.FromArgb(120, 0x5D, 0x5D, 0x5D)))
            {
                string t1 = "还没有读取账号";
                string t2 = "点「开始提取」读本机凭据，或点「网页登录」";
                var s1 = g.MeasureString(t1, f1);
                var s2 = g.MeasureString(t2, f2);
                g.DrawString(t1, f1, b1, (p.Width - s1.Width) / 2f, p.Height / 2f - 18);
                g.DrawString(t2, f2, b2, (p.Width - s2.Width) / 2f, p.Height / 2f + 6);
            }
        }

        static void BuildRight()
        {
            _placeholder = new Panel();
            _placeholder.Dock = DockStyle.Fill;
            _placeholder.BackColor = Color.Transparent;
            _placeholder.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                using (var fi = Theme.Icon(28))
                using (var bi = new SolidBrush(Color.FromArgb(80, 0x40, 0x40, 0x40)))
                {
                    string glyph = "\uE7B3";
                    var sz = g.MeasureString(glyph, fi);
                    g.DrawString(glyph, fi, bi, (_placeholder.Width - sz.Width) / 2f, _placeholder.Height / 2f - 28);
                }
                using (var f = Theme.F(12, false))
                using (var b = new SolidBrush(Color.FromArgb(128, 0x5D, 0x5D, 0x5D)))
                {
                    string t = "选择左侧账号查看详情";
                    var sz = g.MeasureString(t, f);
                    g.DrawString(t, f, b, (_placeholder.Width - sz.Width) / 2f, _placeholder.Height / 2f + 2);
                }
            };
            _rightCard.Controls.Add(_placeholder);

            _detailHost = new Panel();
            _detailHost.Dock = DockStyle.Fill;
            _detailHost.AutoScroll = true;
            _detailHost.BackColor = Color.Transparent;
            _detailHost.Visible = false;
            _rightCard.Controls.Add(_detailHost);

            int y = 14;

            _dName = new Label();
            _dName.AutoSize = false;
            _dName.Location = new Point(18, y);
            _dName.Size = new Size(400, 26);
            _dName.Font = Theme.F(18, true);
            _dName.ForeColor = Theme.Text;
            _detailHost.Controls.Add(_dName);
            y += 26;

            _dSub = new Label();
            _dSub.AutoSize = false;
            _dSub.Location = new Point(18, y);
            _dSub.Size = new Size(400, 18);
            _dSub.Font = Theme.F(12, false);
            _dSub.ForeColor = Theme.Text3;
            _detailHost.Controls.Add(_dSub);
            y += 26;

            // 两个到期小卡
            _expBox = new Panel(); var expBox = _expBox;
            expBox.Location = new Point(18, y);
            expBox.Size = new Size(160, 50);
            expBox.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                Draw.Fill(g, new Rectangle(0, 0, expBox.Width - 1, expBox.Height - 1), 8, Theme.Subtle);
            };
            var expTitle = new Label();
            expTitle.Text = "访问令牌到期";
            expTitle.Font = Theme.F(10, false);
            expTitle.ForeColor = Theme.Text2;
            expTitle.AutoSize = false;
            expTitle.Location = new Point(12, 8);
            expTitle.Size = new Size(140, 14);
            expBox.Controls.Add(expTitle);
            _dExp = new Label();
            _dExp.AutoSize = false;
            _dExp.Location = new Point(12, 24);
            _dExp.Size = new Size(140, 18);
            _dExp.Font = Theme.F(13, false);
            _dExp.ForeColor = Theme.Text;
            expBox.Controls.Add(_dExp);
            _detailHost.Controls.Add(expBox);

            _rexpBox = new Panel(); var rexpBox = _rexpBox;
            rexpBox.Location = new Point(186, y);
            rexpBox.Size = new Size(160, 50);
            rexpBox.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                Draw.Fill(g, new Rectangle(0, 0, rexpBox.Width - 1, rexpBox.Height - 1), 8, Theme.Subtle);
            };
            var rexpTitle = new Label();
            rexpTitle.Text = "刷新令牌到期";
            rexpTitle.Font = Theme.F(10, false);
            rexpTitle.ForeColor = Theme.Text2;
            rexpTitle.AutoSize = false;
            rexpTitle.Location = new Point(12, 8);
            rexpTitle.Size = new Size(140, 14);
            rexpBox.Controls.Add(rexpTitle);
            _dRexp = new Label();
            _dRexp.AutoSize = false;
            _dRexp.Location = new Point(12, 24);
            _dRexp.Size = new Size(140, 18);
            _dRexp.Font = Theme.F(13, false);
            _dRexp.ForeColor = Theme.Text;
            rexpBox.Controls.Add(_dRexp);
            _detailHost.Controls.Add(rexpBox);
            y += 62;

            y = AddTokenBlock("ACCESS TOKEN", out _dToken, y, delegate { CopyOne(false); });
            y = AddTokenBlock("REFRESH TOKEN", out _dRefresh, y, delegate { CopyOne(true); });

            var metaTitle = new Label();
            metaTitle.Text = "标识";
            metaTitle.Font = Theme.F(10, false);
            metaTitle.ForeColor = Theme.Text2;
            metaTitle.AutoSize = false;
            metaTitle.Location = new Point(18, y);
            metaTitle.Size = new Size(60, 14);
            _detailHost.Controls.Add(metaTitle);
            y += 18;

            _meta = new FlowLayoutPanel();
            _meta.Location = new Point(12, y);
            _meta.Size = new Size(420, 60);
            _meta.AutoSize = false;
            _meta.BackColor = Color.Transparent;
            _meta.FlowDirection = FlowDirection.TopDown;
            _meta.WrapContents = false;
            _detailHost.Controls.Add(_meta);
            y += 96;

            _btnDetailVerify = new PillButton();
            _btnDetailVerify.Caption = "体检";
            _btnDetailVerify.Glyph = "\uE9D9";
            _btnDetailVerify.Height = 30;
            _btnDetailVerify.Width = 84;
            _btnDetailVerify.Location = new Point(18, y);
            _btnDetailVerify.Click += delegate { ThreadPool.QueueUserWorkItem(delegate { DoVerifyOne(); }); };
            _detailHost.Controls.Add(_btnDetailVerify);

            _btnDetailRefresh = new PillButton();
            _btnDetailRefresh.Caption = "续期";
            _btnDetailRefresh.Glyph = "\uE72C";
            _btnDetailRefresh.Height = 30;
            _btnDetailRefresh.Width = 84;
            _btnDetailRefresh.Location = new Point(110, y);
            _btnDetailRefresh.Click += delegate { ThreadPool.QueueUserWorkItem(delegate { DoRefreshOne(); }); };
            _detailHost.Controls.Add(_btnDetailRefresh);

            _btnDetailCopy = new PillButton();
            _btnDetailCopy.Caption = "复制该账号 JSON";
            _btnDetailCopy.Height = 30;
            _btnDetailCopy.Width = 158;
            _btnDetailCopy.Location = new Point(202, y);
            _btnDetailCopy.Click += delegate { CopyOneJson(); };
            _detailHost.Controls.Add(_btnDetailCopy);

            _btnDetailDelete = new PillButton();
            _btnDetailDelete.Caption = "删除";
            _btnDetailDelete.Glyph = "\uE74D";
            _btnDetailDelete.Height = 30;
            _btnDetailDelete.Width = 96;
            _btnDetailDelete.Danger = true;   // 红字描边，和「体检 / 续期」区分开
            _btnDetailDelete.Location = new Point(368, y);
            _btnDetailDelete.Click += delegate { DeleteSelected(); };
            _btnDetailDelete.SetToolTipOnce("把这条记录从列表里移出（不会删本机凭据文件）。也可以选中后直接按 Delete 键。");
            _detailHost.Controls.Add(_btnDetailDelete);

            _detailHost.Resize += delegate { RelayoutDetail(); };
        }

        static int AddTokenBlock(string title, out Label value, int y, EventHandler onCopy)
        {
            var t = new Label();
            t.Text = title;
            t.Font = Theme.F(10, false);
            t.ForeColor = Theme.Text2;
            t.AutoSize = false;
            t.Location = new Point(18, y);
            t.Size = new Size(200, 14);
            _detailHost.Controls.Add(t);
            y += 18;

            var box = new Panel();
            box.Location = new Point(18, y);
            box.Size = new Size(400, 52);
            box.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                Draw.Fill(g, new Rectangle(0, 0, box.Width - 1, box.Height - 1), 8, Theme.Subtle);
            };
            _detailHost.Controls.Add(box);

            var v = new Label();
            v.AutoSize = false;
            v.Location = new Point(12, 6);
            v.Size = new Size(box.Width - 52, 42);
            v.Font = Theme.Mono(11);
            v.ForeColor = Theme.Text;
            v.AutoEllipsis = false;
            box.Controls.Add(v);

            var btn = new PillButton();
            btn.Caption = "";
            btn.Glyph = "\uE8C8";
            btn.Height = 24;
            btn.Width = 30;
            btn.Location = new Point(box.Width - 38, 8);
            btn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btn.Click += onCopy;
            box.Controls.Add(btn);

            box.Resize += delegate
            {
                btn.Left = box.Width - 38;
                v.Width = box.Width - 52;
            };

            value = v;
            return y + 62;
        }

        static void RelayoutDetail()
        {
            if (_detailHost == null) return;
            // AutoScroll 生效后 ClientSize 已扣掉滚动条；宽度不够时至少留 260
            int w = _detailHost.ClientSize.Width;
            if (w < 260) w = 260;
            int inner = w - 36;

            // 两个到期小卡：并排、各占一半、间距 8，右边那张的 Left 必须跟着算，
            // 否则宽度变大后第一张会把第二张盖住（踩过：只改宽度不改 Left）。
            if (_expBox != null)
            {
                int half = (inner - 8) / 2;
                if (half < 96) half = 96;
                _expBox.Location = new Point(18, _expBox.Top);
                _expBox.Width = half;
                if (_rexpBox != null)
                {
                    _rexpBox.Location = new Point(18 + half + 8, _rexpBox.Top);
                    _rexpBox.Width = half;
                    _rexpBox.Height = _expBox.Height;
                }
                foreach (Control c in _expBox.Controls) c.Width = half - 24;
                if (_rexpBox != null) foreach (Control c in _rexpBox.Controls) c.Width = _rexpBox.Width - 24;
            }

            // token 框（52 高的圆角面板）与其中的复制按钮
            foreach (Control c in _detailHost.Controls)
            {
                if (c is Panel && c.Height == 52 && !(c is CardPanel) && c != _expBox && c != _rexpBox)
                    c.Width = inner;
            }
            if (_meta != null) _meta.Width = inner;
        }

        // ---------------------------------------------------------------- 数据

        static void DoExtract()
        {
            Busy(true, "正在读取本机凭据…");
            try
            {
                var r = Extractor.Run(null, false);
                _keyId = r.keyId;
                _clientExe = r.clientExe;
                _authDir = r.authDir;
                Ui(delegate
                {
                    _accounts = r.accounts;
                    _sel = null;
                    _clientPath.Text = "客户端：" + (string.IsNullOrEmpty(r.clientExe) ? "未找到" : r.clientExe);
                    _keyInfo.Text = "密钥：" + (string.IsNullOrEmpty(r.keySource) ? "—" : r.keySource)
                        + (string.IsNullOrEmpty(r.keyId) ? "" : "，keyId " + r.keyId);
                    _btnVerify.Enabled = _accounts.Count > 0;
                    _btnRefresh.Enabled = _accounts.Count > 0;
                    _btnCopyAll.Enabled = _accounts.Count > 0;
                    _btnExport.Enabled = _accounts.Count > 0;
                    RenderList();
                    ShowDetail(null);
                    UpdateCounts();
                    SetStatus("读到 " + _accounts.Count + " 个账号。");
                });
            }
            catch (Exception ex)
            {
                Ui(delegate { SetStatus("提取失败：" + ex.Message); });
            }
            finally
            {
                Busy(false, null);
            }
        }

        // ---------------------------------------------------------------- 网页登录

        static void DoWebLogin()
        {
            if (_loginRunning) { SetStatus("网页登录已经开着了，请在浏览器里完成登录。"); return; }
            _loginCancel = false;
            _loginRunning = true;
            Busy(true, "正在打开浏览器…");
Ui(delegate { _loginLine.Text = "网页登录：正在打开浏览器…"; });
            SetStatus("网页登录：正在打开浏览器…");
            bool launched = false;
            try
            {
                int port;
                if (WebLogin.AttachExisting(out port))
                {
                    _loginPort = port;
                    SetStatus("已接上正在运行的指纹浏览器（端口 " + port + "），已在页面上等待登录态。");
                    Ui(delegate { _loginLine.Text = "网页登录：复用已打开的浏览器（端口 " + port + "）"; });
                }
                else
                {
                    port = WebLogin.FreePort(WebLogin.DefaultPort);
                    _loginPort = port;
                    string err;
                    var p = WebLogin.Launch(port, out err);
                    if (p == null)
                    {
                        SetStatus("打不开浏览器：" + err);
                        Ui(delegate { _loginLine.Text = "网页登录：启动失败"; });
                        return;
                    }
                    launched = true;
                    SetStatus(WebLogin.LastNote + "；请在浏览器里用手机号登录。");
                    Ui(delegate { _loginLine.Text = "网页登录：已打开 workbuddy.cn，请登录"; });
                    // 等端口起来
                    for (int i = 0; i < 60 && !_loginCancel; i++)
                    {
                        if (WebLogin.PortAlive(port)) break;
                        Thread.Sleep(300);
                    }
                }

                string uid = null;
                int waited = 0;
                while (!_loginCancel && waited < 300)
                {
                    var st = WebLogin.ReadPageState(_loginPort, 5000);
                    if (st.uid != null) { uid = st.uid; break; }
                    if (waited > 3 && !WebLogin.PortAlive(_loginPort))
                    {
                        SetStatus("网页登录：浏览器好像被关掉了（调试端口 " + _loginPort + " 已断开）。");
                        Ui(delegate { _loginLine.Text = "网页登录：浏览器已关闭"; });
                        return;
                    }
                    if (waited % 10 == 0 && !string.IsNullOrEmpty(WebLogin.LastNote))
                        Ui(delegate { _loginLine.Text = "网页登录：" + WebLogin.LastNote; });
                    Thread.Sleep(1000);
                    waited++;
                }

                if (uid == null)
                {
                    if (_loginCancel) SetStatus("网页登录已取消。");
                    else SetStatus("网页登录超时（5 分钟）没读到登录态。");
                    Ui(delegate { _loginLine.Text = "网页登录：未读到登录态"; });
                    return;
                }

                SetStatus("网页已登录：uid " + uid + "，正在对回本机凭据…");
                Ui(delegate { _loginLine.Text = "网页登录账号：" + uid; });

                string nick = "";
                string uin = "";
                string info = WebLogin.FetchConsoleAccounts(_loginPort, 8000);
                if (!string.IsNullOrEmpty(info))
                {
                    nick = PickJson(info, "nickname");
                    uin = PickJson(info, "uin");
                    if (string.IsNullOrEmpty(nick)) nick = WebLogin.Field(info, "t");
                }

                // 页面登录后，本机凭据可能已经刷新过，重新读一遍
                var r = Extractor.Run(null, false);
                Account hit = null;
                for (int i = 0; i < r.accounts.Count; i++)
                {
                    if (string.Equals(Strip(r.accounts[i].uid), uid, StringComparison.OrdinalIgnoreCase)) { hit = r.accounts[i]; }
                }

                Ui(delegate
                {
                    _keyId = r.keyId;
                    _clientExe = r.clientExe;
                    _authDir = r.authDir;
                    _accounts = r.accounts;
                    _clientPath.Text = "客户端：" + (string.IsNullOrEmpty(r.clientExe) ? "未找到" : r.clientExe);
                    _keyInfo.Text = "密钥：" + (string.IsNullOrEmpty(r.keySource) ? "—" : r.keySource)
                        + (string.IsNullOrEmpty(r.keyId) ? "" : "，keyId " + r.keyId);
                    RenderList();
                    if (hit != null)
                    {
                        Select(hit);
                        SetStatus("网页登录成功：已按 uid 精确匹配到本机凭据（" + AccRow.DisplayName(hit) + "）。");
                        _loginLine.Text = "网页登录：uid " + uid + " 已匹配，令牌已就绪";
                    }
                    else
                    {
                        ShowDetail(null);
                        SetStatus("网页登录成功，但本机凭据里没有 uid " + uid + " 这个账号 —— 说明它只在网页端登录过，没有客户端凭据。");
                        _loginLine.Text = "网页登录：uid " + uid + " 在本机凭据里不存在";
                    }
                });

                if (hit == null && !string.IsNullOrEmpty(nick))
                {
                    SetStatus("网页账号昵称 " + nick + (string.IsNullOrEmpty(uin) ? "" : " / UIN " + uin)
                        + "，但本机没有它的凭据文件，取不到 access_token。");
                }
            }
            catch (Exception ex)
            {
                SetStatus("网页登录失败：" + ex.Message);
                Ui(delegate { _loginLine.Text = "网页登录：失败"; });
            }
            finally
            {
                _loginRunning = false;
                Busy(false, null);
                GC.KeepAlive(launched);
            }
        }

        /// <summary>从一段 JSON 文本里抠出某个字符串字段（不引第三方库）。</summary>
        static string PickJson(string json, string name)
        {
            if (string.IsNullOrEmpty(json)) return "";
            int at = json.IndexOf("\"" + name + "\"", StringComparison.Ordinal);
            if (at < 0) return "";
            int colon = json.IndexOf(':', at);
            if (colon < 0) return "";
            int i = colon + 1;
            while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
            if (i >= json.Length) return "";
            if (json[i] == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < json.Length && json[i] != '"')
                {
                    if (json[i] == '\\' && i + 1 < json.Length)
                    {
                        i++;
                        char e = json[i];
                        if (e == 'n') sb.Append('\n');
                        else if (e == 'r') sb.Append('\r');
                        else if (e == 't') sb.Append('\t');
                        else if (e == 'u' && i + 4 < json.Length)
                        {
                            int code;
                            if (int.TryParse(json.Substring(i + 1, 4),
                                System.Globalization.NumberStyles.HexNumber, null, out code)) sb.Append((char)code);
                            i += 4;
                        }
                        else sb.Append(e);
                        i++;
                        continue;
                    }
                    sb.Append(json[i]);
                    i++;
                }
                return sb.ToString();
            }
            int n = i;
            while (n < json.Length && (char.IsDigit(json[n]) || json[n] == '-')) n++;
            return json.Substring(i, n - i);
        }

        static string Strip(string s)
        {
            return s == null ? "" : s.Trim();
        }

        // ---------------------------------------------------------------- 体检 / 续期

        static void DoVerify()
        {
            if (_accounts.Count == 0) return;
            Busy(true, "正在体检…");
            int ok = 0, bad = 0;
            try
            {
                for (int i = 0; i < _accounts.Count; i++)
                {
                    var a = _accounts[i];
                    string note;
                    bool good = Verifier.Verify(a, out note, false);
                    a.status = good ? "ok" : "bad";
                    a.statusNote = note;
                    if (good) ok++; else bad++;
                    Ui(delegate
                    {
                        SetStatus(note);
                        SyncRows();
                    });
                }
                Ui(delegate
                {
                    SetStatus("体检完成：" + ok + " 个可用，" + bad + " 个失效。");
                    SyncRows();
                    if (_sel != null) ShowDetail(_sel);
                });
            }
            catch (Exception ex)
            {
                Ui(delegate { SetStatus("体检失败：" + ex.Message); });
            }
            finally
            {
                Busy(false, null);
            }
        }

        static void DoVerifyOne()
        {
            var a = _sel;
            if (a == null) return;
            Busy(true, "正在体检…");
            try
            {
                string note;
                bool good = Verifier.Verify(a, out note, false);
                a.status = good ? "ok" : "bad";
                a.statusNote = note;
                Ui(delegate
                {
                    SetStatus(note);
                    SyncRows();
                    ShowDetail(a);
                });
            }
            finally
            {
                Busy(false, null);
            }
        }

        static void DoRefresh()
        {
            if (_accounts.Count == 0) return;
            if (MessageBox.Show("对 " + _accounts.Count + " 个账号逐个续期？\r\n\r\n注意：refresh_token 会轮换，旧值即刻作废。",
                "确认续期", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Busy(true, "正在续期…");
            int ok = 0, bad = 0;
            try
            {
                for (int i = 0; i < _accounts.Count; i++)
                {
                    var a = _accounts[i];
                    string note;
                    bool good = Verifier.Refresh(a, out note, false);
                    if (good) { a.status = "ok"; a.statusNote = "已续期，到期 " + FmtTime(a.expiresAt); }
                    else { a.status = "bad"; a.statusNote = note; }
                    if (good) ok++; else bad++;
                    Ui(delegate
                    {
                        SetStatus(note);
                        SyncRows();
                    });
                }
                Ui(delegate
                {
                    SetStatus("续期完成：" + ok + " 成功，" + bad + " 失败。");
                    SyncRows();
                    if (_sel != null) ShowDetail(_sel);
                });
            }
            catch (Exception ex)
            {
                Ui(delegate { SetStatus("续期失败：" + ex.Message); });
            }
            finally
            {
                Busy(false, null);
            }
        }

        static void DoRefreshOne()
        {
            var a = _sel;
            if (a == null) return;
            Busy(true, "正在续期…");
            try
            {
                string note;
                bool good = Verifier.Refresh(a, out note, false);
                if (good) { a.status = "ok"; a.statusNote = "已续期，到期 " + FmtTime(a.expiresAt); }
                else { a.status = "bad"; a.statusNote = note; }
                Ui(delegate
                {
                    SetStatus(note);
                    SyncRows();
                    ShowDetail(a);
                });
            }
            finally
            {
                Busy(false, null);
            }
        }

        // ---------------------------------------------------------------- 渲染

        static void RenderList()
        {
            while (_listHost.Controls.Count > 0)
            {
                var old = _listHost.Controls[0];
                _listHost.Controls.RemoveAt(0);
                old.Dispose();
            }
            _rows.Clear();

            if (_accounts.Count == 0)
            {
                _emptyState.Visible = true;
                _emptyState.BringToFront();
                UpdateCounts();
                LayoutRows();
                return;
            }

            var vis = VisibleAccounts();
            if (vis.Count == 0)
            {
                _emptyState.Visible = true;
                _emptyState.BringToFront();
                UpdateCounts();
                LayoutRows();
                return;
            }

            _emptyState.Visible = false;
            for (int i = 0; i < vis.Count; i++)
            {
                var a = vis[i];
                var row = new AccRow(a);
                row.Width = _listHost.ClientSize.Width - 24;
                row.Picked += delegate(object s, EventArgs e)
                {
                    var r = (AccRow)s;
                    Select(r.Acct);
                };
                _listHost.Controls.Add(row);
                _rows.Add(row);
            }
            UpdateCounts();
            LayoutRows();
        }

        static void LayoutRows()
        {
            int w = _listHost.ClientSize.Width - 24;
            int y = 0;
            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i];
                r.Width = w;
                r.Top = y;
                r.Left = 4;
                y += r.Height + 2;
            }
        }

        static void SyncRows()
        {
            for (int i = 0; i < _rows.Count; i++) _rows[i].Sync();
            UpdateCounts();
        }

        static void Select(Account a)
        {
            _sel = a;
            for (int i = 0; i < _rows.Count; i++) _rows[i].Selected2 = (_rows[i].Acct == a);
            ShowDetail(a);
            for (int i = 0; i < _rows.Count; i++) _rows[i].Invalidate();
        }

        static void ShowDetail(Account a)
        {
            if (a == null)
            {
                _detailHost.Visible = false;
                _placeholder.Visible = true;
                _placeholder.BringToFront();
                return;
            }
            _placeholder.Visible = false;
            _detailHost.Visible = true;
            _detailHost.BringToFront();

            _dName.Text = AccRow.DisplayName(a);
            _dSub.Text = AccRow.SubLine(a) + (string.IsNullOrEmpty(a.uin) ? "" : " · UIN " + a.uin);
            _dExp.Text = FmtTime(a.expiresAt);
            _dRexp.Text = FmtTime(a.refreshExpiresAt);
            _dToken.Text = Preview(a.accessToken, 150);
            _dRefresh.Text = Preview(a.refreshToken, 150);

            _meta.Controls.Clear();
            AddMeta("uid", string.IsNullOrEmpty(a.uid) ? "—" : a.uid);
            AddMeta("UIN", string.IsNullOrEmpty(a.uin) ? "—" : a.uin);
            AddMeta("昵称", string.IsNullOrEmpty(a.nickname) ? "—" : a.nickname);
            AddMeta("token_source", string.IsNullOrEmpty(a.tokenSource) ? "—" : a.tokenSource);
            if (!string.IsNullOrEmpty(a.statusNote)) AddMeta("体检", a.statusNote);
            RelayoutDetail();
        }

        static void AddMeta(string k, string v)
        {
            var p = new Panel();
            p.AutoSize = false;
            p.Height = 17;
            p.Width = _meta.Width > 40 ? _meta.Width - 6 : 300;
            p.BackColor = Color.Transparent;

            var lk = new Label();
            lk.Text = k;
            lk.Font = Theme.F(11, false);
            lk.ForeColor = Theme.Text3;
            lk.AutoSize = false;
            lk.Location = new Point(0, 0);
            lk.Size = new Size(88, 17);
            p.Controls.Add(lk);

            var lv = new Label();
            lv.Text = v;
            lv.Font = Theme.Mono(11);
            lv.ForeColor = Theme.Text2;
            lv.AutoSize = false;
            lv.Location = new Point(92, 1);
            lv.Size = new Size(p.Width - 96, 17);
            lv.AutoEllipsis = true;
            p.Controls.Add(lv);

            _meta.Controls.Add(p);
            p.Resize += delegate { lv.Width = p.Width - 96; };
        }

        // ---------------------------------------------------------------- 输出

        static void CopyAll()
        {
            if (_accounts.Count == 0) return;
            string json = Program.ToJson(_accounts, true);
            try
            {
                Clipboard.SetText(json);
                SetStatus("已复制 " + _accounts.Count + " 个账号的 JSON（" + json.Length + " 字符）");
            }
            catch (Exception ex) { SetStatus("复制失败：" + ex.Message); }
        }

        static void CopyOne(bool refresh)
        {
            if (_sel == null) return;
            string t = refresh ? _sel.refreshToken : _sel.accessToken;
            if (string.IsNullOrEmpty(t))
            {
                SetStatus("没有" + (refresh ? " refresh_token" : " access_token"));
                return;
            }
            try
            {
                Clipboard.SetText(t);
                SetStatus("已复制 " + (refresh ? "refresh_token" : "access_token") + "（" + t.Length + " 字符）");
            }
            catch (Exception ex) { SetStatus("复制失败：" + ex.Message); }
        }

        static void CopyOneJson()
        {
            if (_sel == null) return;
            var one = new List<Account>();
            one.Add(_sel);
            string json = Program.ToJson(one, true);
            try
            {
                Clipboard.SetText(json);
                SetStatus("已复制该账号 JSON（" + json.Length + " 字符）");
            }
            catch (Exception ex) { SetStatus("复制失败：" + ex.Message); }
        }

        static void Export()
        {
            if (_accounts.Count == 0) return;
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(dir)) dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string file = Path.Combine(dir, "workbuddy-accounts-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
            try
            {
                string json = Program.ToJson(_accounts, true);
                File.WriteAllText(file, json, new UTF8Encoding(true));
                SetStatus("已导出：" + file);
                try { Process.Start("explorer.exe", "/select,\"" + file + "\""); }
                catch { }
            }
            catch (Exception ex) { SetStatus("导出失败：" + ex.Message); }
        }

        static void OpenFolder()
        {
            string p = _authDir;
            if (string.IsNullOrEmpty(p) || !Directory.Exists(p))
                p = Extractor.AuthDirectory();
            try
            {
                if (Directory.Exists(p)) Process.Start("explorer.exe", "\"" + p + "\"");
                else SetStatus("目录不存在：" + p);
            }
            catch (Exception ex) { SetStatus("打不开：" + ex.Message); }
        }

        // ---------------------------------------------------------------- 小工具

        static void Busy(bool on, string hint)
        {
            Ui(delegate
            {
                _busy = on;
                _ring.Active = on;
                _ring.Visible = on;
                _btnExtract.Enabled = !on;
                _btnLogin.Enabled = !on || _loginRunning;
                _btnVerify.Enabled = !on && _accounts.Count > 0;
                _btnRefresh.Enabled = !on && _accounts.Count > 0;
                _btnCopyAll.Enabled = !on && _accounts.Count > 0;
                _btnExport.Enabled = !on && _accounts.Count > 0;
                if (hint != null) SetStatus(hint);
            });
        }

        static void SetStatus(string s)
        {
            if (_form != null && _form.InvokeRequired) { Ui(delegate { SetStatus(s); }); return; }
            if (_status != null) _status.Text = s;
        }

        static void Ui(MethodInvoker a)
        {
            if (_form == null || _form.IsDisposed) return;
            if (_form.InvokeRequired) { try { _form.BeginInvoke(a); } catch { } }
            else { try { a(); } catch (Exception ex) { DumpError("Ui", ex); SetStatus("界面异常：" + ex.Message); } }
        }

        static void DumpError(string tag, Exception ex)
        {
            try
            {
                string f = Path.Combine(Path.GetTempPath(), "wb-gui-error.txt");
                File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss") + "  [" + tag + "]\r\n"
                    + (ex == null ? "（null）" : ex.ToString()) + "\r\n\r\n");
            }
            catch { }
        }

        public static string FmtTime(long ms)
        {
            if (ms <= 0) return "—";
            try
            {
                var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
                return t.ToString("yyyy-MM-dd HH:mm");
            }
            catch { return "—"; }
        }

        public static string Remain(long ms)
        {
            if (ms <= 0) return "";
            long left = ms - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (left <= 0) return "已过期";
            long days = left / 86400000;
            long hours = (left % 86400000) / 3600000;
            if (days > 0) return "剩 " + days + " 天 " + hours + " 小时";
            long mins = (left % 3600000) / 60000;
            return "剩 " + hours + " 小时 " + mins + " 分";
        }

        static string Preview(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "—";
            if (s.Length <= n) return s;
            return s.Substring(0, n) + "…（共 " + s.Length + " 字符）";
        }

        static void PaintTitleBar(object s, PaintEventArgs e)
        {
            var p = (Panel)s;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var r = new Rectangle(16, 11, 26, 26);
            Draw.Fill(g, r, 7, Theme.Accent);
            using (var fi = Theme.Icon(13))
            using (var bi = new SolidBrush(Color.White))
            {
                string glyph = "\uE72E";
                var sz = g.MeasureString(glyph, fi);
                g.DrawString(glyph, fi, bi, r.X + (r.Width - sz.Width) / 2f, r.Y + (r.Height - sz.Height) / 2f - 1);
            }
            using (var f1 = Theme.F(13, true))
            using (var b1 = new SolidBrush(Theme.Text))
                g.DrawString("WorkBuddy 账号提取器", f1, b1, 50, 7);
            using (var f2 = Theme.F(11, false))
            using (var b2 = new SolidBrush(Theme.Text3))
                g.DrawString("从桌面客户端读取本地凭据", f2, b2, 50, 25);
        }
    }
}
