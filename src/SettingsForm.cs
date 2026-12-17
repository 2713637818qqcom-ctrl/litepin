using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LitePin
{
    internal enum SettingsTab
    {
        Hotkeys = 0,
        Translate = 1,
        General = 2
    }

    /// <summary>
    /// Tactile keycap-style hotkey recorder box.
    /// </summary>
    internal sealed class KeycapRecorderBox : Control
    {
        private HotkeyBinding _binding;
        private bool _recording;
        private bool _hasConflict;
        private bool _hovered;
        private string _liveModifiersHint;
        private readonly Font _keyFont;
        private readonly Font _hintFont;

        public event EventHandler BindingChanged;

        public HotkeyBinding Binding
        {
            get { return _binding; }
            set { _binding = value; Invalidate(); }
        }

        public bool HasConflict
        {
            get { return _hasConflict; }
            set { if (_hasConflict != value) { _hasConflict = value; Invalidate(); } }
        }

        public KeycapRecorderBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            _keyFont = new Font("Consolas", 8.5f, FontStyle.Bold);
            _hintFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); _recording = true; _liveModifiersHint = null; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _recording = true; _liveModifiersHint = null; Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _recording = false; _liveModifiersHint = null; Invalidate(); }
        protected override bool IsInputKey(Keys keyData) { return true; }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (_recording)
            {
                _liveModifiersHint = FormatModifierPreview(e.Modifiers);
                Invalidate();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!_recording) return base.ProcessCmdKey(ref msg, keyData);

            Keys keyCode = keyData & Keys.KeyCode;
            Keys mods = keyData & Keys.Modifiers;

            if (keyCode == Keys.Escape)
            {
                _recording = false;
                _liveModifiersHint = null;
                Invalidate();
                return true;
            }

            if ((keyCode == Keys.Back || keyCode == Keys.Delete) && mods == Keys.None)
            {
                _binding = HotkeyBinding.None;
                _recording = false;
                _liveModifiersHint = null;
                Invalidate();
                if (BindingChanged != null) BindingChanged(this, EventArgs.Empty);
                return true;
            }

            if (IsModifierKey(keyCode))
            {
                Keys effectiveMods = mods;
                if (keyCode == Keys.ControlKey || keyCode == Keys.LControlKey || keyCode == Keys.RControlKey) effectiveMods |= Keys.Control;
                if (keyCode == Keys.Menu || keyCode == Keys.LMenu || keyCode == Keys.RMenu) effectiveMods |= Keys.Alt;
                if (keyCode == Keys.ShiftKey || keyCode == Keys.LShiftKey || keyCode == Keys.RShiftKey) effectiveMods |= Keys.Shift;
                _liveModifiersHint = FormatModifierPreview(effectiveMods);
                Invalidate();
                return true;
            }

            uint nativeMods = 0;
            if ((mods & Keys.Control) != 0) nativeMods |= NativeMethods.MOD_CONTROL;
            if ((mods & Keys.Alt) != 0) nativeMods |= NativeMethods.MOD_ALT;
            if ((mods & Keys.Shift) != 0) nativeMods |= NativeMethods.MOD_SHIFT;

            if (nativeMods == 0 && !HotkeyBinding.IsFunctionOrSpecialStandaloneKey(keyCode))
                return true;

            _binding = new HotkeyBinding(nativeMods, keyCode);
            _recording = false;
            _liveModifiersHint = null;
            Invalidate();
            if (BindingChanged != null) BindingChanged(this, EventArgs.Empty);
            return true;
        }

        private static bool IsModifierKey(Keys k)
        {
            return k == Keys.ControlKey || k == Keys.ShiftKey || k == Keys.Menu
                || k == Keys.LControlKey || k == Keys.RControlKey
                || k == Keys.LShiftKey || k == Keys.RShiftKey
                || k == Keys.LMenu || k == Keys.RMenu
                || k == Keys.LWin || k == Keys.RWin;
        }

        private static string FormatModifierPreview(Keys mods)
        {
            List<string> parts = new List<string>();
            if ((mods & Keys.Control) != 0) parts.Add("Ctrl");
            if ((mods & Keys.Alt) != 0) parts.Add("Alt");
            if ((mods & Keys.Shift) != 0) parts.Add("Shift");
            return parts.Count == 0 ? null : string.Join("+", parts.ToArray()) + "+…";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = _recording
                ? (UiTheme.IsDark ? Color.FromArgb(18, 36, 58) : Color.FromArgb(224, 242, 254))
                : (_hovered ? UiTheme.BgHover : UiTheme.BgInput);
            Color border = _hasConflict
                ? Color.FromArgb(239, 68, 68)
                : (_recording ? UiTheme.BorderFocus : (_hovered ? UiTheme.BorderLight : UiTheme.BorderCard));

            RectangleF rf = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = UiTheme.RoundedRect(rf, 7f))
            using (Brush bb = new SolidBrush(bg))
            using (Pen bp = new Pen(border, _recording || _hasConflict ? 1.5f : 1f))
            {
                g.FillPath(bb, p);
                g.DrawPath(bp, p);
            }

            if (_recording)
            {
                string prompt = string.IsNullOrEmpty(_liveModifiersHint) ? "按下组合键…" : _liveModifiersHint;
                using (Brush tb = new SolidBrush(UiTheme.AccentBlueHover))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    g.DrawString(prompt, string.IsNullOrEmpty(_liveModifiersHint) ? _hintFont : _keyFont, tb, ClientRectangle, sf);
                }
            }
            else if (_binding.IsEmpty)
            {
                using (Brush tb = new SolidBrush(UiTheme.TextMuted))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    g.DrawString("未设置", _hintFont, tb, ClientRectangle, sf);
                }
            }
            else
            {
                UiTheme.DrawKeycaps(g, ClientRectangle, _binding.ToString(), _keyFont, UiTheme.TextPrimary, false);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_keyFont != null) _keyFont.Dispose();
                if (_hintFont != null) _hintFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Sidebar navigation tab button with left active indicator bar and crisp vector icon.
    /// </summary>
    internal sealed class SidebarTabButton : Control
    {
        private bool _active;
        private bool _hovered;
        private string _iconId;

        public bool Active { get { return _active; } set { _active = value; Invalidate(); } }
        public string IconId { get { return _iconId; } set { _iconId = value; Invalidate(); } }

        public SidebarTabButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);
            BackColor = UiTheme.BgSidebar;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(UiTheme.BgSidebar);

            RectangleF pill = new RectangleF(10f, 2f, Width - 20f, Height - 4f);
            bool dark = UiTheme.IsDark;
            if (_active)
            {
                Color activeFill = dark ? Color.FromArgb(30, 36, 48) : Color.White;
                Color activeBorder = dark ? Color.FromArgb(52, 62, 82) : UiTheme.BorderCard;
                using (GraphicsPath p = UiTheme.RoundedRect(pill, 7f))
                using (Brush b = new SolidBrush(activeFill))
                using (Pen bd = new Pen(activeBorder, 1f))
                {
                    g.FillPath(b, p);
                    g.DrawPath(bd, p);
                }
                using (GraphicsPath ind = UiTheme.RoundedRect(new RectangleF(10f, Height * 0.28f, 3f, Height * 0.44f), 1.5f))
                using (Brush ib = new SolidBrush(UiTheme.AccentBlue))
                    g.FillPath(ib, ind);
            }
            else if (_hovered)
            {
                using (GraphicsPath p = UiTheme.RoundedRect(pill, 7f))
                using (Brush b = new SolidBrush(dark ? Color.FromArgb(24, 28, 37) : Color.FromArgb(230, 234, 242)))
                    g.FillPath(b, p);
            }

            Color fg = _active ? UiTheme.TextPrimary : (_hovered ? UiTheme.TextPrimary : UiTheme.TextSecondary);
            Color iconCol = _active ? UiTheme.AccentBlue : fg;

            float iconSz = Math.Min(15f, Height * 0.44f);
            UiTheme.DrawVectorIcon(g, _iconId, new RectangleF(22f, (Height - iconSz) * 0.5f, iconSz, iconSz), iconCol);

            using (Brush tb = new SolidBrush(fg))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(Text, Font, tb, new RectangleF(22f + iconSz + 10f, 0, Width - 46f, Height), sf);
            }
        }
    }

    /// <summary>
    /// Rounded card panel with top specular hairline and optional internal row dividers.
    /// </summary>
    internal sealed class SettingsCardPanel : Panel
    {
        public int[] DividerYs = new int[0];

        public SettingsCardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = UiTheme.BgBase;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            BackColor = UiTheme.BgBase;
            UiTheme.DrawCardSurface(e.Graphics, new Rectangle(0, 0, Width, Height), 10, UiTheme.BgCard);
            if (DividerYs != null && DividerYs.Length > 0)
            {
                using (Pen dp = new Pen(UiTheme.BorderSubtle, 1f))
                {
                    foreach (int dy in DividerYs)
                    {
                        e.Graphics.DrawLine(dp, 14, dy, Width - 14, dy);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Unified, product-grade Raycast/Fluent-style Settings window for LitePin:
    /// Left sidebar navigation + Hotkeys (tactile keycaps) + Translation (Gemini/Google) + General & OCR & Startup.
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        private const string StartupRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValueName = "LitePin";

        private readonly float _dpiScale;
        private readonly AppConfig _config;

        private SidebarTabButton _tabHotkeys;
        private SidebarTabButton _tabTranslate;
        private SidebarTabButton _tabGeneral;

        private Panel _pageHotkeys;
        private Panel _pageTranslate;
        private Panel _pageGeneral;
        private Label _pageTitle;
        private Label _pageSubtitle;
        private Label _footerHint;
        private ModernButton _btnSave;

        // Hotkeys tab controls
        private KeycapRecorderBox _boxCapture;
        private KeycapRecorderBox _boxCapturePin;
        private KeycapRecorderBox _boxLivePin;
        private KeycapRecorderBox _boxLong;
        private KeycapRecorderBox _boxOcr;
        private KeycapRecorderBox _boxTranslate;
        private KeycapRecorderBox _boxPin;
        private KeycapRecorderBox[] _allHotkeyBoxes;

        // Translate tab controls
        private ModernSegmentedControl _segTranslateEngine;
        private TextBox _apiKeyBox;
        private ModernButton _toggleKeyBtn;
        private TextBox _modelBox;
        private TextBox _baseUrlBox;
        private ModernButton _btnTestGemini;
        private Label _geminiTestStatus;

        // General & OCR tab controls
        private ModernSegmentedControl _segTheme;
        private ModernSegmentedControl _segOcrEngine;
        private ModernSegmentedControl _segScrollSpeed;
        private ModernToggleSwitch _toggleStartup;
        private readonly ThemeMode _initialTheme;
        private Panel _sidebarPanel;
        private Panel _topBarPanel;
        private Panel _footerPanel;

        public SettingsForm(AppConfig config, SettingsTab initialTab)
        {
            _config = config;
            _initialTheme = config.Theme;
            UiTheme.ApplyTheme(_initialTheme);

            Text = "LitePin · 偏好设置";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = UiTheme.BgBase;
            ForeColor = UiTheme.TextPrimary;
            DoubleBuffered = true;
            UiTheme.ApplyModernChrome(this);

            using (Graphics g = CreateGraphics())
            {
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);
            }

            Size = new Size(S(680), S(546));

            BuildLayout();
            SelectTab(initialTab);
            ValidateHotkeyConflicts();
            FormClosed += (s, e) =>
            {
                if (DialogResult != DialogResult.OK)
                {
                    UiTheme.ApplyTheme(_initialTheme);
                }
            };
        }

        private int S(int px) { return (int)Math.Round(px * _dpiScale); }

        private void BuildLayout()
        {
            int sideW = S(162);
            int contentW = Width - sideW;

            // Left sidebar
            _sidebarPanel = new Panel
            {
                Location = new Point(0, 0),
                Size = new Size(sideW, Height),
                BackColor = UiTheme.BgSidebar
            };
            Panel sidebar = _sidebarPanel;
            sidebar.Paint += (s, e) =>
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                // Right vertical hairline separating sidebar from content
                using (Pen rp = new Pen(UiTheme.BorderSubtle, 1f))
                    g.DrawLine(rp, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);

                // Mini brand badge
                Rectangle logoR = new Rectangle(S(18), S(18), S(28), S(28));
                using (GraphicsPath lp = UiTheme.RoundedRect(logoR, S(7)))
                using (LinearGradientBrush lbg = new LinearGradientBrush(logoR, UiTheme.AccentBlue, UiTheme.AccentTeal, 45f))
                {
                    g.FillPath(lbg, lp);
                }
                UiTheme.DrawVectorIcon(g, "long", new RectangleF(logoR.X + S(6), logoR.Y + S(6), S(16), S(16)), Color.White);
            };
            AttachDrag(sidebar);

            Label brandName = new Label
            {
                Text = "LitePin",
                Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                ForeColor = UiTheme.TextPrimary,
                BackColor = UiTheme.BgSidebar,
                Location = new Point(S(54), S(15)),
                AutoSize = true,
                Cursor = Cursors.SizeAll
            };
            AttachDrag(brandName);
            sidebar.Controls.Add(brandName);

            Label brandSub = new Label
            {
                Text = "轻量桌面截图工具",
                Font = new Font("Microsoft YaHei UI", 7.5f),
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.BgSidebar,
                Location = new Point(S(55), S(35)),
                AutoSize = true,
                Cursor = Cursors.SizeAll
            };
            AttachDrag(brandSub);
            sidebar.Controls.Add(brandSub);

            int tabY = S(74);
            int tabH = S(38);
            _tabHotkeys = MakeSidebarTab("快捷键", "keyboard", tabY, sideW, tabH);
            _tabHotkeys.Click += (s, e) => SelectTab(SettingsTab.Hotkeys);
            sidebar.Controls.Add(_tabHotkeys);

            _tabTranslate = MakeSidebarTab("翻译引擎", "translate", tabY + S(42), sideW, tabH);
            _tabTranslate.Click += (s, e) => SelectTab(SettingsTab.Translate);
            sidebar.Controls.Add(_tabTranslate);

            _tabGeneral = MakeSidebarTab("常规与 OCR", "settings", tabY + S(84), sideW, tabH);
            _tabGeneral.Click += (s, e) => SelectTab(SettingsTab.General);
            sidebar.Controls.Add(_tabGeneral);

            Label footVer = new Label
            {
                Text = "Native Win32 · 零广告",
                Font = new Font("Microsoft YaHei UI", 7.5f),
                ForeColor = Color.FromArgb(74, 84, 102),
                BackColor = UiTheme.BgSidebar,
                Location = new Point(S(18), Height - S(28)),
                AutoSize = true
            };
            sidebar.Controls.Add(footVer);
            Controls.Add(sidebar);

            // Top right draggable header
            _topBarPanel = new Panel
            {
                Location = new Point(sideW, 0),
                Size = new Size(contentW, S(64)),
                BackColor = UiTheme.BgBase
            };
            Panel topBar = _topBarPanel;
            AttachDrag(topBar);

            _pageTitle = new Label
            {
                Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold),
                ForeColor = UiTheme.TextPrimary,
                Location = new Point(S(24), S(14)),
                AutoSize = true,
                Cursor = Cursors.SizeAll
            };
            AttachDrag(_pageTitle);
            topBar.Controls.Add(_pageTitle);

            _pageSubtitle = new Label
            {
                Font = new Font("Microsoft YaHei UI", 8.2f),
                ForeColor = UiTheme.TextSecondary,
                Location = new Point(S(24), S(39)),
                AutoSize = true,
                Cursor = Cursors.SizeAll
            };
            AttachDrag(_pageSubtitle);
            topBar.Controls.Add(_pageSubtitle);

            ModernButton btnClose = new ModernButton
            {
                IconId = "cancel",
                Variant = ButtonVariant.Ghost,
                CornerRadius = 6,
                Size = new Size(S(32), S(32)),
                Location = new Point(contentW - S(44), S(14))
            };
            btnClose.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            topBar.Controls.Add(btnClose);
            Controls.Add(topBar);

            // Bottom action bar
            int footerH = S(58);
            _footerPanel = new Panel
            {
                Location = new Point(sideW, Height - footerH),
                Size = new Size(contentW, footerH),
                BackColor = UiTheme.BgBase
            };
            Panel footer = _footerPanel;
            footer.Paint += (s, e) =>
            {
                using (Pen p = new Pen(UiTheme.BorderSubtle, 1f))
                    e.Graphics.DrawLine(p, S(24), 0, footer.Width - S(24), 0);
            };

            _footerHint = new Label
            {
                Text = "所有配置仅保存在本地 %APPDATA%\\LitePin",
                Font = new Font("Microsoft YaHei UI", 8f),
                ForeColor = UiTheme.TextMuted,
                Location = new Point(S(24), S(20)),
                Size = new Size(contentW - S(210), S(20))
            };
            footer.Controls.Add(_footerHint);

            ModernButton btnCancel = new ModernButton
            {
                Text = "取消",
                Variant = ButtonVariant.Secondary,
                CornerRadius = 7,
                Bounds = new Rectangle(contentW - S(186), S(13), S(74), S(32))
            };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            footer.Controls.Add(btnCancel);

            _btnSave = new ModernButton
            {
                Text = "保存生效",
                Variant = ButtonVariant.Success,
                CornerRadius = 7,
                Bounds = new Rectangle(contentW - S(104), S(13), S(82), S(32))
            };
            _btnSave.Click += OnSaveClicked;
            footer.Controls.Add(_btnSave);
            Controls.Add(footer);

            // Page container area
            Rectangle pageBounds = new Rectangle(sideW, S(64), contentW, Height - S(64) - footerH);
            _pageHotkeys = BuildHotkeysPage(pageBounds);
            _pageTranslate = BuildTranslatePage(pageBounds);
            _pageGeneral = BuildGeneralPage(pageBounds);

            Controls.Add(_pageHotkeys);
            Controls.Add(_pageTranslate);
            Controls.Add(_pageGeneral);
        }

        private SidebarTabButton MakeSidebarTab(string text, string iconId, int y, int width, int height)
        {
            return new SidebarTabButton
            {
                Text = text,
                IconId = iconId,
                Location = new Point(0, y),
                Size = new Size(width - 1, height)
            };
        }

        private Panel BuildHotkeysPage(Rectangle bounds)
        {
            Panel page = new Panel { Bounds = bounds, BackColor = UiTheme.BgBase };
            int cardX = S(24);
            int cardW = bounds.Width - S(48);
            int rowH = S(44);

            SettingsCardPanel card = new SettingsCardPanel
            {
                Location = new Point(cardX, S(4)),
                Size = new Size(cardW, rowH * 7),
                DividerYs = new[] { rowH, rowH * 2, rowH * 3, rowH * 4, rowH * 5, rowH * 6 }
            };

            _boxCapture = AddHotkeyRow(card, "区域截图", "框选后可标注、长截屏、划词或翻译", _config.HotkeyCapture, 0, rowH, cardW);
            _boxCapturePin = AddHotkeyRow(card, "截图并自动贴图", "框选松开即置顶静态贴图", _config.HotkeyCapturePin, rowH, rowH, cardW);
            _boxLivePin = AddHotkeyRow(card, "活体贴图 (实时)", "框选任意窗口局部生成 60FPS 实时浮窗", _config.HotkeyLivePin, rowH * 2, rowH, cardW);
            _boxLong = AddHotkeyRow(card, "一键长截屏", "框选滚动区域立即开始拼接", _config.HotkeyLong, rowH * 3, rowH, cardW);
            _boxOcr = AddHotkeyRow(card, "文字识别 (OCR)", "框选后直接在原图划词复制", _config.HotkeyOcr, rowH * 4, rowH, cardW);
            _boxTranslate = AddHotkeyRow(card, "一键图片翻译", "框选后自动覆盖渲染译文", _config.HotkeyTranslate, rowH * 5, rowH, cardW);
            _boxPin = AddHotkeyRow(card, "剪贴板贴图", "将剪贴板图片悬浮置顶", _config.HotkeyPin, rowH * 6, rowH, cardW);

            _allHotkeyBoxes = new[] { _boxCapture, _boxCapturePin, _boxLivePin, _boxLong, _boxOcr, _boxTranslate, _boxPin };
            foreach (KeycapRecorderBox b in _allHotkeyBoxes)
            {
                b.BindingChanged += (s, e) => ValidateHotkeyConflicts();
            }
            page.Controls.Add(card);

            int py = card.Bottom + S(14);
            Label presetLbl = new Label
            {
                Text = "快捷预设：",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = UiTheme.TextSecondary,
                Location = new Point(cardX, py + S(6)),
                AutoSize = true
            };
            page.Controls.Add(presetLbl);

            ModernButton btnAlt = new ModernButton
            {
                Text = "默认 Alt 方案",
                Variant = ButtonVariant.Secondary,
                CornerRadius = 6,
                Bounds = new Rectangle(cardX + S(74), py, S(110), S(28))
            };
            btnAlt.Click += (s, e) => ApplyHotkeyPreset(HotkeyPreset.AltKeys);
            page.Controls.Add(btnAlt);

            ModernButton btnFn = new ModernButton
            {
                Text = "F1~F5 方案",
                Variant = ButtonVariant.Secondary,
                CornerRadius = 6,
                Bounds = new Rectangle(cardX + S(192), py, S(94), S(28))
            };
            btnFn.Click += (s, e) => ApplyHotkeyPreset(HotkeyPreset.FunctionKeys);
            page.Controls.Add(btnFn);

            Label tip = new Label
            {
                Text = "点击键位录制 · Backspace 清空",
                Font = new Font("Microsoft YaHei UI", 8f),
                ForeColor = UiTheme.TextMuted,
                Location = new Point(cardX + S(296), py + S(6)),
                AutoSize = true
            };
            page.Controls.Add(tip);

            return page;
        }

        private KeycapRecorderBox AddHotkeyRow(Panel card, string title, string desc, HotkeyBinding binding, int y, int rowH, int cardW)
        {
            Label lbl = new Label
            {
                Text = title,
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular),
                ForeColor = UiTheme.TextPrimary,
                BackColor = UiTheme.BgCard,
                Location = new Point(S(16), y + S(7)),
                AutoSize = true
            };
            card.Controls.Add(lbl);

            Label sub = new Label
            {
                Text = desc,
                Font = new Font("Microsoft YaHei UI", 7.6f),
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.BgCard,
                Location = new Point(S(16), y + S(25)),
                AutoSize = true
            };
            card.Controls.Add(sub);

            int recW = S(162);
            int clearW = S(26);
            KeycapRecorderBox box = new KeycapRecorderBox
            {
                Binding = binding,
                Location = new Point(cardW - recW - clearW - S(20), y + (rowH - S(30)) / 2),
                Size = new Size(recW, S(30))
            };
            card.Controls.Add(box);

            ModernButton clearBtn = new ModernButton
            {
                IconId = "cancel",
                Variant = ButtonVariant.Ghost,
                CornerRadius = 5,
                Bounds = new Rectangle(cardW - clearW - S(12), y + (rowH - S(26)) / 2, clearW, S(26))
            };
            clearBtn.Click += (s, e) => { box.Binding = HotkeyBinding.None; ValidateHotkeyConflicts(); };
            card.Controls.Add(clearBtn);

            return box;
        }

        private Panel BuildTranslatePage(Rectangle bounds)
        {
            Panel page = new Panel { Bounds = bounds, BackColor = UiTheme.BgBase };
            int cardX = S(24);
            int cardW = bounds.Width - S(48);

            // Card 1: Engine segmented switch
            SettingsCardPanel engCard = new SettingsCardPanel
            {
                Location = new Point(cardX, S(6)),
                Size = new Size(cardW, S(80))
            };
            Label engLbl = new Label
            {
                Text = "选择默认翻译引擎（Gemini 异常或超限时自动回退 Google）",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = UiTheme.TextSecondary,
                BackColor = UiTheme.BgCard,
                Location = new Point(S(16), S(12)),
                AutoSize = true
            };
            engCard.Controls.Add(engLbl);

            _segTranslateEngine = new ModernSegmentedControl
            {
                Items = new[] { "Google 免费翻译（免配置）", "Gemini API（推荐 · 上下文自然）" },
                Location = new Point(S(16), S(38)),
                Size = new Size(cardW - S(32), S(32))
            };
            _segTranslateEngine.SelectedIndex = _config.TranslateEngine == TranslateEngineMode.GeminiApi ? 1 : 0;
            engCard.Controls.Add(_segTranslateEngine);
            page.Controls.Add(engCard);

            // Card 2: Gemini API Configuration
            SettingsCardPanel gemCard = new SettingsCardPanel
            {
                Location = new Point(cardX, engCard.Bottom + S(12)),
                Size = new Size(cardW, S(254))
            };

            int lx = S(16);
            int ix = S(96);
            int iw = cardW - ix - S(18);
            int cy = S(16);

            // API Key
            gemCard.Controls.Add(MakeCardLabel("API Key", lx, cy + S(6)));
            int eyeW = S(56);
            _apiKeyBox = new TextBox
            {
                Font = new Font("Consolas", 9.5f),
                UseSystemPasswordChar = true,
                Text = _config.GeminiApiKey ?? ""
            };
            _apiKeyBox.TextChanged += (s, e) =>
            {
                if (_apiKeyBox.Text.Trim().Length >= 20 && _segTranslateEngine.SelectedIndex == 0)
                    _segTranslateEngine.SelectedIndex = 1;
            };
            ModernInputHost keyHost = new ModernInputHost(_apiKeyBox, S(8), S(6))
            {
                Location = new Point(ix, cy),
                Size = new Size(iw - eyeW - S(6), S(30))
            };
            gemCard.Controls.Add(keyHost);

            _toggleKeyBtn = new ModernButton
            {
                Text = "显示",
                Variant = ButtonVariant.Secondary,
                CornerRadius = 6,
                Bounds = new Rectangle(ix + iw - eyeW, cy, eyeW, S(30))
            };
            _toggleKeyBtn.Click += (s, e) =>
            {
                _apiKeyBox.UseSystemPasswordChar = !_apiKeyBox.UseSystemPasswordChar;
                _toggleKeyBtn.Text = _apiKeyBox.UseSystemPasswordChar ? "显示" : "隐藏";
            };
            gemCard.Controls.Add(_toggleKeyBtn);
            cy += S(42);

            // Model ID + quick preset chips (replaces ugly ComboBox!)
            gemCard.Controls.Add(MakeCardLabel("模型 ID", lx, cy + S(6)));
            _modelBox = new TextBox
            {
                Font = new Font("Consolas", 9.5f),
                Text = string.IsNullOrWhiteSpace(_config.GeminiModel) ? "gemini-3.5-flash-lite" : _config.GeminiModel
            };
            ModernInputHost modelHost = new ModernInputHost(_modelBox, S(8), S(6))
            {
                Location = new Point(ix, cy),
                Size = new Size(iw, S(30))
            };
            gemCard.Controls.Add(modelHost);
            cy += S(35);

            // Quick clickable model chips
            string[] modelChips = { "gemini-3.5-flash-lite", "gemma-4-31b-it", "gemini-2.5-flash-lite" };
            int chipX = ix;
            foreach (string mc in modelChips)
            {
                string captured = mc;
                int cw = S(mc.Length > 18 ? 132 : 104);
                ModernButton chip = new ModernButton
                {
                    Text = captured,
                    Variant = ButtonVariant.Ghost,
                    CornerRadius = 5,
                    Font = new Font("Consolas", 7.5f),
                    Bounds = new Rectangle(chipX, cy, cw, S(22))
                };
                chip.Click += (s, e) => { _modelBox.Text = captured; };
                gemCard.Controls.Add(chip);
                chipX += cw + S(4);
            }
            cy += S(32);

            // Base URL
            gemCard.Controls.Add(MakeCardLabel("API 地址", lx, cy + S(6)));
            _baseUrlBox = new TextBox
            {
                Font = new Font("Consolas", 8.5f),
                Text = string.IsNullOrWhiteSpace(_config.GeminiBaseUrl) ? TranslateService.DefaultGeminiBaseUrl : _config.GeminiBaseUrl
            };
            ModernInputHost urlHost = new ModernInputHost(_baseUrlBox, S(8), S(6))
            {
                Location = new Point(ix, cy),
                Size = new Size(iw, S(30))
            };
            gemCard.Controls.Add(urlHost);
            cy += S(44);

            // Connection Test button + live result label
            _btnTestGemini = new ModernButton
            {
                Text = "测试 Gemini 连接",
                IconId = "translate",
                Variant = ButtonVariant.Violet,
                CornerRadius = 7,
                Bounds = new Rectangle(lx, cy, S(142), S(32))
            };
            _btnTestGemini.Click += async (s, e) => await TestGeminiAsync();
            gemCard.Controls.Add(_btnTestGemini);

            _geminiTestStatus = new Label
            {
                Text = "填好 Key 后点击测试验证模型连通性与速度",
                Font = new Font("Microsoft YaHei UI", 8f),
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.BgCard,
                Location = new Point(lx + S(152), cy + S(2)),
                Size = new Size(cardW - S(178), S(32))
            };
            gemCard.Controls.Add(_geminiTestStatus);

            page.Controls.Add(gemCard);
            return page;
        }

        private Panel BuildGeneralPage(Rectangle bounds)
        {
            Panel page = new Panel { Bounds = bounds, BackColor = UiTheme.BgBase };
            int cardX = S(24);
            int cardW = bounds.Width - S(48);

            // Card 0: Appearance Theme (Follow System / Light / Dark) with live preview!
            SettingsCardPanel themeCard = new SettingsCardPanel
            {
                Location = new Point(cardX, S(6)),
                Size = new Size(cardW, S(82))
            };
            themeCard.Controls.Add(MakeCardLabel("外观主题", S(16), S(12)));
            _segTheme = new ModernSegmentedControl
            {
                Items = new[] { "跟随系统", "浅色主题", "深色主题" },
                Location = new Point(S(16), S(38)),
                Size = new Size(cardW - S(32), S(30))
            };
            _segTheme.SelectedIndex = (int)_config.Theme;
            _segTheme.SelectedIndexChanged += (s, e) =>
            {
                ThemeMode preview = (ThemeMode)_segTheme.SelectedIndex;
                UiTheme.ApplyTheme(preview);
                RefreshLiveTheme();
            };
            themeCard.Controls.Add(_segTheme);
            page.Controls.Add(themeCard);

            // Card 1: OCR Engine
            SettingsCardPanel ocrCard = new SettingsCardPanel
            {
                Location = new Point(cardX, themeCard.Bottom + S(12)),
                Size = new Size(cardW, S(96))
            };
            bool rapidReady = RapidOcrClient.IsAvailable();
            ocrCard.Controls.Add(MakeCardLabel("OCR 文字识别引擎", S(16), S(12)));
            Label ocrSub = new Label
            {
                Text = rapidReady
                    ? "已检测到本地高精度 RapidOCR (PP-OCRv6)，空闲 3 分钟自动退出释放内存"
                    : "当前未检测到 RapidOCR 环境，将自动使用 Windows 系统内置 OCR",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = rapidReady ? UiTheme.AccentTeal : UiTheme.TextMuted,
                BackColor = UiTheme.BgCard,
                Location = new Point(S(16), S(33)),
                AutoSize = true
            };
            ocrCard.Controls.Add(ocrSub);

            _segOcrEngine = new ModernSegmentedControl
            {
                Items = new[] { "高精度本地引擎 (RapidOCR)", "极速轻量引擎 (Windows 内置)" },
                Location = new Point(S(16), S(54)),
                Size = new Size(cardW - S(32), S(30))
            };
            _segOcrEngine.SelectedIndex = _config.OcrEngine == OcrEngineMode.WindowsOcr ? 1 : 0;
            ocrCard.Controls.Add(_segOcrEngine);
            page.Controls.Add(ocrCard);

            // Card 2: Auto-scroll speed
            SettingsCardPanel scrollCard = new SettingsCardPanel
            {
                Location = new Point(cardX, ocrCard.Bottom + S(12)),
                Size = new Size(cardW, S(82))
            };
            scrollCard.Controls.Add(MakeCardLabel("长截屏自动滚动速度", S(16), S(12)));
            _segScrollSpeed = new ModernSegmentedControl
            {
                Items = new[] { "慢速 · 复杂网页", "标准 · 推荐", "快速 · 长文档" },
                Location = new Point(S(16), S(38)),
                Size = new Size(cardW - S(32), S(30))
            };
            if (_config.AutoScrollStepDelta >= -180) _segScrollSpeed.SelectedIndex = 0;
            else if (_config.AutoScrollStepDelta <= -320) _segScrollSpeed.SelectedIndex = 2;
            else _segScrollSpeed.SelectedIndex = 1;
            scrollCard.Controls.Add(_segScrollSpeed);
            page.Controls.Add(scrollCard);

            // Card 3: Launch at Windows Startup toggle
            SettingsCardPanel sysCard = new SettingsCardPanel
            {
                Location = new Point(cardX, scrollCard.Bottom + S(12)),
                Size = new Size(cardW, S(64))
            };
            sysCard.Controls.Add(MakeCardLabel("开机自动启动 LitePin", S(16), S(13)));
            Label sysSub = new Label
            {
                Text = "随 Windows 登录后静默常驻右下角系统托盘（待机内存约 6~19 MB）",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.BgCard,
                Location = new Point(S(16), S(35)),
                AutoSize = true
            };
            sysCard.Controls.Add(sysSub);

            _toggleStartup = new ModernToggleSwitch
            {
                Checked = IsAutoStartupEnabled(),
                Location = new Point(cardW - S(62), S(20)),
                Size = new Size(S(44), S(24))
            };
            sysCard.Controls.Add(_toggleStartup);
            page.Controls.Add(sysCard);

            return page;
        }

        private void RefreshLiveTheme()
        {
            UiTheme.ApplyModernChrome(this);
            BackColor = UiTheme.BgBase;
            ForeColor = UiTheme.TextPrimary;
            if (_sidebarPanel != null) ApplyThemeRecursive(_sidebarPanel, UiTheme.BgSidebar);
            if (_topBarPanel != null) ApplyThemeRecursive(_topBarPanel, UiTheme.BgBase);
            if (_footerPanel != null) ApplyThemeRecursive(_footerPanel, UiTheme.BgBase);
            if (_pageHotkeys != null) ApplyThemeRecursive(_pageHotkeys, UiTheme.BgBase);
            if (_pageTranslate != null) ApplyThemeRecursive(_pageTranslate, UiTheme.BgBase);
            if (_pageGeneral != null) ApplyThemeRecursive(_pageGeneral, UiTheme.BgBase);
            Invalidate(true);
        }

        private static void ApplyThemeRecursive(Control parent, Color surfaceBg)
        {
            if (parent is SettingsCardPanel)
            {
                parent.BackColor = UiTheme.BgBase;
                foreach (Control c in parent.Controls) ApplyThemeRecursive(c, UiTheme.BgCard);
            }
            else if (parent is ModernInputHost)
            {
                ((ModernInputHost)parent).RefreshThemeColors();
            }
            else if (parent is Label)
            {
                parent.BackColor = surfaceBg;
                Label lbl = (Label)parent;
                if (lbl.Font.Size <= 8.3f) lbl.ForeColor = UiTheme.TextSecondary;
                else lbl.ForeColor = UiTheme.TextPrimary;
            }
            else if (parent is SidebarTabButton)
            {
                parent.BackColor = UiTheme.BgSidebar;
            }
            else if (parent is Panel)
            {
                parent.BackColor = surfaceBg;
                foreach (Control c in parent.Controls) ApplyThemeRecursive(c, surfaceBg);
            }
            parent.Invalidate();
        }

        private Label MakeCardLabel(string text, int x, int y)
        {
            return new Label
            {
                Text = text,
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular),
                ForeColor = UiTheme.TextPrimary,
                BackColor = UiTheme.BgCard,
                Location = new Point(x, y),
                AutoSize = true
            };
        }

        private void SelectTab(SettingsTab tab)
        {
            _tabHotkeys.Active = (tab == SettingsTab.Hotkeys);
            _tabTranslate.Active = (tab == SettingsTab.Translate);
            _tabGeneral.Active = (tab == SettingsTab.General);

            _pageHotkeys.Visible = (tab == SettingsTab.Hotkeys);
            _pageTranslate.Visible = (tab == SettingsTab.Translate);
            _pageGeneral.Visible = (tab == SettingsTab.General);

            if (tab == SettingsTab.Hotkeys)
            {
                _pageTitle.Text = "全局快捷键";
                _pageSubtitle.Text = "自定义截图、自动贴图、长截屏、识字与翻译的触发热键";
            }
            else if (tab == SettingsTab.Translate)
            {
                _pageTitle.Text = "翻译引擎";
                _pageSubtitle.Text = "接入免费 Gemini 3.5 Flash Lite 提升英文文档与界面翻译质量";
            }
            else
            {
                _pageTitle.Text = "常规与 OCR";
                _pageSubtitle.Text = "切换文字识别引擎、长截屏自动滚动速度与开机自启";
            }
        }

        private void ApplyHotkeyPreset(HotkeyPreset preset)
        {
            AppConfig tmp = new AppConfig();
            tmp.ApplyPreset(preset);
            _boxCapture.Binding = tmp.HotkeyCapture;
            _boxCapturePin.Binding = tmp.HotkeyCapturePin;
            _boxLivePin.Binding = tmp.HotkeyLivePin;
            _boxLong.Binding = tmp.HotkeyLong;
            _boxOcr.Binding = tmp.HotkeyOcr;
            _boxTranslate.Binding = tmp.HotkeyTranslate;
            _boxPin.Binding = tmp.HotkeyPin;
            ValidateHotkeyConflicts();
        }

        private bool ValidateHotkeyConflicts()
        {
            bool conflict = false;
            for (int i = 0; i < _allHotkeyBoxes.Length; i++) _allHotkeyBoxes[i].HasConflict = false;

            for (int i = 0; i < _allHotkeyBoxes.Length; i++)
            {
                if (_allHotkeyBoxes[i].Binding.IsEmpty) continue;
                for (int j = i + 1; j < _allHotkeyBoxes.Length; j++)
                {
                    if (_allHotkeyBoxes[i].Binding.Equals(_allHotkeyBoxes[j].Binding))
                    {
                        _allHotkeyBoxes[i].HasConflict = true;
                        _allHotkeyBoxes[j].HasConflict = true;
                        conflict = true;
                    }
                }
            }

            if (conflict)
            {
                _footerHint.Text = "检测到重复快捷键（红框标出），请修改后再保存";
                _footerHint.ForeColor = Color.FromArgb(248, 113, 113);
                _btnSave.Enabled = false;
            }
            else
            {
                _footerHint.Text = "所有配置仅保存在本地 %APPDATA%\\LitePin";
                _footerHint.ForeColor = UiTheme.TextMuted;
                _btnSave.Enabled = true;
            }
            return !conflict;
        }

        private async System.Threading.Tasks.Task TestGeminiAsync()
        {
            _btnTestGemini.Enabled = false;
            string model = (_modelBox.Text ?? "").Trim();
            _geminiTestStatus.Text = "正在测试 " + model + " …";
            _geminiTestStatus.ForeColor = UiTheme.AccentBlueHover;

            GeminiTestResult res = await TranslateService.TestGeminiConnectionAsync(
                (_apiKeyBox.Text ?? "").Trim(),
                model,
                (_baseUrlBox.Text ?? "").Trim());
            if (IsDisposed) return;

            _btnTestGemini.Enabled = true;
            _geminiTestStatus.Text = res.Message;
            _geminiTestStatus.ForeColor = res.Success ? UiTheme.AccentTealHover : Color.FromArgb(248, 113, 113);
        }

        private void OnSaveClicked(object sender, EventArgs e)
        {
            if (!ValidateHotkeyConflicts())
            {
                SelectTab(SettingsTab.Hotkeys);
                return;
            }

            TranslateEngineMode transMode = _segTranslateEngine.SelectedIndex == 1
                ? TranslateEngineMode.GeminiApi
                : TranslateEngineMode.GoogleFree;
            string apiKey = (_apiKeyBox.Text ?? "").Trim();
            if (transMode == TranslateEngineMode.GeminiApi && string.IsNullOrWhiteSpace(apiKey))
            {
                SelectTab(SettingsTab.Translate);
                _geminiTestStatus.Text = "已选 Gemini API 但未填 Key，请先填入 Key 或切回 Google 翻译";
                _geminiTestStatus.ForeColor = Color.FromArgb(248, 113, 113);
                return;
            }

            // Apply all settings into _config
            _config.HotkeyCapture = _boxCapture.Binding;
            _config.HotkeyCapturePin = _boxCapturePin.Binding;
            _config.HotkeyLivePin = _boxLivePin.Binding;
            _config.HotkeyLong = _boxLong.Binding;
            _config.HotkeyOcr = _boxOcr.Binding;
            _config.HotkeyTranslate = _boxTranslate.Binding;
            _config.HotkeyPin = _boxPin.Binding;

            _config.TranslateEngine = transMode;
            _config.GeminiApiKey = apiKey;
            string model = (_modelBox.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(model)) _config.GeminiModel = model;
            string baseUrl = (_baseUrlBox.Text ?? "").Trim().TrimEnd('/');
            _config.GeminiBaseUrl = string.IsNullOrEmpty(baseUrl) ? TranslateService.DefaultGeminiBaseUrl : baseUrl;

            _config.Theme = (ThemeMode)_segTheme.SelectedIndex;
            UiTheme.ApplyTheme(_config.Theme);

            _config.OcrEngine = _segOcrEngine.SelectedIndex == 1 ? OcrEngineMode.WindowsOcr : OcrEngineMode.Auto;
            if (_config.OcrEngine == OcrEngineMode.WindowsOcr) RapidOcrClient.Shutdown();

            if (_segScrollSpeed.SelectedIndex == 0) { _config.AutoScrollStepDelta = -160; _config.AutoScrollIntervalMs = 320; }
            else if (_segScrollSpeed.SelectedIndex == 2) { _config.AutoScrollStepDelta = -360; _config.AutoScrollIntervalMs = 210; }
            else { _config.AutoScrollStepDelta = -240; _config.AutoScrollIntervalMs = 260; }

            SetAutoStartupEnabled(_toggleStartup.Checked);
            _config.Save();

            DialogResult = DialogResult.OK;
            Close();
        }

        private static bool IsAutoStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRegPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(StartupValueName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch { return false; }
        }

        private static void SetAutoStartupEnabled(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRegPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exe = Application.ExecutablePath;
                        key.SetValue(StartupValueName, "\"" + exe + "\"");
                    }
                    else
                    {
                        key.DeleteValue(StartupValueName, false);
                    }
                }
            }
            catch { }
        }

        private void AttachDrag(Control ctrl)
        {
            bool dragging = false;
            Point startMouse = Point.Empty;
            Point startWin = Point.Empty;

            ctrl.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    dragging = true;
                    startMouse = Cursor.Position;
                    startWin = Location;
                }
            };
            ctrl.MouseMove += (s, e) =>
            {
                if (dragging)
                {
                    Point cur = Cursor.Position;
                    Location = new Point(startWin.X + (cur.X - startMouse.X), startWin.Y + (cur.Y - startMouse.Y));
                }
            };
            ctrl.MouseUp += (s, e) => { dragging = false; };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen border = new Pen(UiTheme.BorderCard, 1f))
                e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }
    }
}
