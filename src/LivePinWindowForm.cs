using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LitePin
{
    internal enum LivePinMode
    {
        ThumbnailView = 0,      // Borderless GPU mirror, drag anywhere, wheel zoom
        ThumbnailForward = 1,   // GPU mirror (original window stays separate) + mapped input forwarding
        ReparentInteractive = 2 // True interactive: source window stays top-level, clipped with a window region, auto-restores on close
    }

    /// <summary>
    /// Dual-mode Live Pin (活体贴图):
    /// 1) Thumbnail View / Background Input Forward (original window stays separate, 60 FPS GPU DWM thumbnail, zoomable)
    /// 2) True Interactive Mode: the source window is NOT reparented (SetParent broke input in Chromium/Electron).
    ///    Instead it stays a native top-level window, is cropped with SetWindowRgn and moved under the pin's frame hole,
    ///    so real clicks / wheel / keyboard / IME go straight to the app. Everything is restored on close.
    /// </summary>
    internal sealed class LivePinWindowForm : Form
    {
        private static readonly List<LivePinWindowForm> _reparentedRegistry = new List<LivePinWindowForm>();
        private const int MiniBarHeight = 28;

        private readonly IntPtr _sourceHwnd;
        private readonly Rectangle _sourceCropRect; // Relative to source window rect
        private readonly Action<Bitmap, Point> _onFreezeToPinCallback;

        private LivePinMode _mode = LivePinMode.ThumbnailView;
        private IntPtr _thumbnailId = IntPtr.Zero;
        private double _scale = 1.0;
        private bool _dragging;
        private bool _isMouseOver;
        private bool _isTopMost = true;
        private bool _sourceClosed;
        private bool _sourceMinimized;
        private Point _dragStartScreen;
        private Point _dragStartWindow;

        // Reparent restore snapshot
        private bool _isReparented;
        private IntPtr _origParent;
        private int _origStyle;
        private int _origExStyle;
        private NativeMethods.RECT _origRect;
        private NativeMethods.WINDOWPLACEMENT _origPlacement;
        private IntPtr _origRegion;
        private bool _origTopMost;
        private int _origW;
        private int _origH;

        // UI chrome for interactive modes
        private readonly Panel _miniBar;
        private readonly Label _miniBarTitle;
        private readonly ModernButton _btnModeSwitch;
        private readonly ModernButton _btnFreeze;
        private readonly ModernButton _btnCloseBar;
        private readonly Panel _clipHostPanel;

        private readonly Timer _watchTimer;
        private ToolStripMenuItem _miForwardToggle;
        private ToolStripMenuItem _miReparentToggle;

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

            // Sleek micro top bar (visible only in Forward / Reparent interactive modes)
            _miniBar = new Panel
            {
                Location = new Point(1, 1),
                Height = MiniBarHeight,
                BackColor = UiTheme.BgHeader,
                Visible = false,
                Cursor = Cursors.SizeAll
            };
            AttachBarDrag(_miniBar);

            _miniBarTitle = new Label
            {
                Text = "LIVE",
                Font = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold),
                ForeColor = UiTheme.TextPrimary,
                BackColor = UiTheme.BgHeader,
                Location = new Point(10, 6),
                AutoSize = true,
                Cursor = Cursors.SizeAll
            };
            AttachBarDrag(_miniBarTitle);
            _miniBar.Controls.Add(_miniBarTitle);

            _btnModeSwitch = new ModernButton
            {
                Text = "真交互",
                Variant = ButtonVariant.Violet,
                CornerRadius = 5,
                Font = new Font("Microsoft YaHei UI", 7.5f),
                Size = new Size(54, 20)
            };
            _btnModeSwitch.Click += (s, e) =>
            {
                if (_mode == LivePinMode.ReparentInteractive) SetMode(LivePinMode.ThumbnailView);
                else SetMode(LivePinMode.ReparentInteractive);
            };
            _miniBar.Controls.Add(_btnModeSwitch);

            _btnFreeze = new ModernButton
            {
                IconId = "pin",
                Variant = ButtonVariant.Ghost,
                CornerRadius = 5,
                Size = new Size(22, 20)
            };
            _btnFreeze.Click += (s, e) => FreezeToStaticPin();
            _miniBar.Controls.Add(_btnFreeze);

            _btnCloseBar = new ModernButton
            {
                IconId = "cancel",
                Variant = ButtonVariant.Ghost,
                CornerRadius = 5,
                Size = new Size(22, 20)
            };
            _btnCloseBar.Click += (s, e) => Close();
            _miniBar.Controls.Add(_btnCloseBar);
            Controls.Add(_miniBar);

            // Clipping container used only in ReparentInteractive mode
            _clipHostPanel = new Panel
            {
                BackColor = UiTheme.BgBase,
                Visible = false
            };
            Controls.Add(_clipHostPanel);

            // Compute initial bounds
            Screen scr = Screen.FromPoint(initialScreenLocation);
            Rectangle wa = scr.WorkingArea;
            double maxInitW = wa.Width * 0.75;
            double maxInitH = wa.Height * 0.75;
            if (_sourceCropRect.Width > maxInitW || _sourceCropRect.Height > maxInitH)
            {
                _scale = Math.Min(maxInitW / _sourceCropRect.Width, maxInitH / _sourceCropRect.Height);
                _scale = Math.Max(0.25, Math.Min(1.0, _scale));
            }

            int initW = Math.Max(140, (int)Math.Round(_sourceCropRect.Width * _scale)) + 4;
            int initH = Math.Max(60, (int)Math.Round(_sourceCropRect.Height * _scale)) + 4;
            Size = new Size(initW, initH);

            int x = Math.Max(wa.Left, Math.Min(initialScreenLocation.X - 2, wa.Right - initW));
            int y = Math.Max(wa.Top, Math.Min(initialScreenLocation.Y - 2, wa.Bottom - initH));
            Location = new Point(x, y);

            _watchTimer = new Timer { Interval = 800 };
            _watchTimer.Tick += (s, e) => CheckSourceWindowState();

            ContextMenuStrip = BuildContextMenu();
            UiTheme.StyleContextMenu(ContextMenuStrip);

            MouseDown += OnMouseDownHandler;
            MouseMove += OnMouseMoveHandler;
            MouseUp += OnMouseUpHandler;
            MouseEnter += (s, e) => { _isMouseOver = true; Invalidate(); };
            MouseLeave += (s, e) => { _isMouseOver = false; Invalidate(); };
            MouseDoubleClick += OnMouseDoubleClickHandler;
            MouseWheel += OnMouseWheelHandler;
            KeyDown += OnKeyDownHandler;
            KeyPress += OnKeyPressHandler;
            Shown += OnShownHandler;
            Resize += (s, e) => LayoutChildren();
            LocationChanged += (s, e) => { if (_isReparented) PositionReparentedChild(); };
            FormClosing += (s, e) => RestoreReparentedWindow();
            FormClosed += (s, e) =>
            {
                RestoreReparentedWindow();
                UnregisterThumbnail();
            };

            LayoutChildren();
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

        public static void RestoreAllReparentedWindows()
        {
            LivePinWindowForm[] snapshot;
            lock (_reparentedRegistry)
            {
                snapshot = _reparentedRegistry.ToArray();
            }
            for (int i = 0; i < snapshot.Length; i++)
            {
                try { snapshot[i].RestoreReparentedWindow(); } catch { }
            }
        }

        public void RefreshTheme()
        {
            UiTheme.ApplyModernChrome(this, smallRadius: true);
            BackColor = UiTheme.BgBase;
            _miniBar.BackColor = UiTheme.BgHeader;
            _miniBarTitle.BackColor = UiTheme.BgHeader;
            _miniBarTitle.ForeColor = UiTheme.TextPrimary;
            _clipHostPanel.BackColor = UiTheme.BgBase;
            Invalidate(true);
        }

        private void OnShownHandler(object sender, EventArgs e)
        {
            if (RegisterThumbnail())
            {
                _watchTimer.Start();
            }
            else
            {
                _sourceClosed = true;
                Invalidate();
            }
        }

        private int TopContentOffset
        {
            get { return _mode == LivePinMode.ThumbnailView ? 2 : (MiniBarHeight + 2); }
        }

        private void LayoutChildren()
        {
            bool showBar = (_mode != LivePinMode.ThumbnailView);
            _miniBar.Visible = showBar;
            if (showBar)
            {
                _miniBar.SetBounds(1, 1, Math.Max(40, Width - 2), MiniBarHeight);
                _btnCloseBar.Location = new Point(_miniBar.Width - 26, 4);
                _btnFreeze.Location = new Point(_miniBar.Width - 50, 4);
                _btnModeSwitch.Location = new Point(_miniBar.Width - 108, 4);
            }

            if (_mode == LivePinMode.ReparentInteractive)
            {
                _clipHostPanel.Visible = false;
                UpdateInteractiveFrameRegion();
            }
            else
            {
                _clipHostPanel.Visible = false;
                if (Region != null) Region = null;
                UpdateThumbnailRect();
            }
        }

        /// <summary>
        /// In true-interactive mode our own frame only paints the title bar + thin border;
        /// the content hole is cut out of the frame's window region so the real source window
        /// (which sits in that hole) receives mouse/keyboard input directly.
        /// </summary>
        private void UpdateInteractiveFrameRegion()
        {
            if (!_isReparented)
            {
                if (Region != null) Region = null;
                return;
            }
            try
            {
                Rectangle full = new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height));
                Rectangle hole = new Rectangle(2, TopContentOffset, Math.Max(1, Width - 4), Math.Max(1, Height - TopContentOffset - 2));
                using (Region r = new Region(full))
                {
                    r.Exclude(hole);
                    Region = r.Clone();
                }
            }
            catch { }
        }

        public void SetMode(LivePinMode nextMode)
        {
            if (_mode == nextMode || _sourceClosed) return;

            bool hadBar = (_mode != LivePinMode.ThumbnailView);
            bool needBar = (nextMode != LivePinMode.ThumbnailView);

            // Leaving Reparent -> restore real window back to desktop first!
            if (_mode == LivePinMode.ReparentInteractive)
            {
                RestoreReparentedWindow();
            }

            if (nextMode == LivePinMode.ReparentInteractive)
            {
                UnregisterThumbnail();

                // Enter 1:1 Reparent mode with guaranteed state snapshot
                if (!EnterReparentMode())
                {
                    // Fallback gracefully back to thumbnail if OS/UWP refuses SetParent
                    _mode = LivePinMode.ThumbnailView;
                    RegisterThumbnail();
                    LayoutChildren();
                    Invalidate();
                    return;
                }

                _mode = LivePinMode.ReparentInteractive;
                _scale = 1.0;
                int newW = Math.Max(160, _sourceCropRect.Width) + 4;
                int newH = _sourceCropRect.Height + MiniBarHeight + 4;
                int ny = hadBar ? Top : Math.Max(0, Top - MiniBarHeight);
                SetBounds(Left, ny, newW, newH);

                _miniBarTitle.Text = "真交互 (关闭还原)";
                _btnModeSwitch.Text = "切回投影";
                _btnModeSwitch.Variant = ButtonVariant.Secondary;
                LayoutChildren();
                PositionReparentedChild();
                Invalidate();
                return;
            }

            // Switching to ThumbnailView or ThumbnailForward
            _mode = nextMode;
            if (_thumbnailId == IntPtr.Zero) RegisterThumbnail();

            if (!hadBar && needBar)
            {
                SetBounds(Left, Math.Max(0, Top - MiniBarHeight), Width, Height + MiniBarHeight);
            }
            else if (hadBar && !needBar)
            {
                SetBounds(Left, Top + MiniBarHeight, Width, Math.Max(48, Height - MiniBarHeight));
            }

            if (_mode == LivePinMode.ThumbnailForward)
            {
                _miniBarTitle.Text = "后台转发 (分开)";
                _btnModeSwitch.Text = "真交互";
                _btnModeSwitch.Variant = ButtonVariant.Violet;
            }

            LayoutChildren();
            Invalidate();
        }

        private bool EnterReparentMode()
        {
            if (_sourceHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_sourceHwnd)) return false;

            _origPlacement = new NativeMethods.WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };
            NativeMethods.GetWindowPlacement(_sourceHwnd, ref _origPlacement);
            if (NativeMethods.IsIconic(_sourceHwnd))
            {
                NativeMethods.ShowWindow(_sourceHwnd, NativeMethods.SW_RESTORE);
            }
            // A maximized window cannot be freely repositioned; work with its normal (restored) rect
            // and re-maximize it from _origPlacement on restore.
            if (NativeMethods.IsZoomed(_sourceHwnd))
            {
                NativeMethods.ShowWindow(_sourceHwnd, NativeMethods.SW_RESTORE);
            }
            if (!NativeMethods.GetWindowRect(_sourceHwnd, out _origRect)) return false;
            _origW = Math.Max(100, _origRect.Right - _origRect.Left);
            _origH = Math.Max(100, _origRect.Bottom - _origRect.Top);

            _origExStyle = NativeMethods.GetWindowLong(_sourceHwnd, NativeMethods.GWL_EXSTYLE);
            _origTopMost = (_origExStyle & NativeMethods.WS_EX_TOPMOST) != 0;

            // Keep a copy of the window's original region (usually none) so restore is exact.
            _origRegion = IntPtr.Zero;
            try
            {
                IntPtr probe = NativeMethods.CreateRectRgn(0, 0, 0, 0);
                if (probe != IntPtr.Zero)
                {
                    int gr = NativeMethods.GetWindowRgn(_sourceHwnd, probe);
                    if (gr == 2 || gr == 3) _origRegion = probe; // non-empty region exists -> keep the copy
                    else NativeMethods.DeleteObject(probe);
                }
            }
            catch { _origRegion = IntPtr.Zero; }

            int rl = Math.Max(0, _sourceCropRect.Left);
            int rt = Math.Max(0, _sourceCropRect.Top);
            int rr = Math.Min(_origW, _sourceCropRect.Right);
            int rb = Math.Min(_origH, _sourceCropRect.Bottom);
            if (rr - rl < 8 || rb - rt < 8) return false;

            IntPtr rgn = NativeMethods.CreateRectRgn(rl, rt, rr, rb);
            if (rgn == IntPtr.Zero) return false;
            IntPtr prev = NativeMethods.SetWindowRgn(_sourceHwnd, rgn, true);
            if (prev == IntPtr.Zero)
            {
                NativeMethods.DeleteObject(rgn);
                return false;
            }

            _isReparented = true;
            lock (_reparentedRegistry)
            {
                if (!_reparentedRegistry.Contains(this)) _reparentedRegistry.Add(this);
            }
            return true;
        }

        private void PositionReparentedChild()
        {
            if (!_isReparented || !NativeMethods.IsWindow(_sourceHwnd)) return;
            if (IsDisposed || !IsHandleCreated) return;
            int holeX = Left + 2;
            int holeY = Top + TopContentOffset;
            int x = holeX - Math.Max(0, _sourceCropRect.Left);
            int y = holeY - Math.Max(0, _sourceCropRect.Top);
            IntPtr after = (_isTopMost || _origTopMost) ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
            try
            {
                NativeMethods.SetWindowPos(_sourceHwnd, after, x, y, _origW, _origH,
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
            }
            catch { }
        }

        public void RestoreReparentedWindow()
        {
            if (!_isReparented) return;
            _isReparented = false;
            lock (_reparentedRegistry)
            {
                _reparentedRegistry.Remove(this);
            }
            try { Region = null; } catch { }

            if (_sourceHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_sourceHwnd))
            {
                if (_origRegion != IntPtr.Zero) { try { NativeMethods.DeleteObject(_origRegion); } catch { } _origRegion = IntPtr.Zero; }
                return;
            }

            try
            {
                if (_origRegion != IntPtr.Zero)
                {
                    IntPtr clone = NativeMethods.CreateRectRgn(0, 0, 0, 0);
                    if (clone != IntPtr.Zero)
                    {
                        NativeMethods.CombineRgn(clone, _origRegion, IntPtr.Zero, NativeMethods.RGN_COPY);
                        if (NativeMethods.SetWindowRgn(_sourceHwnd, clone, true) == IntPtr.Zero)
                            NativeMethods.DeleteObject(clone);
                    }
                    NativeMethods.DeleteObject(_origRegion);
                    _origRegion = IntPtr.Zero;
                }
                else
                {
                    NativeMethods.SetWindowRgn(_sourceHwnd, IntPtr.Zero, true);
                }

                int w = Math.Max(100, _origW);
                int h = Math.Max(100, _origH);
                IntPtr after = _origTopMost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
                NativeMethods.SetWindowPos(
                    _sourceHwnd, after,
                    _origRect.Left, _origRect.Top, w, h,
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);

                if (_origPlacement.showCmd == NativeMethods.SW_SHOWMAXIMIZED)
                {
                    NativeMethods.ShowWindow(_sourceHwnd, NativeMethods.SW_SHOWMAXIMIZED);
                }
                else
                {
                    NativeMethods.SetWindowPlacement(_sourceHwnd, ref _origPlacement);
                }
            }
            catch { }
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
            if (_thumbnailId == IntPtr.Zero || IsDisposed || _mode == LivePinMode.ReparentInteractive) return;

            NativeMethods.SIZE srcSize;
            int qhr = NativeMethods.DwmQueryThumbnailSourceSize(_thumbnailId, out srcSize);
            if (qhr != 0 || srcSize.cx <= 0 || srcSize.cy <= 0) return;

            int sl = Math.Max(0, Math.Min(srcSize.cx - 2, _sourceCropRect.Left));
            int st = Math.Max(0, Math.Min(srcSize.cy - 2, _sourceCropRect.Top));
            int sr = Math.Max(sl + 2, Math.Min(srcSize.cx, _sourceCropRect.Right));
            int sb = Math.Max(st + 2, Math.Min(srcSize.cy, _sourceCropRect.Bottom));

            int destTop = TopContentOffset;
            NativeMethods.DWM_THUMBNAIL_PROPERTIES props = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = NativeMethods.DWM_TNP_VISIBLE
                        | NativeMethods.DWM_TNP_RECTDESTINATION
                        | NativeMethods.DWM_TNP_RECTSOURCE
                        | NativeMethods.DWM_TNP_OPACITY
                        | NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY,
                rcSource = new NativeMethods.RECT(sl, st, sr, sb),
                rcDestination = new NativeMethods.RECT(2, destTop, Math.Max(4, Width - 2), Math.Max(destTop + 4, Height - 2)),
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false
            };

            NativeMethods.DwmUpdateThumbnailProperties(_thumbnailId, ref props);
        }

        private void UnregisterThumbnail()
        {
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
                _watchTimer.Stop();
                _isReparented = false;
                UnregisterThumbnail();
                Invalidate();
                return;
            }

            if (_mode != LivePinMode.ReparentInteractive)
            {
                bool iconic = NativeMethods.IsIconic(_sourceHwnd);
                if (iconic != _sourceMinimized)
                {
                    _sourceMinimized = iconic;
                    if (!iconic) UpdateThumbnailRect();
                }
            }
        }

        // --- Input Coordinate Mapping & Forwarding (ThumbnailForward mode) ---

        private bool TryMapClientToSourceScreen(Point clientPt, out int screenX, out int screenY)
        {
            screenX = 0;
            screenY = 0;
            if (_sourceHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_sourceHwnd)) return false;

            int destLeft = 2;
            int destTop = TopContentOffset;
            int destW = Math.Max(1, Width - 4);
            int destH = Math.Max(1, Height - destTop - 2);

            if (clientPt.X < destLeft || clientPt.X > destLeft + destW || clientPt.Y < destTop || clientPt.Y > destTop + destH)
                return false;

            NativeMethods.RECT winRect;
            if (!NativeMethods.GetWindowRect(_sourceHwnd, out winRect)) return false;

            double relX = (double)(clientPt.X - destLeft) / destW;
            double relY = (double)(clientPt.Y - destTop) / destH;

            int srcWinX = _sourceCropRect.Left + (int)Math.Round(relX * _sourceCropRect.Width);
            int srcWinY = _sourceCropRect.Top + (int)Math.Round(relY * _sourceCropRect.Height);

            screenX = winRect.Left + srcWinX;
            screenY = winRect.Top + srcWinY;
            return true;
        }

        private void ForwardMouseEvent(uint msg, int wParamFlags, Point clientPt)
        {
            int sx, sy;
            if (!TryMapClientToSourceScreen(clientPt, out sx, out sy)) return;

            NativeMethods.POINT childPt;
            IntPtr target = NativeMethods.ResolveDeepChildAtScreenPoint(_sourceHwnd, sx, sy, out childPt);
            if (target == IntPtr.Zero) return;

            NativeMethods.PostMessage(target, msg, new IntPtr(wParamFlags), NativeMethods.MakeLParam(childPt.X, childPt.Y));
        }

        private void ForwardWheelEvent(int delta, Point clientPt)
        {
            int sx, sy;
            if (!TryMapClientToSourceScreen(clientPt, out sx, out sy)) return;

            NativeMethods.POINT childPt;
            IntPtr target = NativeMethods.ResolveDeepChildAtScreenPoint(_sourceHwnd, sx, sy, out childPt);
            if (target == IntPtr.Zero) return;

            // WM_MOUSEWHEEL expects screen coordinates in lParam and delta in high word of wParam
            IntPtr wParam = new IntPtr((delta << 16));
            IntPtr lParam = NativeMethods.MakeLParam(sx, sy);
            NativeMethods.PostMessage(target, NativeMethods.WM_MOUSEWHEEL, wParam, lParam);
        }

        // --- Context Menu ---

        private ContextMenuStrip BuildContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            _miForwardToggle = new ToolStripMenuItem("后台交互转发（保持原窗口分开）", UiTheme.CreateMenuIcon("livepin", UiTheme.AccentTealHover), (s, e) =>
            {
                SetMode(_mode == LivePinMode.ThumbnailForward ? LivePinMode.ThumbnailView : LivePinMode.ThumbnailForward);
            }) { ShortcutKeyDisplayString = "I" };

            _miReparentToggle = new ToolStripMenuItem("真交互模式（可完整点击/打字）", UiTheme.CreateMenuIcon("capture", UiTheme.AccentVioletHover), (s, e) =>
            {
                SetMode(_mode == LivePinMode.ReparentInteractive ? LivePinMode.ThumbnailView : LivePinMode.ReparentInteractive);
            }) { ShortcutKeyDisplayString = "E" };

            menu.Items.Add(_miForwardToggle);
            menu.Items.Add(_miReparentToggle);
            menu.Items.Add(new ToolStripSeparator());

            menu.Items.Add(new ToolStripMenuItem("定格为静态贴图（可识字/翻译）", UiTheme.CreateMenuIcon("pin", UiTheme.AccentBlueHover), (s, e) => FreezeToStaticPin()) { ShortcutKeyDisplayString = "F" });
            menu.Items.Add(new ToolStripMenuItem("激活并定位原窗口", UiTheme.CreateMenuIcon("capture", UiTheme.TextSecondary), (s, e) => ActivateSourceWindow()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("恢复原始尺寸 (100%)", null, (s, e) => SetScale(1.0, PointToClient(Cursor.Position))) { ShortcutKeyDisplayString = "0" });

            ToolStripMenuItem topItem = new ToolStripMenuItem("窗口置顶") { Checked = true, CheckOnClick = true };
            topItem.CheckedChanged += (s, e) => { _isTopMost = topItem.Checked; TopMost = _isTopMost; };
            menu.Items.Add(topItem);

            ToolStripMenuItem opacityMenu = new ToolStripMenuItem("透明度");
            int[] levels = { 100, 85, 70, 50, 30 };
            foreach (int pct in levels)
            {
                int p = pct;
                opacityMenu.DropDownItems.Add(p + "%", null, (s, e) => { Opacity = p / 100.0; });
            }
            menu.Items.Add(opacityMenu);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("关闭活体贴图", UiTheme.CreateMenuIcon("cancel", Color.FromArgb(248, 113, 113)), (s, e) => Close()) { ShortcutKeyDisplayString = "Esc" });

            menu.Opening += (s, e) =>
            {
                _miForwardToggle.Checked = (_mode == LivePinMode.ThumbnailForward);
                _miReparentToggle.Checked = (_mode == LivePinMode.ReparentInteractive);
            };
            return menu;
        }

        private void ActivateSourceWindow()
        {
            if (_mode == LivePinMode.ReparentInteractive) SetMode(LivePinMode.ThumbnailView);
            if (_sourceHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_sourceHwnd)) return;
            if (NativeMethods.IsIconic(_sourceHwnd)) NativeMethods.ShowWindow(_sourceHwnd, NativeMethods.SW_RESTORE);
            NativeMethods.SetForegroundWindow(_sourceHwnd);
        }

        private void FreezeToStaticPin()
        {
            if (_onFreezeToPinCallback == null) return;
            try
            {
                int topOff = TopContentOffset;
                Rectangle grabRect = new Rectangle(Left + 2, Top + topOff, Math.Max(4, Width - 4), Math.Max(4, Height - topOff - 2));
                Bitmap snap = NativeMethods.CaptureRegion(grabRect);
                _onFreezeToPinCallback(snap, new Point(Left + 18, Top + 18));
            }
            catch { }
        }

        // --- Drag & Input Handlers ---

        private void AttachBarDrag(Control ctrl)
        {
            bool barDrag = false;
            Point startMouse = Point.Empty;
            Point startWin = Point.Empty;

            ctrl.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    barDrag = true;
                    startMouse = Cursor.Position;
                    startWin = Location;
                }
            };
            ctrl.MouseMove += (s, e) =>
            {
                if (barDrag)
                {
                    Point cur = Cursor.Position;
                    Location = new Point(startWin.X + (cur.X - startMouse.X), startWin.Y + (cur.Y - startMouse.Y));
                }
            };
            ctrl.MouseUp += (s, e) => { barDrag = false; };
        }

        private void OnMouseDownHandler(object sender, MouseEventArgs e)
        {
            if (_mode == LivePinMode.ThumbnailForward)
            {
                if (e.Button == MouseButtons.Left)
                {
                    ForwardMouseEvent(NativeMethods.WM_LBUTTONDOWN, NativeMethods.MK_LBUTTON, e.Location);
                    return;
                }
                return;
            }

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
            if (_mode == LivePinMode.ThumbnailForward)
            {
                int flags = (e.Button == MouseButtons.Left) ? NativeMethods.MK_LBUTTON : 0;
                ForwardMouseEvent(NativeMethods.WM_MOUSEMOVE, flags, e.Location);
                return;
            }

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
            if (_mode == LivePinMode.ThumbnailForward)
            {
                if (e.Button == MouseButtons.Left)
                {
                    ForwardMouseEvent(NativeMethods.WM_LBUTTONUP, 0, e.Location);
                }
                return;
            }

            if (_dragging)
            {
                _dragging = false;
                Cursor = Cursors.Default;
            }
        }

        private void OnMouseDoubleClickHandler(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _mode == LivePinMode.ThumbnailView)
            {
                Close();
            }
        }

        private void OnMouseWheelHandler(object sender, MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) == Keys.Control)
            {
                double delta = e.Delta > 0 ? 0.08 : -0.08;
                Opacity = Math.Max(0.20, Math.Min(1.0, Opacity + delta));
                return;
            }

            if (_mode == LivePinMode.ThumbnailForward && (ModifierKeys & Keys.Shift) == 0)
            {
                ForwardWheelEvent(e.Delta, e.Location);
                return;
            }

            if (_mode == LivePinMode.ReparentInteractive) return;

            double factor = e.Delta > 0 ? 1.1 : (1.0 / 1.1);
            double nextScale = Math.Max(0.25, Math.Min(3.0, _scale * factor));
            SetScale(nextScale, e.Location);
        }

        private void SetScale(double newScale, Point anchorClient)
        {
            if (_mode == LivePinMode.ReparentInteractive) return;
            double oldScale = _scale;
            _scale = newScale;

            int topOff = TopContentOffset;
            int newW = Math.Max(120, (int)Math.Round(_sourceCropRect.Width * _scale)) + 4;
            int newH = Math.Max(48, (int)Math.Round(_sourceCropRect.Height * _scale)) + topOff + 2;

            double ratio = newScale / oldScale;
            int dx = (int)Math.Round(anchorClient.X * (1.0 - ratio));
            int dy = (int)Math.Round(anchorClient.Y * (1.0 - ratio));

            SetBounds(Left + dx, Top + dy, newW, newH);
            UpdateThumbnailRect();
            Invalidate();
        }

        private void OnKeyDownHandler(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (_mode != LivePinMode.ThumbnailView)
                {
                    SetMode(LivePinMode.ThumbnailView);
                }
                else
                {
                    Close();
                }
                return;
            }

            if (_mode == LivePinMode.ThumbnailForward)
            {
                if (e.Control && e.KeyCode == Keys.I) { SetMode(LivePinMode.ThumbnailView); return; }
                NativeMethods.PostMessage(_sourceHwnd, NativeMethods.WM_KEYDOWN, new IntPtr((int)e.KeyCode), IntPtr.Zero);
                return;
            }

            if (e.KeyCode == Keys.I && !e.Control && !e.Alt)
            {
                SetMode(LivePinMode.ThumbnailForward);
            }
            else if (e.KeyCode == Keys.E && !e.Control && !e.Alt)
            {
                SetMode(_mode == LivePinMode.ReparentInteractive ? LivePinMode.ThumbnailView : LivePinMode.ReparentInteractive);
            }
            else if (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0)
            {
                SetScale(1.0, new Point(Width / 2, Height / 2));
            }
            else if (e.KeyCode == Keys.F && !e.Control && !e.Alt)
            {
                FreezeToStaticPin();
            }
        }

        private void OnKeyPressHandler(object sender, KeyPressEventArgs e)
        {
            if (_mode == LivePinMode.ThumbnailForward && e.KeyChar >= 32)
            {
                NativeMethods.PostMessage(_sourceHwnd, NativeMethods.WM_CHAR, new IntPtr(e.KeyChar), IntPtr.Zero);
            }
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

            bool active = _isMouseOver || _dragging || _mode != LivePinMode.ThumbnailView;
            Color accent = _mode == LivePinMode.ReparentInteractive
                ? UiTheme.AccentVioletHover
                : UiTheme.AccentTealHover;
            Color restBorder = UiTheme.IsDark ? Color.FromArgb(75, 16, 185, 129) : Color.FromArgb(85, 13, 148, 136);
            Color borderCol = _sourceClosed ? UiTheme.AccentDanger : (active ? accent : restBorder);

            using (Pen bp = new Pen(borderCol, active ? 1.6f : 1.1f))
            {
                g.DrawRectangle(bp, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _watchTimer.Stop();
                _watchTimer.Dispose();
                RestoreReparentedWindow();
                UnregisterThumbnail();
            }
            base.Dispose(disposing);
        }
    }
}
