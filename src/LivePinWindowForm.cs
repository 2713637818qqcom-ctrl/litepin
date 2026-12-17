using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LitePin
{
    /// <summary>
    /// Live Pin (活体贴图): GPU-composited real-time cropped view of any desktop window region
    /// using Windows native DWM Thumbnail API (~0% CPU, 60 FPS even while source window is covered).
    /// Supports drag to move, wheel zoom, Ctrl+wheel opacity, freeze-to-static-pin, and jump to source window.
    /// </summary>
    internal sealed class LivePinWindowForm : Form
    {
        private readonly IntPtr _sourceHwnd;
        private readonly Rectangle _sourceCropRect; // Relative to source window rect
        private readonly Action<Bitmap, Point> _onFreezeToPinCallback;

        private IntPtr _thumbnailId = IntPtr.Zero;
        private double _scale = 1.0;
        private bool _dragging;
        private bool _isMouseOver;
        private bool _isTopMost = true;
        private bool _sourceClosed;
        private bool _sourceMinimized;
        private Point _dragStartScreen;
        private Point _dragStartWindow;

        private string _hudText;
        private readonly Timer _hudTimer;
        private readonly Timer _watchTimer;

        public bool RegisteredSuccessfully { get { return _thumbnailId != IntPtr.Zero; } }

        public LivePinWindowForm(
            IntPtr sourceHwnd,
            Rectangle sourceCropRect,
            Point initialScreenLocation,
            Action<Bitmap, Point> onFreezeToPinCallback)
        {
            _sourceHwnd = sourceHwnd;
            _sourceCropRect = sourceCropRect;
            _onFreezeToPinCallback = onFreezeToPinCallback;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = UiTheme.BgBase;
            UiTheme.ApplyModernChrome(this, smallRadius: true);

            Screen scr = Screen.FromPoint(initialScreenLocation);
            Rectangle wa = scr.WorkingArea;
            double maxInitW = wa.Width * 0.75;
            double maxInitH = wa.Height * 0.75;
            if (_sourceCropRect.Width > maxInitW || _sourceCropRect.Height > maxInitH)
            {
                _scale = Math.Min(maxInitW / _sourceCropRect.Width, maxInitH / _sourceCropRect.Height);
                _scale = Math.Max(0.25, Math.Min(1.0, _scale));
            }

            int initW = Math.Max(48, (int)Math.Round(_sourceCropRect.Width * _scale)) + 4;
            int initH = Math.Max(48, (int)Math.Round(_sourceCropRect.Height * _scale)) + 4;
            Size = new Size(initW, initH);

            int x = Math.Max(wa.Left, Math.Min(initialScreenLocation.X - 2, wa.Right - initW));
            int y = Math.Max(wa.Top, Math.Min(initialScreenLocation.Y - 2, wa.Bottom - initH));
            Location = new Point(x, y);

            _hudTimer = new Timer { Interval = 1600 };
            _hudTimer.Tick += (s, e) =>
            {
                _hudTimer.Stop();
                _hudText = null;
                Invalidate();
            };

            _watchTimer = new Timer { Interval = 800 };
            _watchTimer.Tick += (s, e) => CheckSourceWindowState();

            ContextMenuStrip = BuildContextMenu();
            UiTheme.StyleContextMenu(ContextMenuStrip);

            MouseDown += OnMouseDownHandler;
            MouseMove += OnMouseMoveHandler;
            MouseUp += OnMouseUpHandler;
            MouseEnter += (s, e) => { _isMouseOver = true; Invalidate(); };
            MouseLeave += (s, e) => { _isMouseOver = false; Invalidate(); };
            MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) Close(); };
            MouseWheel += OnMouseWheelHandler;
            KeyDown += OnKeyDownHandler;
            Shown += OnShownHandler;
            Resize += (s, e) => UpdateThumbnailRect();
            FormClosed += (s, e) => UnregisterThumbnail();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        private void OnShownHandler(object sender, EventArgs e)
        {
            if (RegisterThumbnail())
            {
                _watchTimer.Start();
                ShowHud("LIVE 实时画面 · 滚轮缩放 · 双击关闭");
            }
            else
            {
                _sourceClosed = true;
                ShowHud("无法绑定目标窗口实时画面");
            }
        }

        private bool RegisterThumbnail()
        {
            if (_sourceHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_sourceHwnd)) return false;

            int hr = NativeMethods.DwmRegisterThumbnail(Handle, _sourceHwnd, out _thumbnailId);
            if (hr != 0 || _thumbnailId == IntPtr.Zero)
            {
                _thumbnailId = IntPtr.Zero;
                return false;
            }

            UpdateThumbnailRect();
            return true;
        }

        private void UpdateThumbnailRect()
        {
            if (_thumbnailId == IntPtr.Zero || IsDisposed) return;

            NativeMethods.SIZE srcSize;
            int qhr = NativeMethods.DwmQueryThumbnailSourceSize(_thumbnailId, out srcSize);
            if (qhr != 0 || srcSize.cx <= 0 || srcSize.cy <= 0) return;

            int sl = Math.Max(0, Math.Min(srcSize.cx - 2, _sourceCropRect.Left));
            int st = Math.Max(0, Math.Min(srcSize.cy - 2, _sourceCropRect.Top));
            int sr = Math.Max(sl + 2, Math.Min(srcSize.cx, _sourceCropRect.Right));
            int sb = Math.Max(st + 2, Math.Min(srcSize.cy, _sourceCropRect.Bottom));

            NativeMethods.DWM_THUMBNAIL_PROPERTIES props = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = NativeMethods.DWM_TNP_VISIBLE
                        | NativeMethods.DWM_TNP_RECTDESTINATION
                        | NativeMethods.DWM_TNP_RECTSOURCE
                        | NativeMethods.DWM_TNP_OPACITY
                        | NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY,
                rcSource = new NativeMethods.RECT(sl, st, sr, sb),
                rcDestination = new NativeMethods.RECT(2, 2, Math.Max(4, Width - 2), Math.Max(4, Height - 2)),
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false
            };

            NativeMethods.DwmUpdateThumbnailProperties(_thumbnailId, ref props);
        }

        private void UnregisterThumbnail()
        {
            _watchTimer.Stop();
            if (_thumbnailId != IntPtr.Zero)
            {
                try { NativeMethods.DwmUnregisterThumbnail(_thumbnailId); } catch { }
                _thumbnailId = IntPtr.Zero;
            }
        }

        private void CheckSourceWindowState()
        {
            if (IsDisposed) return;
            if (!NativeMethods.IsWindow(_sourceHwnd))
            {
                _sourceClosed = true;
                UnregisterThumbnail();
                ShowHud("原窗口已关闭");
                Invalidate();
                return;
            }

            bool iconic = NativeMethods.IsIconic(_sourceHwnd);
            if (iconic != _sourceMinimized)
            {
                _sourceMinimized = iconic;
                if (iconic)
                {
                    ShowHud("原窗口已最小化（恢复窗口继续刷新）");
                }
                else
                {
                    UpdateThumbnailRect();
                    ShowHud("已恢复实时刷新");
                }
            }
        }

        private ContextMenuStrip BuildContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            menu.Items.Add(new ToolStripMenuItem("定格为静态贴图（可识字/翻译）", UiTheme.CreateMenuIcon("pin", UiTheme.AccentBlueHover), (s, e) => FreezeToStaticPin()) { ShortcutKeyDisplayString = "F" });
            menu.Items.Add(new ToolStripMenuItem("激活并定位原窗口", UiTheme.CreateMenuIcon("capture", UiTheme.AccentTealHover), (s, e) => ActivateSourceWindow()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("恢复原始尺寸 (100%)", null, (s, e) => SetScale(1.0, PointToClient(Cursor.Position))) { ShortcutKeyDisplayString = "0" });

            ToolStripMenuItem topItem = new ToolStripMenuItem("窗口置顶") { Checked = true, CheckOnClick = true };
            topItem.CheckedChanged += (s, e) =>
            {
                _isTopMost = topItem.Checked;
                TopMost = _isTopMost;
                ShowHud(_isTopMost ? "已置顶" : "已取消置顶");
            };
            menu.Items.Add(topItem);

            ToolStripMenuItem opacityMenu = new ToolStripMenuItem("透明度");
            int[] levels = { 100, 85, 70, 50, 30 };
            foreach (int pct in levels)
            {
                int p = pct;
                opacityMenu.DropDownItems.Add(p + "%", null, (s, e) =>
                {
                    Opacity = p / 100.0;
                    ShowHud("透明度 " + p + "%");
                });
            }
            menu.Items.Add(opacityMenu);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("关闭活体贴图", UiTheme.CreateMenuIcon("cancel", Color.FromArgb(248, 113, 113)), (s, e) => Close()) { ShortcutKeyDisplayString = "Esc" });
            return menu;
        }

        private void ActivateSourceWindow()
        {
            if (_sourceHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_sourceHwnd)) return;
            if (NativeMethods.IsIconic(_sourceHwnd))
            {
                NativeMethods.ShowWindow(_sourceHwnd, NativeMethods.SW_RESTORE);
            }
            NativeMethods.SetForegroundWindow(_sourceHwnd);
        }

        private void FreezeToStaticPin()
        {
            if (_onFreezeToPinCallback == null) return;
            try
            {
                Rectangle grabRect = new Rectangle(Left + 2, Top + 2, Math.Max(4, Width - 4), Math.Max(4, Height - 4));
                Bitmap snap = NativeMethods.CaptureRegion(grabRect);
                Point loc = new Point(Left + 18, Top + 18);
                _onFreezeToPinCallback(snap, loc);
            }
            catch { }
        }

        private void OnMouseDownHandler(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStartScreen = Cursor.Position;
                _dragStartWindow = Location;
                Cursor = Cursors.SizeAll;
            }
        }

        private void OnMouseMoveHandler(object sender, MouseEventArgs e)
        {
            if (_dragging)
            {
                Point cur = Cursor.Position;
                Location = new Point(
                    _dragStartWindow.X + (cur.X - _dragStartScreen.X),
                    _dragStartWindow.Y + (cur.Y - _dragStartScreen.Y));
            }
        }

        private void OnMouseUpHandler(object sender, MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                Cursor = Cursors.Default;
            }
        }

        private void OnMouseWheelHandler(object sender, MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) == Keys.Control)
            {
                double delta = e.Delta > 0 ? 0.08 : -0.08;
                double next = Math.Max(0.20, Math.Min(1.0, Opacity + delta));
                Opacity = next;
                ShowHud("透明度 " + (int)Math.Round(next * 100) + "%");
                return;
            }

            double factor = e.Delta > 0 ? 1.1 : (1.0 / 1.1);
            double nextScale = Math.Max(0.25, Math.Min(3.0, _scale * factor));
            SetScale(nextScale, e.Location);
        }

        private void SetScale(double newScale, Point anchorClient)
        {
            double oldScale = _scale;
            _scale = newScale;

            int newW = Math.Max(48, (int)Math.Round(_sourceCropRect.Width * _scale)) + 4;
            int newH = Math.Max(48, (int)Math.Round(_sourceCropRect.Height * _scale)) + 4;

            double ratio = newScale / oldScale;
            int dx = (int)Math.Round(anchorClient.X * (1.0 - ratio));
            int dy = (int)Math.Round(anchorClient.Y * (1.0 - ratio));

            SetBounds(Left + dx, Top + dy, newW, newH);
            UpdateThumbnailRect();
            ShowHud((int)Math.Round(_scale * 100) + "%");
            Invalidate();
        }

        private void OnKeyDownHandler(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0) SetScale(1.0, new Point(Width / 2, Height / 2));
            else if (e.KeyCode == Keys.F && !e.Control && !e.Alt) FreezeToStaticPin();
        }

        private void ShowHud(string text)
        {
            _hudText = text;
            _hudTimer.Stop();
            _hudTimer.Start();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            if (_sourceClosed)
            {
                g.Clear(UiTheme.BgBase);
                using (Font f = new Font("Microsoft YaHei UI", 9f))
                using (Brush b = new SolidBrush(UiTheme.TextSecondary))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("原窗口已关闭 (Esc 退出)", f, b, ClientRectangle, sf);
                }
            }

            // Subtle hairline border at rest, crisp emerald/teal LIVE glow when hovered
            bool active = _isMouseOver || _dragging;
            Color restBorder = UiTheme.IsDark ? Color.FromArgb(75, 16, 185, 129) : Color.FromArgb(85, 13, 148, 136);
            Color borderCol = _sourceClosed
                ? UiTheme.AccentDanger
                : (active ? UiTheme.AccentTealHover : restBorder);
            using (Pen bp = new Pen(borderCol, active ? 1.8f : 1.2f))
            {
                g.DrawRectangle(bp, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            }

            // Note: DWM thumbnail draws over the client area directly in GPU compositor;
            // we keep the 2px perimeter frame clean and subtle.
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UnregisterThumbnail();
                if (_hudTimer != null) _hudTimer.Dispose();
                if (_watchTimer != null) _watchTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
