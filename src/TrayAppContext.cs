using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LitePin
{
    /// <summary>
    /// Hidden message-only NativeWindow to receive global WM_HOTKEY events with minimal overhead.
    /// </summary>
    internal sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        public event Action<int> HotkeyPressed;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (HotkeyPressed != null) HotkeyPressed(id);
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }

    /// <summary>
    /// Lightweight tray application context managing global hotkeys, capture sessions,
    /// long-scroll capture sessions, and pinned floating windows.
    /// </summary>
    internal sealed class TrayAppContext : ApplicationContext
    {
        private const int HK_CAPTURE = 1001;
        private const int HK_LONG = 1002;
        private const int HK_PIN = 1003;
        private const int HK_OCR = 1004;
        private const int HK_TRANSLATE = 1005;
        private const int HK_CAPTURE_PIN = 1006;

        private readonly AppConfig _config;
        private readonly HotkeyWindow _hotkeyWindow;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _appIcon;
        private readonly List<PinWindowForm> _pinWindows = new List<PinWindowForm>();
        private readonly List<LivePinWindowForm> _livePinWindows = new List<LivePinWindowForm>();
        private readonly List<OcrResultForm> _ocrWindows = new List<OcrResultForm>();

        private ToolStripMenuItem _menuCapture;
        private ToolStripMenuItem _menuCapturePin;
        private ToolStripMenuItem _menuLivePin;
        private ToolStripMenuItem _menuLong;
        private ToolStripMenuItem _menuOcr;
        private ToolStripMenuItem _menuTranslate;
        private ToolStripMenuItem _menuPin;

        private bool _sessionActive;
        private bool _settingsOpen;
        private LongCaptureForm _activeLongForm;

        public TrayAppContext()
        {
            _config = AppConfig.Load();
            UiTheme.ApplyTheme(_config.Theme);
            _hotkeyWindow = new HotkeyWindow();
            _hotkeyWindow.HotkeyPressed += OnHotkeyPressed;

            _appIcon = CreateCrispTrayIcon();
            ContextMenuStrip trayMenu = BuildTrayMenu();
            UiTheme.StyleContextMenu(trayMenu);
            _trayIcon = new NotifyIcon
            {
                Icon = _appIcon,
                Visible = true,
                ContextMenuStrip = trayMenu
            };
            _trayIcon.DoubleClick += (s, e) => BeginCapture(CaptureMode.Normal);

            ApplyHotkeys(true);
            NativeMethods.TrimMemory();
        }

        private ContextMenuStrip BuildTrayMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            _menuCapture = new ToolStripMenuItem("区域截图", UiTheme.CreateMenuIcon("capture", UiTheme.AccentBlueHover), (s, e) => BeginCapture(CaptureMode.Normal));
            _menuCapturePin = new ToolStripMenuItem("截图并自动贴图", UiTheme.CreateMenuIcon("pin", UiTheme.AccentBlueHover), (s, e) => BeginCapture(CaptureMode.DirectPin));
            _menuLivePin = new ToolStripMenuItem("活体贴图 (实时窗口)", UiTheme.CreateMenuIcon("livepin", UiTheme.AccentTealHover), (s, e) => BeginCapture(CaptureMode.DirectLivePin));
            _menuLong = new ToolStripMenuItem("滚动长截屏", UiTheme.CreateMenuIcon("long", UiTheme.AccentTealHover), (s, e) => BeginCapture(CaptureMode.DirectLong));
            _menuOcr = new ToolStripMenuItem("文字识别 (OCR)", UiTheme.CreateMenuIcon("ocr", UiTheme.AccentBlueHover), (s, e) => BeginCapture(CaptureMode.DirectOcr));
            _menuTranslate = new ToolStripMenuItem("一键图片翻译", UiTheme.CreateMenuIcon("translate", UiTheme.AccentVioletHover), (s, e) => BeginCapture(CaptureMode.DirectTranslate));

            _menuPin = new ToolStripMenuItem("剪贴板贴图", UiTheme.CreateMenuIcon("clipboard", UiTheme.TextPrimary), (s, e) => PinFromClipboard());
            ToolStripMenuItem menuClipOcr = new ToolStripMenuItem("识别剪贴板文字", UiTheme.CreateMenuIcon("ocr", UiTheme.TextSecondary), (s, e) => OcrFromClipboard(false));
            ToolStripMenuItem menuClipTrans = new ToolStripMenuItem("翻译剪贴板图片", UiTheme.CreateMenuIcon("translate", UiTheme.TextSecondary), (s, e) => OcrFromClipboard(true));

            menu.Items.Add(_menuCapture);
            menu.Items.Add(_menuCapturePin);
            menu.Items.Add(_menuLivePin);
            menu.Items.Add(_menuLong);
            menu.Items.Add(_menuOcr);
            menu.Items.Add(_menuTranslate);
            menu.Items.Add(new ToolStripSeparator());

            menu.Items.Add(_menuPin);
            menu.Items.Add(menuClipOcr);
            menu.Items.Add(menuClipTrans);
            menu.Items.Add(new ToolStripSeparator());

            menu.Items.Add(new ToolStripMenuItem("偏好设置...", UiTheme.CreateMenuIcon("settings", UiTheme.TextPrimary), (s, e) => OpenSettings(SettingsTab.General)));
            menu.Items.Add(new ToolStripMenuItem("自定义快捷键...", UiTheme.CreateMenuIcon("keyboard", UiTheme.TextSecondary), (s, e) => OpenSettings(SettingsTab.Hotkeys)));
            menu.Items.Add(new ToolStripMenuItem("翻译引擎 (Gemini / Google)...", UiTheme.CreateMenuIcon("translate", UiTheme.AccentVioletHover), (s, e) => OpenSettings(SettingsTab.Translate)));
            menu.Items.Add(new ToolStripMenuItem("关闭所有贴图", UiTheme.CreateMenuIcon("cancel", UiTheme.TextSecondary), (s, e) => CloseAllPins()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("退出 LitePin", UiTheme.CreateMenuIcon("power", Color.FromArgb(248, 113, 113)), (s, e) => ExitApp()));

            return menu;
        }

        private void OpenSettings(SettingsTab tab)
        {
            if (_settingsOpen) return;
            _settingsOpen = true;
            UnregisterAllHotkeys();

            try
            {
                using (SettingsForm dlg = new SettingsForm(_config, tab))
                {
                    if (dlg.ShowDialog() == DialogResult.OK)
                    {
                        UiTheme.ApplyTheme(_config.Theme);
                        RebuildTrayMenu();
                        foreach (PinWindowForm pin in _pinWindows)
                        {
                            if (!pin.IsDisposed)
                            {
                                UiTheme.ApplyModernChrome(pin, smallRadius: true);
                                pin.Invalidate();
                            }
                        }
                        foreach (LivePinWindowForm lp in _livePinWindows)
                        {
                            if (!lp.IsDisposed) lp.RefreshTheme();
                        }
                    }
                }
            }
            finally
            {
                _settingsOpen = false;
                ApplyHotkeys(false);
            }
        }

        private void RebuildTrayMenu()
        {
            ContextMenuStrip oldMenu = _trayIcon.ContextMenuStrip;
            ContextMenuStrip newMenu = BuildTrayMenu();
            UiTheme.StyleContextMenu(newMenu);
            _trayIcon.ContextMenuStrip = newMenu;
            if (oldMenu != null) oldMenu.Dispose();
        }

        private void UnregisterAllHotkeys()
        {
            NativeMethods.UnregisterHotKey(_hotkeyWindow.Handle, HK_CAPTURE);
            NativeMethods.UnregisterHotKey(_hotkeyWindow.Handle, HK_CAPTURE_PIN);
            NativeMethods.UnregisterHotKey(_hotkeyWindow.Handle, HK_LONG);
            NativeMethods.UnregisterHotKey(_hotkeyWindow.Handle, HK_OCR);
            NativeMethods.UnregisterHotKey(_hotkeyWindow.Handle, HK_TRANSLATE);
            NativeMethods.UnregisterHotKey(_hotkeyWindow.Handle, HK_PIN);
        }

        private bool RegisterBinding(int id, HotkeyBinding binding, string label, List<string> failedList)
        {
            if (binding.IsEmpty) return true;
            bool ok = NativeMethods.RegisterHotKey(
                _hotkeyWindow.Handle,
                id,
                binding.Modifiers | NativeMethods.MOD_NOREPEAT,
                (uint)binding.Key);
            if (!ok) failedList.Add(label + " (" + binding.ToString() + ")");
            return ok;
        }

        private void ApplyHotkeys(bool startupBalloon)
        {
            UnregisterAllHotkeys();

            List<string> failed = new List<string>();
            RegisterBinding(HK_CAPTURE, _config.HotkeyCapture, "区域截图", failed);
            RegisterBinding(HK_CAPTURE_PIN, _config.HotkeyCapturePin, "截图并自动贴图", failed);
            RegisterBinding(HK_LONG, _config.HotkeyLong, "长截屏", failed);
            RegisterBinding(HK_OCR, _config.HotkeyOcr, "文字识别", failed);
            RegisterBinding(HK_TRANSLATE, _config.HotkeyTranslate, "图片翻译", failed);
            RegisterBinding(HK_PIN, _config.HotkeyPin, "剪贴板贴图", failed);

            _menuCapture.ShortcutKeyDisplayString = _config.HotkeyCapture.ToString();
            _menuCapturePin.ShortcutKeyDisplayString = _config.HotkeyCapturePin.ToString();
            _menuLong.ShortcutKeyDisplayString = _config.HotkeyLong.ToString();
            _menuOcr.ShortcutKeyDisplayString = _config.HotkeyOcr.ToString();
            _menuTranslate.ShortcutKeyDisplayString = _config.HotkeyTranslate.ToString();
            _menuPin.ShortcutKeyDisplayString = _config.HotkeyPin.ToString();

            string summary = string.Format("截图:{0} 长图:{1} 翻译:{2}",
                _config.HotkeyCapture.ToDisplayString(),
                _config.HotkeyLong.ToDisplayString(),
                _config.HotkeyTranslate.ToDisplayString());
            // NotifyIcon.Text is limited to 63 chars on Windows
            string tip = "LitePin - " + summary;
            _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;

            if (failed.Count > 0)
            {
                _trayIcon.ShowBalloonTip(3200, "LitePin 快捷键冲突",
                    "以下快捷键已被其他程序占用，可在托盘「自定义快捷键」中修改：\n" + string.Join("、", failed.ToArray()),
                    ToolTipIcon.Warning);
            }
            else if (startupBalloon)
            {
                string fullDesc = string.Format("{0} 截图 | {1} 长截屏 | {2} 识字 | {3} 翻译 | {4} 贴图",
                    _config.HotkeyCapture.ToDisplayString(),
                    _config.HotkeyLong.ToDisplayString(),
                    _config.HotkeyOcr.ToDisplayString(),
                    _config.HotkeyTranslate.ToDisplayString(),
                    _config.HotkeyPin.ToDisplayString());
                _trayIcon.ShowBalloonTip(2200, "LitePin 已在后台运行", fullDesc, ToolTipIcon.Info);
            }
        }

        private void OnHotkeyPressed(int id)
        {
            if (_settingsOpen) return;
            if (id == HK_CAPTURE) BeginCapture(CaptureMode.Normal);
            else if (id == HK_CAPTURE_PIN) BeginCapture(CaptureMode.DirectPin);
            else if (id == HK_LONG) BeginCapture(CaptureMode.DirectLong);
            else if (id == HK_OCR) BeginCapture(CaptureMode.DirectOcr);
            else if (id == HK_TRANSLATE) BeginCapture(CaptureMode.DirectTranslate);
            else if (id == HK_PIN) PinFromClipboard();
        }

        private void BeginCapture(CaptureMode mode)
        {
            if (_sessionActive) return;
            _sessionActive = true;

            Rectangle vBounds = SystemInformation.VirtualScreen;
            Bitmap screenBmp = null;

            try
            {
                screenBmp = NativeMethods.CaptureRegion(vBounds);
                CaptureOutcome outcome;
                Rectangle selectedRect;
                Bitmap resultBitmap;

                using (CaptureOverlayForm overlay = new CaptureOverlayForm(screenBmp, vBounds, mode, _config))
                {
                    overlay.ShowDialog();
                    outcome = overlay.Outcome;
                    selectedRect = overlay.SelectedScreenRect;
                    resultBitmap = overlay.ResultBitmap;
                }

                // Release full-screen screenshot memory immediately
                screenBmp.Dispose();
                screenBmp = null;

                if (outcome == CaptureOutcome.PinImage && resultBitmap != null)
                {
                    ShowPinWindow(resultBitmap, new Point(selectedRect.Left, selectedRect.Top), false, false, selectedRect);
                    _sessionActive = false;
                    NativeMethods.TrimMemory();
                }
                else if (outcome == CaptureOutcome.OcrImage && resultBitmap != null)
                {
                    ShowPinWindow(resultBitmap, new Point(selectedRect.Left, selectedRect.Top), true, false);
                    _sessionActive = false;
                    NativeMethods.TrimMemory();
                }
                else if (outcome == CaptureOutcome.TranslateImage && resultBitmap != null)
                {
                    ShowPinWindow(resultBitmap, new Point(selectedRect.Left, selectedRect.Top), false, true);
                    _sessionActive = false;
                    NativeMethods.TrimMemory();
                }
                else if (outcome == CaptureOutcome.LivePinRegion && selectedRect.Width >= 20 && selectedRect.Height >= 20)
                {
                    StartLivePinSession(selectedRect);
                }
                else if (outcome == CaptureOutcome.StartLongCapture && selectedRect.Width >= 40 && selectedRect.Height >= 60)
                {
                    StartLongCaptureSession(selectedRect);
                }
                else
                {
                    if (resultBitmap != null) resultBitmap.Dispose();
                    _sessionActive = false;
                    NativeMethods.TrimMemory();
                }
            }
            catch (Exception ex)
            {
                if (screenBmp != null) screenBmp.Dispose();
                _sessionActive = false;
                _trayIcon.ShowBalloonTip(2500, "LitePin 截图出错", ex.Message, ToolTipIcon.Error);
            }
        }

        private void StartLivePinSession(Rectangle screenRect)
        {
            // Brief delay so CaptureOverlayForm is fully gone from window hit-testing
            Timer defer = new Timer { Interval = 75 };
            defer.Tick += (s, e) =>
            {
                defer.Stop();
                defer.Dispose();
                _sessionActive = false;

                IntPtr hwndSrc = FindSourceWindowUnderRect(screenRect);
                if (hwndSrc == IntPtr.Zero)
                {
                    _trayIcon.ShowBalloonTip(2000, "LitePin 活体贴图", "未检测到目标窗口，请框选具体应用程序窗口内的区域。", ToolTipIcon.Warning);
                    NativeMethods.TrimMemory();
                    return;
                }

                NativeMethods.RECT winRect;
                if (!NativeMethods.GetWindowRect(hwndSrc, out winRect))
                {
                    NativeMethods.TrimMemory();
                    return;
                }

                int cropX = Math.Max(0, screenRect.Left - winRect.Left);
                int cropY = Math.Max(0, screenRect.Top - winRect.Top);
                int cropR = Math.Min(winRect.Right - winRect.Left, screenRect.Right - winRect.Left);
                int cropB = Math.Min(winRect.Bottom - winRect.Top, screenRect.Bottom - winRect.Top);
                int cropW = cropR - cropX;
                int cropH = cropB - cropY;

                if (cropW < 16 || cropH < 16)
                {
                    _trayIcon.ShowBalloonTip(2000, "LitePin 活体贴图", "框选区域超出目标窗口范围，请重试。", ToolTipIcon.Warning);
                    NativeMethods.TrimMemory();
                    return;
                }

                Rectangle cropRect = new Rectangle(cropX, cropY, cropW, cropH);
                LivePinWindowForm livePin = new LivePinWindowForm(
                    hwndSrc,
                    cropRect,
                    new Point(screenRect.Left, screenRect.Top),
                    (snap, loc) => ShowPinWindow(snap, loc, false, false));

                livePin.FormClosed += (ls, le) =>
                {
                    _livePinWindows.Remove(livePin);
                    NativeMethods.TrimMemory();
                };
                _livePinWindows.Add(livePin);
                livePin.Show();
                NativeMethods.TrimMemory();
            };
            defer.Start();
        }

        private static IntPtr FindSourceWindowUnderRect(Rectangle rect)
        {
            Point[] probes = new[]
            {
                new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2),
                new Point(rect.Left + rect.Width / 4, rect.Top + rect.Height / 4),
                new Point(rect.Right - rect.Width / 4, rect.Top + rect.Height / 4),
                new Point(rect.Left + rect.Width / 4, rect.Bottom - rect.Height / 4),
                new Point(rect.Right - rect.Width / 4, rect.Bottom - rect.Height / 4)
            };

            foreach (Point p in probes)
            {
                IntPtr h = NativeMethods.FindTopLevelWindowAtPoint(p.X, p.Y);
                if (h != IntPtr.Zero && NativeMethods.IsWindow(h)) return h;
            }
            return IntPtr.Zero;
        }

        private void StartLongCaptureSession(Rectangle screenRect)
        {
            // Small delay so the capture overlay has completely vanished from DWM before frame 0 is grabbed
            Timer defer = new Timer { Interval = 90 };
            defer.Tick += (s, e) =>
            {
                defer.Stop();
                defer.Dispose();

                _activeLongForm = new LongCaptureForm(
                    screenRect,
                    _config,
                    (bmp, loc) => ShowPinWindow(bmp, loc, false, false),
                    (bmp, loc) => ShowPinWindow(bmp, loc, true, false),
                    (bmp, loc) => ShowPinWindow(bmp, loc, false, true),
                    () =>
                    {
                        _activeLongForm = null;
                        _sessionActive = false;
                        NativeMethods.TrimMemory();
                    });
                _activeLongForm.Show();
            };
            defer.Start();
        }

        private void PinFromClipboard()
        {
            try
            {
                if (!Clipboard.ContainsImage())
                {
                    _trayIcon.ShowBalloonTip(1500, "LitePin 贴图", "剪贴板中没有图片。", ToolTipIcon.Info);
                    return;
                }
                using (Image img = Clipboard.GetImage())
                {
                    if (img == null) return;
                    Bitmap copy = new Bitmap(img);
                    Point loc = Cursor.Position;
                    ShowPinWindow(copy, new Point(loc.X - Math.Min(copy.Width / 2, 200), loc.Y - Math.Min(copy.Height / 2, 150)), false, false);
                }
            }
            catch { }
        }

        private void OcrFromClipboard(bool autoTranslate)
        {
            try
            {
                if (!Clipboard.ContainsImage())
                {
                    _trayIcon.ShowBalloonTip(1500, autoTranslate ? "LitePin 图片翻译" : "LitePin 文字识别", "剪贴板中没有图片。", ToolTipIcon.Info);
                    return;
                }
                using (Image img = Clipboard.GetImage())
                {
                    if (img == null) return;
                    Bitmap copy = new Bitmap(img);
                    Point loc = Cursor.Position;
                    ShowPinWindow(copy, new Point(loc.X - Math.Min(copy.Width / 2, 200), loc.Y - Math.Min(copy.Height / 2, 150)), !autoTranslate, autoTranslate);
                }
            }
            catch { }
        }

        private void ShowPinWindow(Bitmap image, Point location, bool highlightTextInitially, bool autoTranslateInitially)
        {
            ShowPinWindow(image, location, highlightTextInitially, autoTranslateInitially, null);
        }

        private void ShowPinWindow(Bitmap image, Point location, bool highlightTextInitially, bool autoTranslateInitially, Rectangle? liveSourceScreenRect)
        {
            Action<PinWindowForm, LivePinMode> onConvert = null;
            if (liveSourceScreenRect.HasValue)
            {
                Rectangle sourceRect = liveSourceScreenRect.Value;
                onConvert = (pinForm, mode) => ConvertPinToLivePin(pinForm, sourceRect, mode);
            }
            PinWindowForm pin = new PinWindowForm(image, location, _config, (bmp, loc) => ShowOcrWindow(bmp, loc), highlightTextInitially, autoTranslateInitially, onConvert);
            pin.FormClosed += (s, e) =>
            {
                _pinWindows.Remove(pin);
                NativeMethods.TrimMemory();
            };
            _pinWindows.Add(pin);
            pin.Show();
        }

        /// <summary>
        /// Converts a static screenshot pin into a live pin (DWM mirror / input forwarding / reparent interactive).
        /// Keeps the static pin intact when no valid source window can be located.
        /// </summary>
        private void ConvertPinToLivePin(PinWindowForm pin, Rectangle screenRect, LivePinMode mode)
        {
            if (pin == null || pin.IsDisposed) return;
            // Hide the pin first so window probing finds the app window underneath it,
            // not the pin itself (own-process windows are ignored by FindTopLevelWindowAtPoint).
            pin.Visible = false;
            Timer defer = new Timer { Interval = 75 };
            defer.Tick += (s, e) =>
            {
                defer.Stop();
                defer.Dispose();
                if (pin.IsDisposed) return;

                IntPtr hwndSrc = FindSourceWindowUnderRect(screenRect);
                if (hwndSrc == IntPtr.Zero)
                {
                    pin.Visible = true;
                    _trayIcon.ShowBalloonTip(2000, "LitePin 活体贴图", "未检测到目标窗口，无法转为活体贴图。", ToolTipIcon.Warning);
                    return;
                }

                NativeMethods.RECT winRect;
                if (!NativeMethods.GetWindowRect(hwndSrc, out winRect))
                {
                    pin.Visible = true;
                    _trayIcon.ShowBalloonTip(2000, "LitePin 活体贴图", "无法获取目标窗口位置。", ToolTipIcon.Warning);
                    return;
                }

                int cropX = Math.Max(0, screenRect.Left - winRect.Left);
                int cropY = Math.Max(0, screenRect.Top - winRect.Top);
                int cropR = Math.Min(winRect.Right - winRect.Left, screenRect.Right - winRect.Left);
                int cropB = Math.Min(winRect.Bottom - winRect.Top, screenRect.Bottom - winRect.Top);
                int cropW = cropR - cropX;
                int cropH = cropB - cropY;
                if (cropW < 16 || cropH < 16)
                {
                    pin.Visible = true;
                    _trayIcon.ShowBalloonTip(2000, "LitePin 活体贴图", "框选区域超出目标窗口范围，无法转为活体贴图。", ToolTipIcon.Warning);
                    return;
                }

                Rectangle cropRect = new Rectangle(cropX, cropY, cropW, cropH);
                Point location = pin.Location;
                pin.Close();

                LivePinWindowForm livePin = new LivePinWindowForm(
                    hwndSrc,
                    cropRect,
                    location,
                    (snap, loc) => ShowPinWindow(snap, loc, false, false));
                livePin.FormClosed += (ls, le) =>
                {
                    _livePinWindows.Remove(livePin);
                    NativeMethods.TrimMemory();
                };
                _livePinWindows.Add(livePin);
                livePin.Show();
                if (mode != LivePinMode.ThumbnailView) livePin.SetMode(mode);
                NativeMethods.TrimMemory();
            };
            defer.Start();
        }

        private void ShowOcrWindow(Bitmap image, Point location)
        {
            OcrResultForm ocr = new OcrResultForm(image, location, _config);
            ocr.FormClosed += (s, e) =>
            {
                _ocrWindows.Remove(ocr);
                NativeMethods.TrimMemory();
            };
            _ocrWindows.Add(ocr);
            ocr.Show();
        }

        private void CloseAllPins()
        {
            PinWindowForm[] copy = _pinWindows.ToArray();
            for (int i = 0; i < copy.Length; i++)
            {
                if (!copy[i].IsDisposed) copy[i].Close();
            }
            _pinWindows.Clear();

            LivePinWindowForm[] liveCopy = _livePinWindows.ToArray();
            for (int i = 0; i < liveCopy.Length; i++)
            {
                if (!liveCopy[i].IsDisposed) liveCopy[i].Close();
            }
            _livePinWindows.Clear();
            NativeMethods.TrimMemory();
        }

        private static Icon CreateCrispTrayIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                // Rounded teal-blue badge
                using (GraphicsPath bg = CaptureOverlayForm.RoundedRect(new Rectangle(2, 2, 28, 28), 7))
                using (LinearGradientBrush br = new LinearGradientBrush(
                    new Rectangle(2, 2, 28, 28),
                    Color.FromArgb(14, 165, 233),
                    Color.FromArgb(16, 185, 129),
                    45f))
                {
                    g.FillPath(br, bg);
                }

                // Minimal viewfinder + scroll arrow glyph
                using (Pen p = new Pen(Color.White, 2.2f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    // Top-left & bottom-right corners
                    g.DrawLines(p, new[] { new Point(8, 13), new Point(8, 8), new Point(13, 8) });
                    g.DrawLines(p, new[] { new Point(24, 19), new Point(24, 24), new Point(19, 24) });
                    // Downward scroll indicator in center
                    g.DrawLine(p, 16, 10, 16, 21);
                    g.DrawLines(p, new[] { new Point(12, 17), new Point(16, 21), new Point(20, 17) });
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }

        private void ExitApp()
        {
            if (_activeLongForm != null && !_activeLongForm.IsDisposed)
            {
                _activeLongForm.Close();
            }
            CloseAllPins();
            LivePinWindowForm.RestoreAllReparentedWindows();
            RapidOcrClient.Shutdown();
            OcrResultForm[] ocrCopy = _ocrWindows.ToArray();
            for (int i = 0; i < ocrCopy.Length; i++)
            {
                if (!ocrCopy[i].IsDisposed) ocrCopy[i].Close();
            }
            _ocrWindows.Clear();
            UnregisterAllHotkeys();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _appIcon.Dispose();
            _hotkeyWindow.Dispose();
            ExitThread();
        }
    }
}
