using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace LitePin
{
    /// <summary>
    /// PixPin-style borderless topmost floating image window (贴图) with:
    /// - Background OCR & direct on-image text selection (drag to highlight, Ctrl+C to copy)
    /// - One-click in-place image translation (press T to translate / toggle original vs Chinese overlay)
    /// - Drag empty space (or hold Alt) to move, wheel zoom, Ctrl+wheel opacity.
    /// </summary>
    internal sealed class PinWindowForm : Form
    {
        private readonly Bitmap _image;
        private readonly AppConfig _config;
        private readonly Action<Bitmap, Point> _onOpenTextWindowCallback;
        private readonly Action<PinWindowForm, LivePinMode> _onConvertToLivePin;
        private readonly bool _showTextHintsInitially;
        private readonly bool _autoTranslateInitially;

        private double _scale = 1.0;
        private bool _draggingWindow;
        private bool _isMouseOver;
        private Point _dragStartScreen;
        private Point _dragStartWindow;
        private bool _isTopMost = true;
        private string _hudText;
        private readonly Timer _hudTimer;

        // Direct on-image OCR selection state
        private OcrTextSelector _ocrSelector;
        private bool _textSelectEnabled = true;
        private bool _ocrLoading;
        private bool _selectingText;
        private bool _showAllTextGuides;
        private Rectangle _copyPillRect;
        private Rectangle _copyBtnRect;
        private Rectangle _mergeBtnRect;
        private Rectangle _transBtnRect;
        private int _hoverPillBtn; // 0 none, 1 copy, 2 merge-copy, 3 translate selection
        private bool _suppressNextDoubleClickClose;

        // In-place image translation state
        private bool _translating;
        private bool _showTranslationOverlay;
        private Bitmap _translatedBitmap;
        private List<TranslatedBlock> _translatedBlocks;
        private string _selectionTranslationText;
        private Rectangle _selTransCardRect;

        // Dynamic menu items
        private ToolStripMenuItem _miCopySelected;
        private ToolStripMenuItem _miTranslateToggle;
        private ToolStripMenuItem _miCopyAllTranslation;
        private ToolStripMenuItem _miCopyAllText;
        private ToolStripMenuItem _miToggleGuides;
        private ToolStripMenuItem _miLiveView;
        private ToolStripMenuItem _miLiveForward;
        private ToolStripMenuItem _miLiveInteractive;

        public PinWindowForm(
            Bitmap image,
            Point initialLocation,
            AppConfig config,
            Action<Bitmap, Point> onOpenTextWindowCallback,
            bool showTextHintsInitially = false,
            bool autoTranslateInitially = false,
            Action<PinWindowForm, LivePinMode> onConvertToLivePin = null)
        {
            if (image == null) throw new ArgumentNullException("image");
            _image = image;
            _config = config;
            _onOpenTextWindowCallback = onOpenTextWindowCallback;
            _onConvertToLivePin = onConvertToLivePin;
            _showTextHintsInitially = showTextHintsInitially;
            _autoTranslateInitially = autoTranslateInitially;
            _showAllTextGuides = showTextHintsInitially;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = UiTheme.BgBase;
            Padding = new Padding(2);
            UiTheme.ApplyModernChrome(this, smallRadius: true);

            Screen scr = Screen.FromPoint(initialLocation);
            Rectangle wa = scr.WorkingArea;
            double maxInitW = wa.Width * 0.85;
            double maxInitH = wa.Height * 0.85;
            if (_image.Width > maxInitW || _image.Height > maxInitH)
            {
                _scale = Math.Min(maxInitW / _image.Width, maxInitH / _image.Height);
                _scale = Math.Max(0.15, Math.Min(1.0, _scale));
            }

            int initW = Math.Max(36, (int)Math.Round(_image.Width * _scale)) + 4;
            int initH = Math.Max(36, (int)Math.Round(_image.Height * _scale)) + 4;
            Size = new Size(initW, initH);

            int x = Math.Max(wa.Left, Math.Min(initialLocation.X, wa.Right - initW));
            int y = Math.Max(wa.Top, Math.Min(initialLocation.Y, wa.Bottom - initH));
            Location = new Point(x, y);

            _hudTimer = new Timer { Interval = 1800 };
            _hudTimer.Tick += (s, e) =>
            {
                _hudTimer.Stop();
                _hudText = null;
                Invalidate();
            };

            ContextMenuStrip = BuildContextMenu();
            UiTheme.StyleContextMenu(ContextMenuStrip);

            MouseDown += OnMouseDownHandler;
            MouseMove += OnMouseMoveHandler;
            MouseUp += OnMouseUpHandler;
            MouseEnter += (s, e) => { _isMouseOver = true; Invalidate(); };
            MouseLeave += (s, e) => { _isMouseOver = false; _hoverPillBtn = 0; Invalidate(); };
            MouseDoubleClick += OnMouseDoubleClickHandler;
            MouseWheel += OnMouseWheelHandler;
            KeyDown += OnKeyDownHandler;
            Shown += (s, e) =>
            {
                CopyPinnedImageToClipboard();
                RunBackgroundOcrAsync(null, _autoTranslateInitially);
            };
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

        private async void RunBackgroundOcrAsync(string overrideLangTag, bool translateAfter)
        {
            if (_ocrLoading || IsDisposed) return;
            _ocrLoading = true;
            if (translateAfter)
            {
                ShowHud("正在识别并翻译图片…");
            }
            else if (_showTextHintsInitially || !string.IsNullOrEmpty(overrideLangTag))
            {
                ShowHud("正在识别图片文字…");
            }

            string langTag = !string.IsNullOrEmpty(overrideLangTag)
                ? overrideLangTag
                : (_config != null ? _config.OcrLanguageTag : null);
            OcrEngineMode mode = !string.IsNullOrEmpty(overrideLangTag)
                ? OcrEngineMode.WindowsOcr
                : (_config != null ? _config.OcrEngine : OcrEngineMode.Auto);

            OcrOutput output = await OcrService.RecognizeAsync(_image, langTag, mode);
            if (IsDisposed) return;

            _ocrLoading = false;
            if (string.IsNullOrEmpty(output.ErrorMessage) && output.Lines != null && output.Lines.Count > 0)
            {
                _ocrSelector = new OcrTextSelector(output.Lines);
                if (translateAfter)
                {
                    await RunImageTranslationAsync();
                    return;
                }
                if (_showTextHintsInitially || !string.IsNullOrEmpty(overrideLangTag))
                {
                    ShowHud(string.Format("已识别 {0} 行文字 · 直接划选复制 (按 T 可翻译)", output.LineCount));
                }
            }
            else
            {
                _ocrSelector = null;
                if (translateAfter || _showTextHintsInitially || !string.IsNullOrEmpty(overrideLangTag))
                {
                    ShowHud(string.IsNullOrEmpty(output.ErrorMessage) ? "未检测到可识别文字" : output.ErrorMessage);
                }
            }
            UpdateCopyPillLayout();
            Invalidate();
        }

        private async System.Threading.Tasks.Task RunImageTranslationAsync()
        {
            if (_translating || IsDisposed) return;

            // If already translated, toggle instantly between translated overlay and original image
            if (_translatedBitmap != null)
            {
                _showTranslationOverlay = !_showTranslationOverlay;
                if (_showTranslationOverlay && _ocrSelector != null)
                {
                    _ocrSelector.ClearSelection();
                    _copyPillRect = Rectangle.Empty;
                    _selectionTranslationText = null;
                    _selTransCardRect = Rectangle.Empty;
                }
                ShowHud(_showTranslationOverlay ? "译文视图 (按 T 切回原图 · 双击译文块可复制)" : "原图视图 (按 T 切回译文)");
                Invalidate();
                return;
            }

            if (_ocrLoading)
            {
                ShowHud("正在识字中，请稍候再按 T…");
                return;
            }

            if (_ocrSelector == null || !_ocrSelector.HasText)
            {
                ShowHud("正在识别并翻译图片…");
                OcrEngineMode mode = _config != null ? _config.OcrEngine : OcrEngineMode.Auto;
                string langTag = _config != null ? _config.OcrLanguageTag : null;
                OcrOutput ocr = await OcrService.RecognizeAsync(_image, langTag, mode);
                if (IsDisposed) return;
                if (ocr != null && ocr.Lines != null && ocr.Lines.Count > 0)
                {
                    _ocrSelector = new OcrTextSelector(ocr.Lines);
                }
                else
                {
                    ShowHud("未检测到可翻译的文字");
                    return;
                }
            }

            _translating = true;
            string engHint = (_config != null && _config.TranslateEngine == TranslateEngineMode.GeminiApi && !string.IsNullOrWhiteSpace(_config.GeminiApiKey))
                ? "正在调用 Gemini 翻译…"
                : "正在翻译图片文字…";
            ShowHud(engHint);
            ImageTranslationOutput trans = await TranslateService.TranslateImageLinesAsync(_image, _ocrSelector.Lines, _config);
            if (IsDisposed) return;
            _translating = false;

            if (!string.IsNullOrEmpty(trans.ErrorMessage) || trans.Blocks == null || trans.Blocks.Count == 0)
            {
                ShowHud(string.IsNullOrEmpty(trans.ErrorMessage) ? "翻译失败" : trans.ErrorMessage);
                return;
            }

            _translatedBlocks = trans.Blocks;
            if (_translatedBitmap != null) _translatedBitmap.Dispose();
            _translatedBitmap = RenderTranslatedBitmap(_image, _translatedBlocks);
            _showTranslationOverlay = true;
            _showAllTextGuides = false;
            if (_ocrSelector != null) _ocrSelector.ClearSelection();
            _copyPillRect = Rectangle.Empty;
            _selectionTranslationText = null;
            _selTransCardRect = Rectangle.Empty;

            string dirLabel = trans.TargetLanguage == "en" ? "已翻译为英文" : "已翻译为中文";
            string engTag = string.IsNullOrEmpty(trans.EngineUsed) ? "" : (" (" + trans.EngineUsed + ")");
            ShowHud(dirLabel + engTag + " · 按 T 切换原图/译文");
            Invalidate();
        }

        private async void TranslateSelectedTextAsync()
        {
            if (_ocrSelector == null || !_ocrSelector.HasSelection) return;
            string src = _ocrSelector.GetSelectedText(true);
            if (string.IsNullOrWhiteSpace(src)) return;

            ShowHud("正在翻译选中文字…");
            string translated = await TranslateService.TranslateTextAsync(src, _config);
            if (IsDisposed) return;

            if (string.IsNullOrEmpty(translated))
            {
                ShowHud("翻译失败，请检查网络连接");
                return;
            }

            _selectionTranslationText = translated;
            LayoutSelectionTranslationCard();
            try { Clipboard.SetText(translated); } catch { }
            ShowHud("译文已复制到剪贴板 ✓");
            Invalidate();
        }

        public static Bitmap RenderTranslatedBitmap(Bitmap source, List<TranslatedBlock> blocks)
        {
            Bitmap bmp = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.DrawImageUnscaled(source, 0, 0);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                for (int i = 0; i < blocks.Count; i++)
                {
                    TranslatedBlock blk = blocks[i];
                    if (string.IsNullOrEmpty(blk.TranslatedText)) continue;

                    // Slightly pad cover box to erase original strokes cleanly
                    RectangleF patch = RectangleF.Inflate(blk.Bounds, 3f, 2f);
                    patch.Intersect(new RectangleF(0, 0, bmp.Width, bmp.Height));
                    if (patch.Width < 4f || patch.Height < 4f) continue;

                    using (Brush bg = new SolidBrush(blk.BackgroundColor))
                    using (GraphicsPath rp = CaptureOverlayForm.RoundedRect(Rectangle.Round(patch), 3))
                    {
                        g.FillPath(bg, rp);
                    }

                    // Allow small horizontal breathing room for single-line labels if space remains
                    RectangleF textBox = patch;
                    float fontSize = Math.Max(8.5f, Math.Min(36f, blk.EstimatedLineHeight * 0.72f));

                    using (StringFormat sf = new StringFormat(StringFormatFlags.LineLimit))
                    {
                        sf.Alignment = StringAlignment.Near;
                        sf.LineAlignment = blk.IsMultiLine ? StringAlignment.Near : StringAlignment.Center;
                        sf.Trimming = StringTrimming.EllipsisCharacter;

                        Font chosenFont = null;
                        try
                        {
                            for (int attempt = 0; attempt < 12; attempt++)
                            {
                                Font candidate = new Font("Microsoft YaHei UI", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
                                SizeF measured = g.MeasureString(blk.TranslatedText, candidate, new SizeF(textBox.Width, 10000f), sf);
                                if (measured.Height <= textBox.Height + 3f || fontSize <= 9.0f)
                                {
                                    chosenFont = candidate;
                                    break;
                                }
                                candidate.Dispose();
                                fontSize *= 0.88f;
                            }
                            if (chosenFont == null)
                            {
                                chosenFont = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular, GraphicsUnit.Pixel);
                            }

                            using (Brush fg = new SolidBrush(blk.TextColor))
                            {
                                g.DrawString(blk.TranslatedText, chosenFont, fg, textBox, sf);
                            }
                        }
                        finally
                        {
                            if (chosenFont != null) chosenFont.Dispose();
                        }
                    }
                }
            }
            return bmp;
        }

        private ContextMenuStrip BuildContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            _miTranslateToggle = new ToolStripMenuItem("一键翻译图片", UiTheme.CreateMenuIcon("translate", UiTheme.AccentVioletHover), async (s, e) => await RunImageTranslationAsync()) { ShortcutKeyDisplayString = "T" };
            _miCopyAllTranslation = new ToolStripMenuItem("复制全部中文译文", UiTheme.CreateMenuIcon("copy", UiTheme.AccentTealHover), (s, e) => CopyAllTranslationText());
            _miCopySelected = new ToolStripMenuItem("复制选中文字", UiTheme.CreateMenuIcon("copy", UiTheme.AccentBlueHover), (s, e) => CopySelectedText(false)) { ShortcutKeyDisplayString = "Ctrl+C" };
            _miCopyAllText = new ToolStripMenuItem("复制图片全部原文", UiTheme.CreateMenuIcon("ocr", UiTheme.TextSecondary), (s, e) => CopyAllText(false));

            ToolStripMenuItem miToggleTextSelect = new ToolStripMenuItem("图片直接划词复制") { Checked = true, CheckOnClick = true };
            miToggleTextSelect.CheckedChanged += (s, e) =>
            {
                _textSelectEnabled = miToggleTextSelect.Checked;
                if (!_textSelectEnabled && _ocrSelector != null) _ocrSelector.ClearSelection();
                UpdateCopyPillLayout();
                Invalidate();
            };

            _miToggleGuides = new ToolStripMenuItem("高亮所有可复制文字区") { Checked = _showAllTextGuides, CheckOnClick = true };
            _miToggleGuides.CheckedChanged += (s, e) =>
            {
                _showAllTextGuides = _miToggleGuides.Checked;
                Invalidate();
            };

            ToolStripMenuItem langMenu = new ToolStripMenuItem("切换系统 OCR 语言");
            foreach (OcrLanguageOption opt in OcrService.GetAvailableLanguages())
            {
                OcrLanguageOption captured = opt;
                langMenu.DropDownItems.Add(captured.DisplayName, null, (s, e) =>
                {
                    if (_config != null)
                    {
                        _config.OcrLanguageTag = captured.Tag;
                        _config.Save();
                    }
                    ClearTranslationCache();
                    RunBackgroundOcrAsync(captured.Tag, false);
                });
            }

            menu.Items.Add(_miTranslateToggle);
            menu.Items.Add(_miCopyAllTranslation);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miCopySelected);
            menu.Items.Add(_miCopyAllText);
            menu.Items.Add(miToggleTextSelect);
            menu.Items.Add(_miToggleGuides);
            if (langMenu.DropDownItems.Count > 0) menu.Items.Add(langMenu);
            menu.Items.Add(new ToolStripMenuItem("在纯文本窗口查看", UiTheme.CreateMenuIcon("ocr", UiTheme.TextSecondary), (s, e) => OpenPlainTextWindow()) { ShortcutKeyDisplayString = "Ctrl+O" });
            menu.Items.Add(new ToolStripSeparator());

            menu.Items.Add(new ToolStripMenuItem("复制当前图片", UiTheme.CreateMenuIcon("clipboard", UiTheme.TextPrimary), (s, e) => CopyImageToClipboard()) { ShortcutKeyDisplayString = "Ctrl+C" });
            menu.Items.Add(new ToolStripMenuItem("保存当前图片", UiTheme.CreateMenuIcon("save", UiTheme.TextPrimary), (s, e) => SaveImage()) { ShortcutKeyDisplayString = "Ctrl+S" });
            if (_onConvertToLivePin != null)
            {
                _miLiveView = new ToolStripMenuItem("转为活体贴图 · 实时投影（后台刷新）", UiTheme.CreateMenuIcon("livepin", UiTheme.AccentTealHover), (s, e) => _onConvertToLivePin(this, LivePinMode.ThumbnailView));
                _miLiveForward = new ToolStripMenuItem("转为活体贴图 · 后台交互转发（原窗口分开）", UiTheme.CreateMenuIcon("livepin", UiTheme.AccentBlueHover), (s, e) => _onConvertToLivePin(this, LivePinMode.ThumbnailForward));
                _miLiveInteractive = new ToolStripMenuItem("转为活体贴图 · 真交互（可点击/打字）", UiTheme.CreateMenuIcon("livepin", UiTheme.AccentVioletHover), (s, e) => _onConvertToLivePin(this, LivePinMode.ReparentInteractive));
                menu.Items.Add(_miLiveView);
                menu.Items.Add(_miLiveForward);
                menu.Items.Add(_miLiveInteractive);
            }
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
            menu.Items.Add(new ToolStripMenuItem("关闭贴图", UiTheme.CreateMenuIcon("cancel", Color.FromArgb(248, 113, 113)), (s, e) => Close()) { ShortcutKeyDisplayString = "Esc" });

            menu.Opening += (s, e) =>
            {
                bool hasSel = !_showTranslationOverlay && _ocrSelector != null && _ocrSelector.HasSelection;
                bool hasText = _ocrSelector != null && _ocrSelector.HasText;
                bool hasTrans = _translatedBitmap != null && _translatedBlocks != null && _translatedBlocks.Count > 0;
                _miTranslateToggle.Text = hasTrans
                    ? (_showTranslationOverlay ? "切换回原图" : "切换到译文图")
                    : "一键翻译图片";
                _miCopyAllTranslation.Visible = hasTrans;
                _miCopySelected.Visible = hasSel;
                _miCopyAllText.Enabled = hasText;
                _miToggleGuides.Checked = _showAllTextGuides;
                bool canLive = _onConvertToLivePin != null;
                if (_miLiveView != null) _miLiveView.Visible = canLive;
                if (_miLiveForward != null) _miLiveForward.Visible = canLive;
                if (_miLiveInteractive != null) _miLiveInteractive.Visible = canLive;
            };

            return menu;
        }

        private void ClearTranslationCache()
        {
            _showTranslationOverlay = false;
            _translatedBlocks = null;
            if (_translatedBitmap != null)
            {
                _translatedBitmap.Dispose();
                _translatedBitmap = null;
            }
        }

        private PointF ClientToImage(Point pt)
        {
            double sx = Math.Max(1e-4, (double)(Width - 4) / _image.Width);
            double sy = Math.Max(1e-4, (double)(Height - 4) / _image.Height);
            return new PointF((float)((pt.X - 2) / sx), (float)((pt.Y - 2) / sy));
        }

        private RectangleF ImageToClient(RectangleF r)
        {
            double sx = (double)(Width - 4) / _image.Width;
            double sy = (double)(Height - 4) / _image.Height;
            return new RectangleF(
                (float)(r.X * sx + 2.0),
                (float)(r.Y * sy + 2.0),
                (float)(r.Width * sx),
                (float)(r.Height * sy));
        }

        private TranslatedBlock HitTestTranslatedBlock(Point clientPt)
        {
            if (!_showTranslationOverlay || _translatedBlocks == null) return null;
            PointF imgPt = ClientToImage(clientPt);
            for (int i = 0; i < _translatedBlocks.Count; i++)
            {
                if (RectangleF.Inflate(_translatedBlocks[i].Bounds, 4f, 4f).Contains(imgPt))
                {
                    return _translatedBlocks[i];
                }
            }
            return null;
        }

        private void OnMouseDownHandler(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            // Click on selection translation card -> copy translated text
            if (!string.IsNullOrEmpty(_selectionTranslationText) && !_selTransCardRect.IsEmpty && _selTransCardRect.Contains(e.Location))
            {
                try { Clipboard.SetText(_selectionTranslationText); } catch { }
                ShowHud("已复制译文 ✓");
                return;
            }

            // 1. Check click on inline floating Copy / Merge-Copy / Translate pill
            if (!_copyPillRect.IsEmpty && _copyPillRect.Contains(e.Location))
            {
                if (_copyBtnRect.Contains(e.Location)) { CopySelectedText(false); return; }
                if (_mergeBtnRect.Contains(e.Location)) { CopySelectedText(true); return; }
                if (_transBtnRect.Contains(e.Location)) { TranslateSelectedTextAsync(); return; }
                return;
            }

            // 2. Check direct on-image text selection (when in original image mode; hold Alt to force window move)
            bool altHeld = (ModifierKeys & Keys.Alt) == Keys.Alt;
            if (!_showTranslationOverlay && _textSelectEnabled && !altHeld && _ocrSelector != null && _ocrSelector.HasText)
            {
                PointF imgPt = ClientToImage(e.Location);
                float padX = (float)(5.0 / Math.Max(0.25, _scale));
                float padY = (float)(4.0 / Math.Max(0.25, _scale));
                if (_ocrSelector.IsPointOnText(imgPt, padX, padY))
                {
                    _selectingText = true;
                    _suppressNextDoubleClickClose = true;
                    _selectionTranslationText = null;
                    _selTransCardRect = Rectangle.Empty;
                    _ocrSelector.BeginSelectionAt(imgPt);
                    _copyPillRect = Rectangle.Empty;
                    Cursor = Cursors.IBeam;
                    Invalidate();
                    return;
                }
            }

            // 3. Click outside text -> clear selection and drag window
            if (_ocrSelector != null && _ocrSelector.HasSelection)
            {
                _ocrSelector.ClearSelection();
                _copyPillRect = Rectangle.Empty;
                _selectionTranslationText = null;
                _selTransCardRect = Rectangle.Empty;
                Invalidate();
            }

            _suppressNextDoubleClickClose = (_showTranslationOverlay && HitTestTranslatedBlock(e.Location) != null);
            _draggingWindow = true;
            _dragStartScreen = Cursor.Position;
            _dragStartWindow = Location;
            Cursor = Cursors.SizeAll;
        }

        private void OnMouseMoveHandler(object sender, MouseEventArgs e)
        {
            if (_selectingText && _ocrSelector != null)
            {
                _ocrSelector.UpdateSelectionTo(ClientToImage(e.Location));
                Invalidate();
                return;
            }

            if (_draggingWindow)
            {
                Point cur = Cursor.Position;
                Location = new Point(
                    _dragStartWindow.X + (cur.X - _dragStartScreen.X),
                    _dragStartWindow.Y + (cur.Y - _dragStartScreen.Y));
                return;
            }

            int nextHover = 0;
            if (!_copyPillRect.IsEmpty && _copyPillRect.Contains(e.Location))
            {
                Cursor = Cursors.Hand;
                if (_copyBtnRect.Contains(e.Location)) nextHover = 1;
                else if (_mergeBtnRect.Contains(e.Location)) nextHover = 2;
                else if (_transBtnRect.Contains(e.Location)) nextHover = 3;
            }
            else if (!string.IsNullOrEmpty(_selectionTranslationText) && !_selTransCardRect.IsEmpty && _selTransCardRect.Contains(e.Location))
            {
                Cursor = Cursors.Hand;
            }
            else if (!_showTranslationOverlay && _textSelectEnabled && (ModifierKeys & Keys.Alt) == 0 && _ocrSelector != null && _ocrSelector.HasText)
            {
                PointF imgPt = ClientToImage(e.Location);
                float padX = (float)(5.0 / Math.Max(0.25, _scale));
                float padY = (float)(4.0 / Math.Max(0.25, _scale));
                Cursor = _ocrSelector.IsPointOnText(imgPt, padX, padY) ? Cursors.IBeam : Cursors.Default;
            }
            else
            {
                Cursor = Cursors.Default;
            }

            if (nextHover != _hoverPillBtn)
            {
                _hoverPillBtn = nextHover;
                Invalidate();
            }
        }

        private void OnMouseUpHandler(object sender, MouseEventArgs e)
        {
            if (_selectingText)
            {
                _selectingText = false;
                UpdateCopyPillLayout();
                Invalidate();
                return;
            }

            if (_draggingWindow)
            {
                _draggingWindow = false;
                Cursor = Cursors.Default;
            }
        }

        private void OnMouseDoubleClickHandler(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            // In translated view, double-clicking a translated block copies its Chinese text!
            if (_showTranslationOverlay)
            {
                TranslatedBlock blk = HitTestTranslatedBlock(e.Location);
                if (blk != null && !string.IsNullOrEmpty(blk.TranslatedText))
                {
                    try { Clipboard.SetText(blk.TranslatedText); } catch { }
                    ShowHud("已复制该段译文 ✓");
                    return;
                }
                Close();
                return;
            }

            if (_textSelectEnabled && _ocrSelector != null && _ocrSelector.HasText)
            {
                PointF imgPt = ClientToImage(e.Location);
                if (_ocrSelector.SelectLineAt(imgPt))
                {
                    UpdateCopyPillLayout();
                    Invalidate();
                    return;
                }
            }

            if (!_suppressNextDoubleClickClose)
            {
                Close();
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
            double nextScale = Math.Max(0.15, Math.Min(4.0, _scale * factor));
            SetScale(nextScale, e.Location);
        }

        private void SetScale(double newScale, Point anchorClient)
        {
            double oldScale = _scale;
            _scale = newScale;

            int newW = Math.Max(36, (int)Math.Round(_image.Width * _scale)) + 4;
            int newH = Math.Max(36, (int)Math.Round(_image.Height * _scale)) + 4;

            double ratio = newScale / oldScale;
            int dx = (int)Math.Round(anchorClient.X * (1.0 - ratio));
            int dy = (int)Math.Round(anchorClient.Y * (1.0 - ratio));

            SetBounds(Left + dx, Top + dy, newW, newH);
            UpdateCopyPillLayout();
            LayoutSelectionTranslationCard();
            ShowHud((int)Math.Round(_scale * 100) + "%");
            Invalidate();
        }

        private async void OnKeyDownHandler(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (!string.IsNullOrEmpty(_selectionTranslationText))
                {
                    _selectionTranslationText = null;
                    _selTransCardRect = Rectangle.Empty;
                    Invalidate();
                }
                else if (_ocrSelector != null && _ocrSelector.HasSelection)
                {
                    _ocrSelector.ClearSelection();
                    _copyPillRect = Rectangle.Empty;
                    Invalidate();
                }
                else
                {
                    Close();
                }
            }
            else if (e.KeyCode == Keys.T && !e.Control && !e.Alt)
            {
                if (!_showTranslationOverlay && _ocrSelector != null && _ocrSelector.HasSelection)
                {
                    TranslateSelectedTextAsync();
                }
                else
                {
                    await RunImageTranslationAsync();
                }
            }
            else if (e.Control && e.KeyCode == Keys.C)
            {
                if (!_showTranslationOverlay && _ocrSelector != null && _ocrSelector.HasSelection)
                {
                    CopySelectedText(false);
                }
                else
                {
                    CopyImageToClipboard();
                }
            }
            else if (e.Control && e.KeyCode == Keys.A)
            {
                if (!_showTranslationOverlay && _ocrSelector != null && _ocrSelector.HasText)
                {
                    _ocrSelector.SelectAll();
                    UpdateCopyPillLayout();
                    Invalidate();
                }
            }
            else if (e.Control && e.KeyCode == Keys.S)
            {
                SaveImage();
            }
            else if (e.Control && e.KeyCode == Keys.O)
            {
                OpenPlainTextWindow();
            }
            else if (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0)
            {
                SetScale(1.0, new Point(Width / 2, Height / 2));
            }
        }

        private void UpdateCopyPillLayout()
        {
            if (_showTranslationOverlay || _ocrSelector == null || !_ocrSelector.HasSelection)
            {
                _copyPillRect = Rectangle.Empty;
                _copyBtnRect = Rectangle.Empty;
                _mergeBtnRect = Rectangle.Empty;
                _transBtnRect = Rectangle.Empty;
                return;
            }

            RectangleF selClient = ImageToClient(_ocrSelector.GetSelectionBounds());
            const int pillW = 190;
            const int pillH = 28;

            int px = (int)Math.Round(selClient.Right - pillW);
            int py = (int)Math.Round(selClient.Bottom + 6);

            if (py + pillH > Height - 6) py = (int)Math.Round(selClient.Top - pillH - 6);
            if (py < 6) py = Math.Max(6, Height - pillH - 8);
            if (px < 6) px = 6;
            if (px + pillW > Width - 6) px = Math.Max(6, Width - pillW - 6);

            _copyPillRect = new Rectangle(px, py, pillW, pillH);
            _copyBtnRect = new Rectangle(px + 3, py + 3, 54, pillH - 6);
            _mergeBtnRect = new Rectangle(px + 59, py + 3, 68, pillH - 6);
            _transBtnRect = new Rectangle(px + 129, py + 3, 58, pillH - 6);
        }

        private void LayoutSelectionTranslationCard()
        {
            if (string.IsNullOrEmpty(_selectionTranslationText))
            {
                _selTransCardRect = Rectangle.Empty;
                return;
            }

            int maxW = Math.Max(140, Math.Min(360, Width - 16));
            using (Graphics g = CreateGraphics())
            using (Font f = new Font("Microsoft YaHei UI", 9f))
            {
                SizeF sz = g.MeasureString(_selectionTranslationText, f, maxW - 18);
                int cw = Math.Min(maxW, (int)Math.Ceiling(sz.Width) + 20);
                int ch = Math.Min(Height - 16, (int)Math.Ceiling(sz.Height) + 16);

                int x = _copyPillRect.IsEmpty ? 8 : Math.Max(8, Math.Min(_copyPillRect.Left, Width - cw - 8));
                int y = _copyPillRect.IsEmpty ? 8 : _copyPillRect.Bottom + 4;
                if (y + ch > Height - 6) y = Math.Max(6, (_copyPillRect.IsEmpty ? 8 : _copyPillRect.Top) - ch - 4);
                _selTransCardRect = new Rectangle(x, y, cw, ch);
            }
        }

        private void CopySelectedText(bool mergeLines)
        {
            if (_ocrSelector == null || !_ocrSelector.HasSelection) return;
            string txt = _ocrSelector.GetSelectedText(mergeLines);
            if (string.IsNullOrEmpty(txt)) return;
            try
            {
                Clipboard.SetText(txt);
                ShowHud(string.Format("已复制 {0} 字 ✓", txt.Length));
            }
            catch { }
        }

        private void CopyAllText(bool mergeLines)
        {
            if (_ocrSelector == null || !_ocrSelector.HasText) return;
            string txt = _ocrSelector.GetAllText(mergeLines);
            if (string.IsNullOrEmpty(txt)) return;
            try
            {
                Clipboard.SetText(txt);
                ShowHud(string.Format("已复制全部 {0} 字 ✓", txt.Length));
            }
            catch { }
        }

        private void CopyAllTranslationText()
        {
            if (_translatedBlocks == null || _translatedBlocks.Count == 0) return;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < _translatedBlocks.Count; i++)
            {
                if (!string.IsNullOrEmpty(_translatedBlocks[i].TranslatedText))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(_translatedBlocks[i].TranslatedText);
                }
            }
            if (sb.Length == 0) return;
            try
            {
                Clipboard.SetText(sb.ToString());
                ShowHud("已复制全部译文 ✓");
            }
            catch { }
        }

        private void OpenPlainTextWindow()
        {
            if (_onOpenTextWindowCallback != null)
            {
                _onOpenTextWindowCallback(new Bitmap(_image), new Point(Left + 24, Top + 24));
            }
        }

        private Bitmap ActiveDisplayBitmap
        {
            get { return (_showTranslationOverlay && _translatedBitmap != null) ? _translatedBitmap : _image; }
        }

        private void CopyImageToClipboard()
        {
            try
            {
                Clipboard.SetImage(ActiveDisplayBitmap);
                ShowHud(_showTranslationOverlay ? "已复制译文图片到剪贴板" : "已复制图片到剪贴板");
            }
            catch { }
        }

        /// <summary>
        /// Every newly pinned image is also placed on the clipboard automatically,
        /// so an external clipboard popup can paste the freshly pinned content.
        /// </summary>
        private void CopyPinnedImageToClipboard()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetImage(_image);
                    return;
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    System.Threading.Thread.Sleep(40);
                }
                catch { return; }
            }
        }

        private void SaveImage()
        {
            if (SaveBitmapDialog(ActiveDisplayBitmap, _config))
            {
                ShowHud("已保存");
            }
        }

        public static bool SaveBitmapDialog(Bitmap bmp, AppConfig config)
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "保存截图";
                dlg.Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg|BMP 图片 (*.bmp)|*.bmp";
                dlg.DefaultExt = "png";
                dlg.FileName = "LitePin_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png";
                if (config != null && !string.IsNullOrEmpty(config.LastSaveDirectory) && Directory.Exists(config.LastSaveDirectory))
                {
                    dlg.InitialDirectory = config.LastSaveDirectory;
                }

                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    ImageFormat fmt = ImageFormat.Png;
                    string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                    if (ext == ".jpg" || ext == ".jpeg") fmt = ImageFormat.Jpeg;
                    else if (ext == ".bmp") fmt = ImageFormat.Bmp;

                    bmp.Save(dlg.FileName, fmt);
                    if (config != null)
                    {
                        config.LastSaveDirectory = Path.GetDirectoryName(dlg.FileName);
                        config.Save();
                    }
                    return true;
                }
            }
            return false;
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
            g.InterpolationMode = _scale >= 2.0 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Rectangle imgRect = new Rectangle(2, 2, Width - 4, Height - 4);
            g.DrawImage(ActiveDisplayBitmap, imgRect);

            if (!_showTranslationOverlay)
            {
                // Optional subtle guide underlines/tint for all recognized text lines
                if (_textSelectEnabled && _showAllTextGuides && _ocrSelector != null && _ocrSelector.HasText)
                {
                    using (Brush guideBg = new SolidBrush(Color.FromArgb(26, 56, 189, 248)))
                    using (Pen guideLine = new Pen(Color.FromArgb(110, 56, 189, 248), 1f))
                    {
                        foreach (OcrLineBox line in _ocrSelector.Lines)
                        {
                            RectangleF r = ImageToClient(line.Bounds);
                            g.FillRectangle(guideBg, r);
                            g.DrawLine(guideLine, r.Left, r.Bottom, r.Right, r.Bottom);
                        }
                    }
                }

                // Draw smooth translucent selection bars directly over the image text
                if (_ocrSelector != null && _ocrSelector.HasSelection)
                {
                    using (Brush selBrush = new SolidBrush(Color.FromArgb(100, 37, 150, 255)))
                    using (Pen selEdge = new Pen(Color.FromArgb(170, 56, 189, 248), 1f))
                    {
                        foreach (RectangleF imgSel in _ocrSelector.GetSelectionRects())
                        {
                            RectangleF cr = RectangleF.Inflate(ImageToClient(imgSel), 1.5f, 1.5f);
                            g.FillRectangle(selBrush, cr);
                            g.DrawRectangle(selEdge, cr.X, cr.Y, cr.Width, cr.Height);
                        }
                    }
                }

                // Draw compact inline Copy / Merge-Copy / Translate pill next to selection
                if (!_copyPillRect.IsEmpty && !_selectingText)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath path = CaptureOverlayForm.RoundedRect(_copyPillRect, 6))
                    using (Brush bg = new SolidBrush(UiTheme.PillBg))
                    using (Pen border = new Pen(UiTheme.BarBorder, 1f))
                    {
                        g.FillPath(bg, path);
                        g.DrawPath(border, path);
                    }

                    using (Font f = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular))
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        DrawMiniPillButton(g, _copyBtnRect, "复制", f, sf,
                            _hoverPillBtn == 1 ? UiTheme.AccentTealHover : UiTheme.AccentTeal, Color.White);
                        DrawMiniPillButton(g, _mergeBtnRect, "合并复制", f, sf,
                            _hoverPillBtn == 2 ? UiTheme.BgPressed : UiTheme.BgHover, UiTheme.TextPrimary);
                        DrawMiniPillButton(g, _transBtnRect, "翻译", f, sf,
                            _hoverPillBtn == 3 ? UiTheme.AccentVioletHover : UiTheme.AccentViolet, Color.White);
                    }
                }

                // Draw floating translation card for selected text
                if (!string.IsNullOrEmpty(_selectionTranslationText) && !_selTransCardRect.IsEmpty)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath cp = CaptureOverlayForm.RoundedRect(_selTransCardRect, 6))
                    using (Brush cbg = new SolidBrush(UiTheme.PillBg))
                    using (Pen cbd = new Pen(Color.FromArgb(200, UiTheme.AccentViolet), 1.2f))
                    using (Font cf = new Font("Microsoft YaHei UI", 9f))
                    using (Brush cfg = new SolidBrush(UiTheme.TextPrimary))
                    {
                        g.FillPath(cbg, cp);
                        g.DrawPath(cbd, cp);
                        RectangleF txtR = new RectangleF(_selTransCardRect.X + 9, _selTransCardRect.Y + 7,
                            _selTransCardRect.Width - 18, _selTransCardRect.Height - 14);
                        g.DrawString(_selectionTranslationText, cf, cfg, txtR);
                    }
                }
            }

            // Refined floating-glass border: subtle 1px hairline at rest, crisp accent glow on hover/active
            bool showAccentBorder = _isMouseOver || _draggingWindow || _selectingText || _showTranslationOverlay;
            Color restBorder = UiTheme.IsDark ? Color.FromArgb(65, 255, 255, 255) : Color.FromArgb(60, 15, 23, 42);
            Color borderCol = _showTranslationOverlay
                ? (_isMouseOver ? Color.FromArgb(225, 139, 92, 246) : Color.FromArgb(145, 139, 92, 246))
                : (showAccentBorder
                    ? (_isTopMost ? Color.FromArgb(190, 56, 189, 248) : Color.FromArgb(150, 140, 150, 165))
                    : restBorder);
            float borderW = showAccentBorder ? 1.5f : 1f;
            using (Pen borderPen = new Pen(borderCol, borderW))
            {
                g.DrawRectangle(borderPen, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            }

            if (!string.IsNullOrEmpty(_hudText))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (Font f = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular))
                {
                    SizeF sz = g.MeasureString(_hudText, f);
                    Rectangle pill = new Rectangle(10, 10, (int)sz.Width + 16, (int)sz.Height + 8);
                    using (GraphicsPath hp = UiTheme.RoundedRect(pill, 6))
                    using (Brush bg = new SolidBrush(UiTheme.PillBg))
                    using (Pen bd = new Pen(UiTheme.BarBorder, 1f))
                    using (Brush fg = new SolidBrush(UiTheme.TextPrimary))
                    {
                        g.FillPath(bg, hp);
                        g.DrawPath(bd, hp);
                        g.DrawString(_hudText, f, fg, pill.X + 8, pill.Y + 4);
                    }
                }
            }
        }

        private static void DrawMiniPillButton(Graphics g, Rectangle rect, string label, Font f, StringFormat sf, Color fill, Color fg)
        {
            using (GraphicsPath p = CaptureOverlayForm.RoundedRect(rect, 4))
            using (Brush b = new SolidBrush(fill))
            using (Brush tb = new SolidBrush(fg))
            {
                g.FillPath(b, p);
                g.DrawString(label, f, tb, rect, sf);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_hudTimer != null) _hudTimer.Dispose();
                if (_translatedBitmap != null) _translatedBitmap.Dispose();
                if (_image != null) _image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
