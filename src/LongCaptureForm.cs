using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LitePin
{
    /// <summary>
    /// Transparent, click-through outer border drawn strictly outside the capture rectangle
    /// so user sees the active scrolling zone while the border never pollutes captured pixels.
    /// </summary>
    internal sealed class CaptureFrameBorderForm : Form
    {
        private const int BorderThickness = 3;
        private const int OuterGap = 2;
        private Color _borderColor = Color.FromArgb(16, 185, 129);

        public CaptureFrameBorderForm(Rectangle captureScreenRect)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            DoubleBuffered = true;

            int expand = BorderThickness + OuterGap;
            Bounds = new Rectangle(
                captureScreenRect.X - expand,
                captureScreenRect.Y - expand,
                captureScreenRect.Width + expand * 2,
                captureScreenRect.Height + expand * 2);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_LAYERED
                            | NativeMethods.WS_EX_TRANSPARENT
                            | NativeMethods.WS_EX_TOOLWINDOW
                            | NativeMethods.WS_EX_TOPMOST
                            | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_NCHITTEST)
            {
                m.Result = new IntPtr(NativeMethods.HTTRANSPARENT);
                return;
            }
            base.WndProc(ref m);
        }

        public void SetBorderColor(Color c)
        {
            if (_borderColor != c)
            {
                _borderColor = c;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (Pen pen = new Pen(_borderColor, BorderThickness))
            {
                pen.Alignment = PenAlignment.Inset;
                e.Graphics.DrawRectangle(pen, 0, 0, Width, Height);
            }
        }
    }

    /// <summary>
    /// Floating PixPin-style scrolling screenshot session HUD + live mini preview + auto/manual scrolling.
    /// </summary>
    internal sealed class LongCaptureForm : Form
    {
        private readonly Rectangle _captureRect;
        private readonly AppConfig _config;
        private readonly Action<Bitmap, Point> _onPinCallback;
        private readonly Action<Bitmap, Point> _onOcrCallback;
        private readonly Action<Bitmap, Point> _onTranslateCallback;
        private readonly Action _onSessionClosed;

        private readonly CaptureFrameBorderForm _borderForm;
        private readonly ScrollStitcher _stitcher;
        private readonly Timer _captureTimer;
        private readonly Timer _autoScrollTimer;
        private readonly Timer _keyWatchTimer;

        private Bitmap _previewBitmap;
        private bool _autoScrolling;
        private int _autoNoChangeStreak;
        private bool _isFinishing;
        private string _statusMessage = "请滚动鼠标滚轮，或点击「自动滚动」";
        private Color _statusDotColor = Color.FromArgb(16, 185, 129);
        private DateTime _lastAutoWheelAt = DateTime.MinValue;
        private Point _expectedAutoCursor;
        private bool _escWasDown;

        // UI Controls
        private float _dpiScale = 1.0f;
        private PictureBox _previewBox;
        private Label _sizeLabel;
        private Label _statusLabel;
        private ModernButton _btnAutoScroll;
        private ModernButton _btnCopy;
        private ModernButton _btnPin;
        private ModernButton _btnOcr;
        private ModernButton _btnTranslate;
        private ModernButton _btnSave;
        private ModernButton _btnCancel;

        public LongCaptureForm(
            Rectangle captureScreenRect,
            AppConfig config,
            Action<Bitmap, Point> onPinCallback,
            Action<Bitmap, Point> onOcrCallback,
            Action<Bitmap, Point> onTranslateCallback,
            Action onSessionClosed)
        {
            _captureRect = captureScreenRect;
            _config = config;
            _onPinCallback = onPinCallback;
            _onOcrCallback = onOcrCallback;
            _onTranslateCallback = onTranslateCallback;
            _onSessionClosed = onSessionClosed;

            _stitcher = new ScrollStitcher();
            _borderForm = new CaptureFrameBorderForm(_captureRect);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = UiTheme.BgBase;
            ForeColor = UiTheme.TextPrimary;
            DoubleBuffered = true;
            UiTheme.ApplyModernChrome(this);

            using (Graphics g = CreateGraphics())
            {
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);
            }

            BuildUi();
            PositionOutsideCaptureRect();

            // Capture initial frame right away
            CaptureTick();

            _captureTimer = new Timer { Interval = 75 };
            _captureTimer.Tick += (s, e) => CaptureTick();
            _captureTimer.Start();

            _autoScrollTimer = new Timer { Interval = _config.AutoScrollIntervalMs };
            _autoScrollTimer.Tick += (s, e) => AutoScrollTick();

            _keyWatchTimer = new Timer { Interval = 45 };
            _keyWatchTimer.Tick += (s, e) => CheckGlobalEscapeOrInterrupt();
            _keyWatchTimer.Start();

            Shown += (s, e) => _borderForm.Show();
            FormClosed += OnSessionFormClosed;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST;
                return cp;
            }
        }

        private int S(int px) { return (int)Math.Round(px * _dpiScale); }

        private void BuildUi()
        {
            int panelW = S(254);
            int panelH = S(496);
            Size = new Size(panelW, panelH);

            int pad = S(14);
            int innerW = panelW - pad * 2;

            Label title = new Label
            {
                Text = "滚动长截屏",
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
                ForeColor = UiTheme.TextPrimary,
                Location = new Point(pad, S(12)),
                Size = new Size(innerW - S(20), S(22)),
                Cursor = Cursors.SizeAll
            };
            AttachDragHandler(title);
            Controls.Add(title);

            _sizeLabel = new Label
            {
                Text = string.Format("{0} × {1} px · 1 帧", _captureRect.Width, _captureRect.Height),
                Font = new Font("Consolas", 8.5f, FontStyle.Regular),
                ForeColor = UiTheme.TextSecondary,
                Location = new Point(pad, S(36)),
                Size = new Size(innerW, S(18))
            };
            AttachDragHandler(_sizeLabel);
            Controls.Add(_sizeLabel);

            _previewBox = new PictureBox
            {
                Location = new Point(pad, S(60)),
                Size = new Size(innerW, S(240)),
                BackColor = UiTheme.BgInput,
                SizeMode = PictureBoxSizeMode.CenterImage,
                BorderStyle = BorderStyle.None
            };
            Controls.Add(_previewBox);

            _statusLabel = new Label
            {
                Text = _statusMessage,
                Font = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular),
                ForeColor = UiTheme.AccentTealHover,
                Location = new Point(pad, S(308)),
                Size = new Size(innerW, S(32))
            };
            Controls.Add(_statusLabel);

            int y = S(346);
            _btnAutoScroll = MakeButton("自动滚动", new Rectangle(pad, y, innerW, S(32)), ButtonVariant.Success, "long");
            _btnAutoScroll.Click += (s, e) => ToggleAutoScroll();
            Controls.Add(_btnAutoScroll);
            y += S(39);

            int gap = S(7);
            int halfW = (innerW - gap) / 2;
            int btnH = S(30);

            _btnCopy = MakeButton("复制", new Rectangle(pad, y, halfW, btnH), ButtonVariant.Primary, "copy");
            _btnCopy.Click += (s, e) => FinishCopy();
            Controls.Add(_btnCopy);

            _btnPin = MakeButton("贴图", new Rectangle(pad + halfW + gap, y, halfW, btnH), ButtonVariant.Secondary, "pin");
            _btnPin.Click += (s, e) => FinishPin();
            Controls.Add(_btnPin);
            y += S(36);

            _btnSave = MakeButton("保存", new Rectangle(pad, y, halfW, btnH), ButtonVariant.Secondary, "save");
            _btnSave.Click += (s, e) => FinishSave();
            Controls.Add(_btnSave);

            _btnOcr = MakeButton("划词识字", new Rectangle(pad + halfW + gap, y, halfW, btnH), ButtonVariant.Secondary, "ocr");
            _btnOcr.Click += (s, e) => FinishOcr();
            Controls.Add(_btnOcr);
            y += S(36);

            _btnTranslate = MakeButton("翻译长图", new Rectangle(pad, y, halfW, btnH), ButtonVariant.Violet, "translate");
            _btnTranslate.Click += (s, e) => FinishTranslate();
            Controls.Add(_btnTranslate);

            _btnCancel = MakeButton("取消", new Rectangle(pad + halfW + gap, y, halfW, btnH), ButtonVariant.Danger, "cancel");
            _btnCancel.Click += (s, e) => Close();
            Controls.Add(_btnCancel);

            AttachDragHandler(this);
        }

        private static ModernButton MakeButton(string text, Rectangle bounds, ButtonVariant variant, string iconId)
        {
            return new ModernButton
            {
                Text = text,
                Bounds = bounds,
                Variant = variant,
                IconId = iconId,
                CornerRadius = 7
            };
        }

        private void AttachDragHandler(Control ctrl)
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

        private void PositionOutsideCaptureRect()
        {
            Screen scr = Screen.FromPoint(new Point(_captureRect.X + _captureRect.Width / 2, _captureRect.Y + _captureRect.Height / 2));
            Rectangle wa = scr.WorkingArea;

            const int margin = 12;
            int x, y;

            // Prefer right of capture region
            if (_captureRect.Right + margin + Width <= wa.Right)
            {
                x = _captureRect.Right + margin;
                y = Math.Max(wa.Top + 6, Math.Min(_captureRect.Top, wa.Bottom - Height - 6));
            }
            // Else left of capture region
            else if (_captureRect.Left - margin - Width >= wa.Left)
            {
                x = _captureRect.Left - margin - Width;
                y = Math.Max(wa.Top + 6, Math.Min(_captureRect.Top, wa.Bottom - Height - 6));
            }
            // Else top-right corner of working area
            else
            {
                x = wa.Right - Width - 10;
                y = wa.Top + 10;
            }

            Location = new Point(x, y);
        }

        private void CaptureTick()
        {
            if (_isFinishing || IsDisposed) return;

            try
            {
                using (Bitmap frame = NativeMethods.CaptureRegion(_captureRect))
                {
                    StitchResult res = _stitcher.AddFrame(frame);
                    HandleStitchResult(res);
                }
            }
            catch
            {
                // Ignore transient desktop capture errors (e.g. UAC prompt)
            }
        }

        private void HandleStitchResult(StitchResult res)
        {
            switch (res.Status)
            {
                case StitchStatus.Initialized:
                    RefreshPreview();
                    UpdateInfo("就绪：滚动目标窗口内容，或点「自动滚动」", Color.FromArgb(16, 185, 129));
                    break;

                case StitchStatus.Appended:
                    _autoNoChangeStreak = 0;
                    RefreshPreview();
                    string stickyNote = (res.StickyTop > 0 || res.StickyBottom > 0) ? " · 已过滤固定栏" : "";
                    UpdateInfo(string.Format("已拼接 +{0}px{1}", res.DeltaY, stickyNote), Color.FromArgb(16, 185, 129));
                    _borderForm.SetBorderColor(Color.FromArgb(16, 185, 129));
                    break;

                case StitchStatus.NoChange:
                    if (_autoScrolling && (DateTime.UtcNow - _lastAutoWheelAt).TotalMilliseconds > 120)
                    {
                        _autoNoChangeStreak++;
                        if (_autoNoChangeStreak >= 6)
                        {
                            StopAutoScroll("已滚动到底部，自动滚动已停止", Color.FromArgb(56, 189, 248));
                        }
                    }
                    break;

                case StitchStatus.ScrolledUpIgnored:
                    UpdateInfo("检测到向上滚动（已忽略，请向下滚动）", Color.FromArgb(148, 163, 184));
                    break;

                case StitchStatus.TooFastOrNoMatch:
                    UpdateInfo("滚动过快或内容变化过大，请稍微回滚一点", Color.FromArgb(245, 158, 11));
                    _borderForm.SetBorderColor(Color.FromArgb(245, 158, 11));
                    break;

                case StitchStatus.MaxHeightReached:
                    StopAutoScroll("已达最大高度限制 (" + ScrollStitcher.MaxTotalHeight + "px)", Color.FromArgb(245, 158, 11));
                    break;
            }

            _sizeLabel.Text = string.Format("{0} × {1} px · {2} 帧", _stitcher.Width, _stitcher.TotalHeight, _stitcher.FrameCount);
        }

        private void RefreshPreview()
        {
            Bitmap next = _stitcher.RenderPreview(_previewBox.Width - 4, _previewBox.Height - 4);
            if (next == null) return;
            Bitmap old = _previewBitmap;
            _previewBitmap = next;
            _previewBox.Image = _previewBitmap;
            if (old != null) old.Dispose();
        }

        private void UpdateInfo(string msg, Color color)
        {
            _statusMessage = msg;
            _statusDotColor = color;
            _statusLabel.Text = msg;
            _statusLabel.ForeColor = color;
        }

        private void ToggleAutoScroll()
        {
            if (_autoScrolling)
            {
                StopAutoScroll("自动滚动已暂停（可继续手动滚动）", Color.FromArgb(148, 163, 184));
                return;
            }

            // Place cursor inside capture area so wheel events go directly to target window
            int cx = _captureRect.Left + _captureRect.Width / 2;
            int cy = _captureRect.Top + _captureRect.Height / 2;
            NativeMethods.SetCursorPos(cx, cy);
            _expectedAutoCursor = new Point(cx, cy);

            _autoScrolling = true;
            _autoNoChangeStreak = 0;
            _btnAutoScroll.Text = "暂停自动滚动 (移动鼠标即停)";
            _btnAutoScroll.Variant = ButtonVariant.Danger;
            UpdateInfo("自动滚动中… 移动鼠标或按 Esc 可随时停止", Color.FromArgb(56, 189, 248));
            _autoScrollTimer.Start();
        }

        private void AutoScrollTick()
        {
            if (!_autoScrolling || _isFinishing) return;

            NativeMethods.POINT cur;
            if (NativeMethods.GetCursorPos(out cur))
            {
                // If user moved the mouse manually > 25px, immediately yield control!
                if (Math.Abs(cur.X - _expectedAutoCursor.X) > 25 || Math.Abs(cur.Y - _expectedAutoCursor.Y) > 25)
                {
                    StopAutoScroll("检测到鼠标移动，已暂停自动滚动", Color.FromArgb(148, 163, 184));
                    return;
                }
            }

            _lastAutoWheelAt = DateTime.UtcNow;
            NativeMethods.SendMouseWheel(_config.AutoScrollStepDelta);
        }

        private void StopAutoScroll(string reason, Color color)
        {
            _autoScrolling = false;
            _autoScrollTimer.Stop();
            _btnAutoScroll.Text = "自动滚动";
            _btnAutoScroll.Variant = ButtonVariant.Success;
            UpdateInfo(reason, color);
        }

        private void CheckGlobalEscapeOrInterrupt()
        {
            if (_isFinishing) return;
            bool escDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0;
            if (escDown && !_escWasDown)
            {
                if (_autoScrolling)
                {
                    StopAutoScroll("已停止自动滚动（再次按 Esc 取消长截屏）", Color.FromArgb(148, 163, 184));
                }
                else
                {
                    Close();
                }
            }
            _escWasDown = escDown;
        }

        private void FinishCopy()
        {
            _isFinishing = true;
            StopAllTimers();
            using (Bitmap finalImg = _stitcher.BuildFinalBitmap())
            {
                if (finalImg != null)
                {
                    try { Clipboard.SetImage(finalImg); } catch { }
                }
            }
            Close();
        }

        private void FinishPin()
        {
            _isFinishing = true;
            StopAllTimers();
            Bitmap finalImg = _stitcher.BuildFinalBitmap();
            Close();
            if (finalImg != null && _onPinCallback != null)
            {
                _onPinCallback(finalImg, new Point(_captureRect.Left, _captureRect.Top));
            }
        }

        private void FinishOcr()
        {
            _isFinishing = true;
            StopAllTimers();
            Bitmap finalImg = _stitcher.BuildFinalBitmap();
            Close();
            if (finalImg != null && _onOcrCallback != null)
            {
                _onOcrCallback(finalImg, new Point(_captureRect.Left, _captureRect.Top));
            }
        }

        private void FinishTranslate()
        {
            _isFinishing = true;
            StopAllTimers();
            Bitmap finalImg = _stitcher.BuildFinalBitmap();
            Close();
            if (finalImg != null && _onTranslateCallback != null)
            {
                _onTranslateCallback(finalImg, new Point(_captureRect.Left, _captureRect.Top));
            }
        }

        private void FinishSave()
        {
            _isFinishing = true;
            StopAllTimers();
            _borderForm.Hide();
            TopMost = false;
            using (Bitmap finalImg = _stitcher.BuildFinalBitmap())
            {
                if (finalImg != null)
                {
                    PinWindowForm.SaveBitmapDialog(finalImg, _config);
                }
            }
            Close();
        }

        private void StopAllTimers()
        {
            _autoScrolling = false;
            _captureTimer.Stop();
            _autoScrollTimer.Stop();
            _keyWatchTimer.Stop();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen border = new Pen(UiTheme.BorderSubtle, 1f))
            {
                g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            }
            if (_previewBox != null)
            {
                Rectangle pr = Rectangle.Inflate(_previewBox.Bounds, 1, 1);
                using (Pen pb = new Pen(UiTheme.BorderSubtle, 1f))
                {
                    g.DrawRectangle(pb, pr);
                }
            }
            using (Brush dot = new SolidBrush(_statusDotColor))
            {
                g.FillEllipse(dot, Width - S(24), S(16), S(9), S(9));
            }
        }

        private void OnSessionFormClosed(object sender, FormClosedEventArgs e)
        {
            StopAllTimers();
            if (_borderForm != null && !_borderForm.IsDisposed)
            {
                _borderForm.Close();
                _borderForm.Dispose();
            }
            if (_previewBitmap != null)
            {
                _previewBitmap.Dispose();
                _previewBitmap = null;
            }
            _stitcher.Dispose();
            _captureTimer.Dispose();
            _autoScrollTimer.Dispose();
            _keyWatchTimer.Dispose();

            if (_onSessionClosed != null) _onSessionClosed();
        }
    }
}
