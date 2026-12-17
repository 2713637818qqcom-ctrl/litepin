using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LitePin
{
    internal enum CaptureMode
    {
        Normal,
        DirectPin,
        DirectLivePin,
        DirectLong,
        DirectOcr,
        DirectTranslate
    }

    internal enum CaptureOutcome
    {
        Cancelled,
        Copied,
        Saved,
        PinImage,
        LivePinRegion,
        OcrImage,
        TranslateImage,
        StartLongCapture
    }

    internal enum AnnotTool
    {
        None,
        Rect,
        Arrow,
        Pen,
        Mosaic
    }

    /// <summary>
    /// Full-virtual-screen DPI-aware region selector with magnifier loupe, resize handles,
    /// lightweight vector annotations (Rect/Arrow/Pen/Mosaic/Undo), and floating action toolbar.
    /// </summary>
    internal sealed class CaptureOverlayForm : Form
    {
        private sealed class AnnotationItem
        {
            public AnnotTool Tool;
            public Color Color;
            public float Thickness;
            public Point Start;
            public Point End;
            public List<Point> Points;
        }

        private sealed class ToolbarButton
        {
            public string Id;
            public string Label;
            public string Tooltip;
            public Rectangle Bounds;
            public bool Accent;
            public bool DividerBefore;
            public Color IconTint;
        }

        private readonly Bitmap _screenBitmap;
        private readonly Rectangle _virtualBounds;
        private readonly CaptureMode _captureMode;
        private readonly AppConfig _config;

        private Rectangle _selection; // In client coordinates (relative to _virtualBounds)
        private bool _hasSelection;
        private bool _isSelecting;
        private Point _anchorPt;
        private Point _cursorPt;

        private int _dragHandle = -1; // -1 none, 0..7 handles, 8 move body
        private Rectangle _dragInitRect;
        private Point _dragInitCursor;

        // Annotations
        private AnnotTool _activeTool = AnnotTool.None;
        private readonly List<AnnotationItem> _annotations = new List<AnnotationItem>();
        private AnnotationItem _currentAnnot;
        private Color _annotColor = Color.FromArgb(244, 63, 94);
        private float _annotThickness = 3.2f;
        private static readonly Color[] _paletteColors = new[]
        {
            Color.FromArgb(244, 63, 94),  // Coral Red
            Color.FromArgb(245, 158, 11), // Amber
            Color.FromArgb(16, 185, 129), // Emerald
            Color.FromArgb(56, 189, 248), // Sky Blue
            Color.FromArgb(248, 250, 252) // White
        };
        private static readonly float[] _strokeSizes = new[] { 2.0f, 3.2f, 5.5f };
        private Rectangle _subBarRect;
        private Rectangle[] _sizeDotRects = new Rectangle[3];
        private Rectangle[] _colorDotRects = new Rectangle[5];

        // Floating toolbar
        private readonly List<ToolbarButton> _toolbarButtons = new List<ToolbarButton>();
        private Rectangle _toolbarRect;
        private string _hoverButtonId;

        // Direct on-image OCR mode inside capture selection
        private bool _ocrMode;
        private bool _ocrLoading;
        private OcrTextSelector _ocrSelector;
        private string _ocrStatusHint;
        private bool _selectingOcrText;
        private Rectangle _ocrCopyPillRect;
        private Rectangle _ocrCopyBtnRect;
        private Rectangle _ocrMergeBtnRect;
        private int _hoverOcrPillBtn;

        public CaptureOutcome Outcome { get; private set; }
        public Rectangle SelectedScreenRect { get; private set; }
        public Bitmap ResultBitmap { get; private set; }

        public CaptureOverlayForm(Bitmap screenBitmap, Rectangle virtualBounds, CaptureMode captureMode, AppConfig config)
        {
            _screenBitmap = screenBitmap;
            _virtualBounds = virtualBounds;
            _captureMode = captureMode;
            _config = config;
            Outcome = CaptureOutcome.Cancelled;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = virtualBounds;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;

            BuildToolbarDefinition();

            MouseDown += OnMouseDownHandler;
            MouseMove += OnMouseMoveHandler;
            MouseUp += OnMouseUpHandler;
            MouseDoubleClick += OnMouseDoubleClickHandler;
            KeyDown += OnKeyDownHandler;
        }

        private void BuildToolbarDefinition()
        {
            _toolbarButtons.Clear();
            _toolbarButtons.Add(new ToolbarButton { Id = "long", Label = "长截屏", Tooltip = "滚动长截屏 (L)", IconTint = Color.FromArgb(52, 211, 153) });
            _toolbarButtons.Add(new ToolbarButton { Id = "ocr", Label = "文字", Tooltip = "图上划词复制 (O)", IconTint = Color.FromArgb(56, 189, 248) });
            _toolbarButtons.Add(new ToolbarButton { Id = "translate", Label = "翻译", Tooltip = "一键翻译图片 (T)", IconTint = Color.FromArgb(167, 139, 250) });

            _toolbarButtons.Add(new ToolbarButton { Id = "rect", Label = "框选", Tooltip = "矩形标注", DividerBefore = true });
            _toolbarButtons.Add(new ToolbarButton { Id = "arrow", Label = "箭头", Tooltip = "箭头标注" });
            _toolbarButtons.Add(new ToolbarButton { Id = "pen", Label = "画笔", Tooltip = "自由画笔" });
            _toolbarButtons.Add(new ToolbarButton { Id = "mosaic", Label = "马赛克", Tooltip = "局部打码" });
            _toolbarButtons.Add(new ToolbarButton { Id = "undo", Label = "撤销", Tooltip = "撤销标注 (Ctrl+Z)" });

            _toolbarButtons.Add(new ToolbarButton { Id = "pin", Label = "贴图", Tooltip = "置顶贴图 (P)", DividerBefore = true, IconTint = Color.FromArgb(56, 189, 248) });
            _toolbarButtons.Add(new ToolbarButton { Id = "livepin", Label = "活体", Tooltip = "活体实时贴图 (V)", IconTint = Color.FromArgb(52, 211, 153) });
            _toolbarButtons.Add(new ToolbarButton { Id = "save", Label = "保存", Tooltip = "保存为图片 (Ctrl+S)" });
            _toolbarButtons.Add(new ToolbarButton { Id = "cancel", Label = "取消", Tooltip = "取消 (Esc)" });
            _toolbarButtons.Add(new ToolbarButton { Id = "copy", Label = "复制", Tooltip = "复制到剪贴板 (Enter)", Accent = true });
        }

        private void LayoutToolbar()
        {
            if (!_hasSelection || _selection.Width < 4 || _selection.Height < 4)
            {
                _toolbarRect = Rectangle.Empty;
                return;
            }

            const int padX = 7;
            const int btnW = 32;
            const int btnH = 30;
            const int gap = 3;
            const int divW = 10;

            int totalW = padX * 2;
            for (int i = 0; i < _toolbarButtons.Count; i++)
            {
                if (_toolbarButtons[i].DividerBefore) totalW += divW;
                totalW += btnW;
                if (i < _toolbarButtons.Count - 1) totalW += gap;
            }
            int barH = btnH + 10;

            int x = _selection.Right - totalW;
            int y = _selection.Bottom + 10;

            Screen scr = Screen.FromPoint(new Point(_virtualBounds.X + _selection.X + _selection.Width / 2,
                                                    _virtualBounds.Y + _selection.Y + _selection.Height / 2));
            Rectangle localScr = new Rectangle(scr.Bounds.X - _virtualBounds.X, scr.Bounds.Y - _virtualBounds.Y,
                                               scr.Bounds.Width, scr.Bounds.Height);

            if (x < localScr.Left + 8) x = localScr.Left + 8;
            if (x + totalW > localScr.Right - 8) x = localScr.Right - 8 - totalW;
            if (y + barH > localScr.Bottom - 8)
            {
                y = _selection.Top - barH - 10;
                if (y < localScr.Top + 8)
                {
                    y = _selection.Bottom - barH - 10;
                }
            }

            _toolbarRect = new Rectangle(x, y, totalW, barH);
            int cx = x + padX;
            int cy = y + 5;
            for (int i = 0; i < _toolbarButtons.Count; i++)
            {
                ToolbarButton btn = _toolbarButtons[i];
                if (btn.DividerBefore) cx += divW;
                btn.Bounds = new Rectangle(cx, cy, btnW, btnH);
                cx += btnW + gap;
            }

            LayoutAnnotationSubBar(localScr);
        }

        private void LayoutAnnotationSubBar(Rectangle localScr)
        {
            if (_activeTool == AnnotTool.None || _toolbarRect.IsEmpty)
            {
                _subBarRect = Rectangle.Empty;
                return;
            }

            const int subW = 228;
            const int subH = 34;
            int sx = _toolbarRect.Left + (_toolbarRect.Width - subW) / 2;
            sx = Math.Max(localScr.Left + 8, Math.Min(localScr.Right - subW - 8, sx));
            int sy = _toolbarRect.Bottom + 6;
            if (sy + subH > localScr.Bottom - 8) sy = _toolbarRect.Top - subH - 6;

            _subBarRect = new Rectangle(sx, sy, subW, subH);
            int cx = sx + 12;
            int cy = sy + subH / 2;
            for (int i = 0; i < 3; i++)
            {
                _sizeDotRects[i] = new Rectangle(cx, cy - 11, 22, 22);
                cx += 24;
            }
            cx += 14; // divider gap
            for (int i = 0; i < _paletteColors.Length; i++)
            {
                _colorDotRects[i] = new Rectangle(cx, cy - 11, 22, 22);
                cx += 25;
            }
        }

        private void OnMouseDownHandler(object sender, MouseEventArgs e)
        {
            _cursorPt = e.Location;

            if (e.Button == MouseButtons.Right)
            {
                if (_hasSelection)
                {
                    // Right-click resets selection first (classic PixPin/Snipaste UX)
                    _hasSelection = false;
                    _selection = Rectangle.Empty;
                    _activeTool = AnnotTool.None;
                    _annotations.Clear();
                    ResetOcrOverlayState();
                    _toolbarRect = Rectangle.Empty;
                    Cursor = Cursors.Cross;
                    Invalidate();
                }
                else
                {
                    Outcome = CaptureOutcome.Cancelled;
                    Close();
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            // Check inline OCR copy pill click first
            if (_ocrMode && !_ocrCopyPillRect.IsEmpty && _ocrCopyPillRect.Contains(e.Location))
            {
                if (_ocrCopyBtnRect.Contains(e.Location))
                {
                    CopyOcrSelectionAndClose(false);
                    return;
                }
                if (_ocrMergeBtnRect.Contains(e.Location))
                {
                    CopyOcrSelectionAndClose(true);
                    return;
                }
                return;
            }

            // Check annotation sub-bar click (stroke thickness & color swatches)
            if (_hasSelection && !_subBarRect.IsEmpty && _subBarRect.Contains(e.Location))
            {
                for (int i = 0; i < _sizeDotRects.Length; i++)
                {
                    if (_sizeDotRects[i].Contains(e.Location))
                    {
                        _annotThickness = _strokeSizes[i];
                        Invalidate();
                        return;
                    }
                }
                for (int i = 0; i < _colorDotRects.Length; i++)
                {
                    if (_colorDotRects[i].Contains(e.Location))
                    {
                        _annotColor = _paletteColors[i];
                        Invalidate();
                        return;
                    }
                }
                return;
            }

            // Check toolbar click first
            if (_hasSelection && _toolbarRect.Contains(e.Location))
            {
                foreach (ToolbarButton btn in _toolbarButtons)
                {
                    if (btn.Bounds.Contains(e.Location))
                    {
                        ExecuteToolbarAction(btn.Id);
                        return;
                    }
                }
                return;
            }

            if (!_hasSelection)
            {
                _isSelecting = true;
                _anchorPt = e.Location;
                _selection = new Rectangle(e.Location, Size.Empty);
                Invalidate();
                return;
            }

            // Direct on-image OCR text selection inside selection box
            if (_ocrMode && _ocrSelector != null && _ocrSelector.HasText && _selection.Contains(e.Location))
            {
                PointF relPt = new PointF(e.X - _selection.X, e.Y - _selection.Y);
                if (_ocrSelector.IsPointOnText(relPt, 6f, 5f))
                {
                    _selectingOcrText = true;
                    _ocrSelector.BeginSelectionAt(relPt);
                    _ocrCopyPillRect = Rectangle.Empty;
                    Cursor = Cursors.IBeam;
                    Invalidate();
                    return;
                }
                if (_ocrSelector.HasSelection)
                {
                    _ocrSelector.ClearSelection();
                    _ocrCopyPillRect = Rectangle.Empty;
                    Invalidate();
                }
            }

            // If an annotation tool is active and click is inside selection, draw annotation
            if (_activeTool != AnnotTool.None && _selection.Contains(e.Location))
            {
                _currentAnnot = new AnnotationItem
                {
                    Tool = _activeTool,
                    Color = _annotColor,
                    Thickness = _activeTool == AnnotTool.Mosaic ? (_annotThickness * 4.5f) : _annotThickness,
                    Start = e.Location,
                    End = e.Location,
                    Points = (_activeTool == AnnotTool.Pen || _activeTool == AnnotTool.Mosaic)
                        ? new List<Point> { e.Location }
                        : null
                };
                Invalidate();
                return;
            }

            // Otherwise check resize handles or move
            int handle = HitTestHandle(e.Location);
            if (handle >= 0)
            {
                _dragHandle = handle;
                _dragInitRect = _selection;
                _dragInitCursor = e.Location;
                return;
            }

            if (_selection.Contains(e.Location))
            {
                _dragHandle = 8; // Move
                _dragInitRect = _selection;
                _dragInitCursor = e.Location;
                Cursor = Cursors.SizeAll;
            }
        }

        private void OnMouseMoveHandler(object sender, MouseEventArgs e)
        {
            _cursorPt = e.Location;

            if (_selectingOcrText && _ocrSelector != null)
            {
                Point clamped = ClampPoint(e.Location, _selection);
                _ocrSelector.UpdateSelectionTo(new PointF(clamped.X - _selection.X, clamped.Y - _selection.Y));
                Invalidate();
                return;
            }

            if (_isSelecting)
            {
                _selection = NormalizeRect(_anchorPt, e.Location);
                Invalidate();
                return;
            }

            if (_currentAnnot != null)
            {
                Point clamped = ClampPoint(e.Location, _selection);
                _currentAnnot.End = clamped;
                if (_currentAnnot.Points != null)
                {
                    Point last = _currentAnnot.Points[_currentAnnot.Points.Count - 1];
                    if (Math.Abs(clamped.X - last.X) + Math.Abs(clamped.Y - last.Y) >= 3)
                    {
                        _currentAnnot.Points.Add(clamped);
                    }
                }
                Invalidate();
                return;
            }

            if (_dragHandle >= 0)
            {
                int dx = e.X - _dragInitCursor.X;
                int dy = e.Y - _dragInitCursor.Y;
                if (_dragHandle == 8)
                {
                    int nx = Math.Max(0, Math.Min(ClientSize.Width - _dragInitRect.Width, _dragInitRect.X + dx));
                    int ny = Math.Max(0, Math.Min(ClientSize.Height - _dragInitRect.Height, _dragInitRect.Y + dy));
                    _selection = new Rectangle(nx, ny, _dragInitRect.Width, _dragInitRect.Height);
                }
                else
                {
                    _selection = ResizeSelection(_dragInitRect, _dragHandle, dx, dy);
                }
                if (_ocrMode) ResetOcrOverlayState();
                LayoutToolbar();
                Invalidate();
                return;
            }

            // Hover state
            string nextHover = null;
            int nextOcrPillHover = 0;
            if (_ocrMode && !_ocrCopyPillRect.IsEmpty && _ocrCopyPillRect.Contains(e.Location))
            {
                Cursor = Cursors.Hand;
                if (_ocrCopyBtnRect.Contains(e.Location)) nextOcrPillHover = 1;
                else if (_ocrMergeBtnRect.Contains(e.Location)) nextOcrPillHover = 2;
            }
            else if (_hasSelection && !_subBarRect.IsEmpty && _subBarRect.Contains(e.Location))
            {
                Cursor = Cursors.Hand;
            }
            else if (_hasSelection && _toolbarRect.Contains(e.Location))
            {
                Cursor = Cursors.Hand;
                foreach (ToolbarButton btn in _toolbarButtons)
                {
                    if (btn.Bounds.Contains(e.Location)) { nextHover = btn.Id; break; }
                }
            }
            else if (_hasSelection)
            {
                int h = HitTestHandle(e.Location);
                if (h >= 0) Cursor = CursorForHandle(h);
                else if (_ocrMode && _ocrSelector != null && _ocrSelector.HasText && _selection.Contains(e.Location)
                         && _ocrSelector.IsPointOnText(new PointF(e.X - _selection.X, e.Y - _selection.Y), 6f, 5f))
                {
                    Cursor = Cursors.IBeam;
                }
                else if (_activeTool != AnnotTool.None && _selection.Contains(e.Location)) Cursor = Cursors.Cross;
                else if (_selection.Contains(e.Location)) Cursor = Cursors.SizeAll;
                else Cursor = Cursors.Default;
            }
            else
            {
                Cursor = Cursors.Cross;
                Invalidate(); // Update magnifier loupe
            }

            if (nextHover != _hoverButtonId || nextOcrPillHover != _hoverOcrPillBtn)
            {
                _hoverButtonId = nextHover;
                _hoverOcrPillBtn = nextOcrPillHover;
                Invalidate();
            }
        }

        private void OnMouseUpHandler(object sender, MouseEventArgs e)
        {
            if (_selectingOcrText)
            {
                _selectingOcrText = false;
                LayoutOcrCopyPill();
                Invalidate();
                return;
            }

            if (_isSelecting)
            {
                _isSelecting = false;
                _selection = NormalizeRect(_anchorPt, e.Location);
                if (_selection.Width >= 10 && _selection.Height >= 10)
                {
                    _hasSelection = true;
                    if (_captureMode == CaptureMode.DirectPin)
                    {
                        ExecuteToolbarAction("pin");
                        return;
                    }
                    if (_captureMode == CaptureMode.DirectLivePin)
                    {
                        ExecuteToolbarAction("livepin");
                        return;
                    }
                    if (_captureMode == CaptureMode.DirectLong)
                    {
                        StartLongCaptureAction();
                        return;
                    }
                    if (_captureMode == CaptureMode.DirectTranslate)
                    {
                        ExecuteToolbarAction("translate");
                        return;
                    }
                    LayoutToolbar();
                    if (_captureMode == CaptureMode.DirectOcr)
                    {
                        EnterInlineOcrMode();
                    }
                }
                else
                {
                    _selection = Rectangle.Empty;
                    _hasSelection = false;
                }
                Invalidate();
                return;
            }

            if (_currentAnnot != null)
            {
                _annotations.Add(_currentAnnot);
                _currentAnnot = null;
                Invalidate();
                return;
            }

            if (_dragHandle >= 0)
            {
                _dragHandle = -1;
                LayoutToolbar();
                Invalidate();
            }
        }

        private void OnMouseDoubleClickHandler(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !_hasSelection || !_selection.Contains(e.Location)) return;

            if (_ocrMode && _ocrSelector != null && _ocrSelector.HasText)
            {
                PointF relPt = new PointF(e.X - _selection.X, e.Y - _selection.Y);
                if (_ocrSelector.SelectLineAt(relPt))
                {
                    LayoutOcrCopyPill();
                    Invalidate();
                    return;
                }
            }

            if (_activeTool == AnnotTool.None && !_ocrMode)
            {
                ExecuteToolbarAction("copy");
            }
        }

        private void OnKeyDownHandler(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (_ocrMode && _ocrSelector != null && _ocrSelector.HasSelection)
                {
                    _ocrSelector.ClearSelection();
                    _ocrCopyPillRect = Rectangle.Empty;
                    Invalidate();
                    return;
                }
                Outcome = CaptureOutcome.Cancelled;
                Close();
            }
            else if (e.Control && e.KeyCode == Keys.C && _ocrMode && _ocrSelector != null && _ocrSelector.HasSelection)
            {
                CopyOcrSelectionAndClose(false);
            }
            else if (e.Control && e.KeyCode == Keys.A && _ocrMode && _ocrSelector != null && _ocrSelector.HasText)
            {
                _ocrSelector.SelectAll();
                LayoutOcrCopyPill();
                Invalidate();
            }
            else if (e.KeyCode == Keys.Enter && _hasSelection)
            {
                if (_ocrMode && _ocrSelector != null && _ocrSelector.HasSelection)
                {
                    CopyOcrSelectionAndClose(false);
                }
                else
                {
                    ExecuteToolbarAction("copy");
                }
            }
            else if (e.Control && e.KeyCode == Keys.Z && _annotations.Count > 0)
            {
                _annotations.RemoveAt(_annotations.Count - 1);
                Invalidate();
            }
            else if (e.Control && e.KeyCode == Keys.S && _hasSelection)
            {
                ExecuteToolbarAction("save");
            }
            else if (e.KeyCode == Keys.L && _hasSelection)
            {
                ExecuteToolbarAction("long");
            }
            else if (e.KeyCode == Keys.P && _hasSelection)
            {
                ExecuteToolbarAction("pin");
            }
            else if (e.KeyCode == Keys.V && _hasSelection)
            {
                ExecuteToolbarAction("livepin");
            }
            else if (e.KeyCode == Keys.O && _hasSelection)
            {
                ExecuteToolbarAction("ocr");
            }
            else if (e.KeyCode == Keys.C && !_hasSelection)
            {
                // Classic PixPin/Snipaste touch: press C over loupe to copy hex pixel color
                if (_cursorPt.X >= 0 && _cursorPt.X < _screenBitmap.Width && _cursorPt.Y >= 0 && _cursorPt.Y < _screenBitmap.Height)
                {
                    Color px = _screenBitmap.GetPixel(_cursorPt.X, _cursorPt.Y);
                    string hex = string.Format("#{0:X2}{1:X2}{2:X2}", px.R, px.G, px.B);
                    try { Clipboard.SetText(hex); } catch { }
                    Outcome = CaptureOutcome.Copied;
                    Close();
                }
            }
            else if (e.KeyCode == Keys.T && _hasSelection)
            {
                ExecuteToolbarAction("translate");
            }
        }

        private void ExecuteToolbarAction(string id)
        {
            switch (id)
            {
                case "long":
                    StartLongCaptureAction();
                    break;
                case "ocr":
                    if (_ocrMode)
                    {
                        ResetOcrOverlayState();
                        Invalidate();
                    }
                    else
                    {
                        EnterInlineOcrMode();
                    }
                    break;
                case "translate":
                    ResultBitmap = RenderCroppedResult();
                    SelectedScreenRect = ToScreenRect(_selection);
                    Outcome = CaptureOutcome.TranslateImage;
                    Close();
                    break;
                case "rect":
                    ResetOcrOverlayState();
                    _activeTool = _activeTool == AnnotTool.Rect ? AnnotTool.None : AnnotTool.Rect;
                    LayoutToolbar();
                    Invalidate();
                    break;
                case "arrow":
                    ResetOcrOverlayState();
                    _activeTool = _activeTool == AnnotTool.Arrow ? AnnotTool.None : AnnotTool.Arrow;
                    LayoutToolbar();
                    Invalidate();
                    break;
                case "pen":
                    ResetOcrOverlayState();
                    _activeTool = _activeTool == AnnotTool.Pen ? AnnotTool.None : AnnotTool.Pen;
                    LayoutToolbar();
                    Invalidate();
                    break;
                case "mosaic":
                    ResetOcrOverlayState();
                    _activeTool = _activeTool == AnnotTool.Mosaic ? AnnotTool.None : AnnotTool.Mosaic;
                    LayoutToolbar();
                    Invalidate();
                    break;
                case "undo":
                    if (_annotations.Count > 0)
                    {
                        _annotations.RemoveAt(_annotations.Count - 1);
                        Invalidate();
                    }
                    break;
                case "pin":
                    ResultBitmap = RenderCroppedResult();
                    SelectedScreenRect = ToScreenRect(_selection);
                    Outcome = CaptureOutcome.PinImage;
                    Close();
                    break;
                case "livepin":
                    SelectedScreenRect = ToScreenRect(_selection);
                    Outcome = CaptureOutcome.LivePinRegion;
                    Close();
                    break;
                case "copy":
                    if (_ocrMode && _ocrSelector != null && _ocrSelector.HasSelection)
                    {
                        CopyOcrSelectionAndClose(false);
                        break;
                    }
                    ResultBitmap = RenderCroppedResult();
                    try { Clipboard.SetImage(ResultBitmap); } catch { }
                    ResultBitmap.Dispose();
                    ResultBitmap = null;
                    Outcome = CaptureOutcome.Copied;
                    Close();
                    break;
                case "save":
                    using (Bitmap bmp = RenderCroppedResult())
                    {
                        TopMost = false;
                        if (PinWindowForm.SaveBitmapDialog(bmp, _config))
                        {
                            Outcome = CaptureOutcome.Saved;
                            Close();
                        }
                        else
                        {
                            TopMost = true;
                        }
                    }
                    break;
                case "cancel":
                    Outcome = CaptureOutcome.Cancelled;
                    Close();
                    break;
            }
        }

        private async void EnterInlineOcrMode()
        {
            if (_ocrLoading) return;
            _activeTool = AnnotTool.None;
            _ocrMode = true;
            _ocrLoading = true;
            _ocrSelector = null;
            _ocrCopyPillRect = Rectangle.Empty;
            _ocrStatusHint = "正在识别选区内文字…";
            Invalidate();

            Rectangle capturedSel = _selection;
            string langTag = _config != null ? _config.OcrLanguageTag : null;
            OcrEngineMode mode = _config != null ? _config.OcrEngine : OcrEngineMode.Auto;
            using (Bitmap crop = RenderCroppedResult())
            {
                OcrOutput output = await OcrService.RecognizeAsync(crop, langTag, mode);
                if (IsDisposed || !_ocrMode || _selection != capturedSel) return;

                _ocrLoading = false;
                if (!string.IsNullOrEmpty(output.ErrorMessage))
                {
                    _ocrStatusHint = output.ErrorMessage;
                }
                else if (output.Lines != null && output.Lines.Count > 0)
                {
                    _ocrSelector = new OcrTextSelector(output.Lines);
                    _ocrStatusHint = string.Format("已识别 {0} 行 · 直接在图上划选文字 (Ctrl+C 复制 / Ctrl+A 全选)", output.LineCount);
                }
                else
                {
                    _ocrStatusHint = "未检测到文字";
                }
                Invalidate();
            }
        }

        private void ResetOcrOverlayState()
        {
            _ocrMode = false;
            _ocrLoading = false;
            _ocrSelector = null;
            _ocrStatusHint = null;
            _selectingOcrText = false;
            _ocrCopyPillRect = Rectangle.Empty;
            _hoverOcrPillBtn = 0;
        }

        private void LayoutOcrCopyPill()
        {
            if (!_ocrMode || _ocrSelector == null || !_ocrSelector.HasSelection)
            {
                _ocrCopyPillRect = Rectangle.Empty;
                return;
            }

            RectangleF b = _ocrSelector.GetSelectionBounds();
            const int pillW = 148;
            const int pillH = 28;
            int px = (int)Math.Round(_selection.X + b.Right - pillW);
            int py = (int)Math.Round(_selection.Y + b.Bottom + 6);

            if (py + pillH > _selection.Bottom - 4) py = (int)Math.Round(_selection.Y + b.Top - pillH - 6);
            if (py < _selection.Top + 4) py = _selection.Top + 4;
            if (px < _selection.Left + 4) px = _selection.Left + 4;
            if (px + pillW > _selection.Right - 4) px = Math.Max(_selection.Left + 4, _selection.Right - pillW - 4);

            _ocrCopyPillRect = new Rectangle(px, py, pillW, pillH);
            _ocrCopyBtnRect = new Rectangle(px + 3, py + 3, 68, pillH - 6);
            _ocrMergeBtnRect = new Rectangle(px + 73, py + 3, 72, pillH - 6);
        }

        private void CopyOcrSelectionAndClose(bool mergeLines)
        {
            if (_ocrSelector == null || !_ocrSelector.HasSelection) return;
            string txt = _ocrSelector.GetSelectedText(mergeLines);
            if (!string.IsNullOrEmpty(txt))
            {
                try { Clipboard.SetText(txt); } catch { }
            }
            Outcome = CaptureOutcome.Copied;
            Close();
        }

        private void StartLongCaptureAction()
        {
            if (_selection.Width < 40 || _selection.Height < 60)
            {
                MessageBox.Show(this, "长截屏选区过小，请框选更大的滚动区域（至少 40×60 像素）。", "LitePin",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SelectedScreenRect = ToScreenRect(_selection);
            Outcome = CaptureOutcome.StartLongCapture;
            Close();
        }

        private Rectangle ToScreenRect(Rectangle clientRect)
        {
            return new Rectangle(
                _virtualBounds.X + clientRect.X,
                _virtualBounds.Y + clientRect.Y,
                clientRect.Width,
                clientRect.Height);
        }

        private Bitmap RenderCroppedResult()
        {
            Bitmap bmp = new Bitmap(_selection.Width, _selection.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.DrawImage(_screenBitmap, new Rectangle(0, 0, _selection.Width, _selection.Height), _selection, GraphicsUnit.Pixel);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(-_selection.X, -_selection.Y);
                foreach (AnnotationItem item in _annotations)
                {
                    DrawAnnotation(g, item);
                }
            }
            return bmp;
        }

        private void DrawAnnotation(Graphics g, AnnotationItem item)
        {
            if (item.Tool == AnnotTool.Mosaic && item.Points != null)
            {
                int block = 10;
                for (int i = 0; i < item.Points.Count; i++)
                {
                    Point p = item.Points[i];
                    int bx = (p.X / block) * block;
                    int by = (p.Y / block) * block;
                    for (int dy = -block; dy <= block; dy += block)
                    {
                        for (int dx = -block; dx <= block; dx += block)
                        {
                            int sx = Math.Max(0, Math.Min(_screenBitmap.Width - 1, bx + dx + block / 2));
                            int sy = Math.Max(0, Math.Min(_screenBitmap.Height - 1, by + dy + block / 2));
                            Color c = _screenBitmap.GetPixel(sx, sy);
                            using (Brush b = new SolidBrush(c))
                            {
                                g.FillRectangle(b, bx + dx, by + dy, block, block);
                            }
                        }
                    }
                }
                return;
            }

            using (Pen pen = new Pen(item.Color, item.Thickness))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (item.Tool == AnnotTool.Rect)
                {
                    Rectangle r = NormalizeRect(item.Start, item.End);
                    if (r.Width > 0 && r.Height > 0) g.DrawRectangle(pen, r);
                }
                else if (item.Tool == AnnotTool.Arrow)
                {
                    pen.CustomEndCap = new AdjustableArrowCap(5.5f, 6.5f, true);
                    g.DrawLine(pen, item.Start, item.End);
                }
                else if (item.Tool == AnnotTool.Pen && item.Points != null && item.Points.Count > 1)
                {
                    g.DrawLines(pen, item.Points.ToArray());
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(_screenBitmap, 0, 0);

            // Dim outside selection
            using (Brush dim = new SolidBrush(Color.FromArgb(125, 0, 0, 0)))
            {
                if (_selection.Width > 0 && _selection.Height > 0)
                {
                    // Four rectangles around selection (faster than Region clipping)
                    g.FillRectangle(dim, 0, 0, ClientSize.Width, _selection.Top);
                    g.FillRectangle(dim, 0, _selection.Bottom, ClientSize.Width, ClientSize.Height - _selection.Bottom);
                    g.FillRectangle(dim, 0, _selection.Top, _selection.Left, _selection.Height);
                    g.FillRectangle(dim, _selection.Right, _selection.Top, ClientSize.Width - _selection.Right, _selection.Height);
                }
                else
                {
                    g.FillRectangle(dim, ClientRectangle);
                }
            }

            if (_selection.Width > 0 && _selection.Height > 0)
            {
                // Draw annotations clipped to selection
                GraphicsState st = g.Save();
                g.SetClip(_selection);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (AnnotationItem item in _annotations) DrawAnnotation(g, item);
                if (_currentAnnot != null) DrawAnnotation(g, _currentAnnot);

                // Draw inline OCR text guides and active selection directly over screenshot
                if (_ocrMode && _ocrSelector != null && _ocrSelector.HasText)
                {
                    using (Brush guideBg = new SolidBrush(Color.FromArgb(24, 56, 189, 248)))
                    using (Pen guideLine = new Pen(Color.FromArgb(120, 56, 189, 248), 1f))
                    {
                        foreach (OcrLineBox line in _ocrSelector.Lines)
                        {
                            RectangleF r = new RectangleF(
                                _selection.X + line.Bounds.X,
                                _selection.Y + line.Bounds.Y,
                                line.Bounds.Width,
                                line.Bounds.Height);
                            g.FillRectangle(guideBg, r);
                            g.DrawLine(guideLine, r.Left, r.Bottom, r.Right, r.Bottom);
                        }
                    }

                    if (_ocrSelector.HasSelection)
                    {
                        using (Brush selBrush = new SolidBrush(Color.FromArgb(105, 37, 150, 255)))
                        using (Pen selEdge = new Pen(Color.FromArgb(185, 56, 189, 248), 1f))
                        {
                            foreach (RectangleF sr in _ocrSelector.GetSelectionRects())
                            {
                                RectangleF r = RectangleF.Inflate(new RectangleF(
                                    _selection.X + sr.X, _selection.Y + sr.Y, sr.Width, sr.Height), 1.5f, 1.5f);
                                g.FillRectangle(selBrush, r);
                                g.DrawRectangle(selEdge, r.X, r.Y, r.Width, r.Height);
                            }
                        }
                    }
                }
                g.Restore(st);

                // Draw inline OCR Copy / Merge-Copy pill next to selection
                if (_ocrMode && !_ocrCopyPillRect.IsEmpty && !_selectingOcrText)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath path = RoundedRect(_ocrCopyPillRect, 6))
                    using (Brush bg = new SolidBrush(UiTheme.PillBg))
                    using (Pen border = new Pen(UiTheme.BarBorder, 1f))
                    {
                        g.FillPath(bg, path);
                        g.DrawPath(border, path);
                    }
                    using (Font f = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular))
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        Color c1 = _hoverOcrPillBtn == 1 ? UiTheme.AccentTealHover : UiTheme.AccentTeal;
                        using (GraphicsPath p1 = RoundedRect(_ocrCopyBtnRect, 4))
                        using (Brush b1 = new SolidBrush(c1))
                        using (Brush w1 = new SolidBrush(Color.White))
                        {
                            g.FillPath(b1, p1);
                            g.DrawString("复制文字", f, w1, _ocrCopyBtnRect, sf);
                        }

                        Color c2 = _hoverOcrPillBtn == 2 ? UiTheme.BgPressed : UiTheme.BgHover;
                        using (GraphicsPath p2 = RoundedRect(_ocrMergeBtnRect, 4))
                        using (Brush b2 = new SolidBrush(c2))
                        using (Brush w2 = new SolidBrush(UiTheme.TextPrimary))
                        {
                            g.FillPath(b2, p2);
                            g.DrawString("合并复制", f, w2, _ocrMergeBtnRect, sf);
                        }
                    }
                }

                // Double-contrast selection border (visible on both light and dark screens)
                Color accent = _captureMode == CaptureMode.DirectLong || _captureMode == CaptureMode.DirectLivePin
                    ? Color.FromArgb(16, 185, 129)
                    : (_captureMode == CaptureMode.DirectTranslate
                        ? Color.FromArgb(139, 92, 246)
                        : (_captureMode == CaptureMode.DirectOcr ? Color.FromArgb(168, 85, 247) : Color.FromArgb(56, 189, 248)));
                using (Pen outerHalo = new Pen(Color.FromArgb(110, 0, 0, 0), 3f))
                using (Pen borderPen = new Pen(accent, 1.5f))
                {
                    g.DrawRectangle(outerHalo, _selection);
                    g.DrawRectangle(borderPen, _selection);
                }

                // Draw 8 refined circular handles with soft drop shadow
                if (_hasSelection)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (Brush hShadow = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
                    using (Brush hb = new SolidBrush(Color.White))
                    using (Pen hp = new Pen(accent, 1.6f))
                    {
                        foreach (Rectangle hr in GetHandleRects())
                        {
                            Rectangle sh = new Rectangle(hr.X, hr.Y + 1, hr.Width, hr.Height);
                            g.FillEllipse(hShadow, sh);
                            g.FillEllipse(hb, hr);
                            g.DrawEllipse(hp, hr);
                        }
                    }
                }

                // Size badge above selection (modern rounded dark pill)
                string modeSuffix = _captureMode == CaptureMode.DirectLong
                    ? "  · 松开开始长截屏"
                    : (_captureMode == CaptureMode.DirectPin
                        ? "  · 松开自动贴图"
                        : (_captureMode == CaptureMode.DirectLivePin
                            ? "  · 松开开启实时活体贴图"
                            : (_captureMode == CaptureMode.DirectTranslate
                                ? "  · 松开翻译图片"
                                : (_captureMode == CaptureMode.DirectOcr && !_ocrMode ? "  · 松开识别文字" : ""))));
                string sizeText = _ocrMode && !string.IsNullOrEmpty(_ocrStatusHint)
                    ? _ocrStatusHint
                    : string.Format("{0} × {1}{2}", _selection.Width, _selection.Height, modeSuffix);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (Font f = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular))
                {
                    SizeF sz = g.MeasureString(sizeText, f);
                    int bx = _selection.Left;
                    int by = _selection.Top - (int)sz.Height - 12;
                    if (by < 6) by = _selection.Top + 8;
                    Rectangle badge = new Rectangle(bx, by, (int)sz.Width + 16, (int)sz.Height + 8);
                    using (GraphicsPath bp = RoundedRect(badge, 6))
                    using (Brush bg = new SolidBrush(UiTheme.PillBg))
                    using (Pen bd = new Pen(UiTheme.BarBorder, 1f))
                    using (Brush fg = new SolidBrush(UiTheme.TextPrimary))
                    {
                        g.FillPath(bg, bp);
                        g.DrawPath(bd, bp);
                        g.DrawString(sizeText, f, fg, badge.X + 8, badge.Y + 4);
                    }
                }
            }

            // Draw magnifier loupe while selecting or before selection
            if (!_hasSelection)
            {
                DrawLoupe(g, _cursorPt);
            }

            // Draw floating toolbar
            if (_hasSelection && !_toolbarRect.IsEmpty)
            {
                DrawToolbar(g);
            }
        }

        private void DrawLoupe(Graphics g, Point pt)
        {
            const int sampleRadius = 12;
            const int zoom = 5;
            int boxW = (sampleRadius * 2 + 1) * zoom;
            int boxH = boxW;
            int panelH = boxH + 44;

            int lx = pt.X + 20;
            int ly = pt.Y + 24;
            if (lx + boxW + 12 > ClientSize.Width) lx = pt.X - boxW - 22;
            if (ly + panelH + 12 > ClientSize.Height) ly = pt.Y - panelH - 22;
            if (lx < 6) lx = 6;
            if (ly < 6) ly = 6;

            Rectangle panel = new Rectangle(lx, ly, boxW + 8, panelH);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // Subtle drop shadow
            using (GraphicsPath sp = RoundedRect(new Rectangle(panel.X + 2, panel.Y + 4, panel.Width, panel.Height), 9))
            using (Brush sb = new SolidBrush(UiTheme.BarShadow))
                g.FillPath(sb, sp);

            using (GraphicsPath pp = RoundedRect(panel, 9))
            using (Brush bg = new SolidBrush(UiTheme.PillBg))
            using (Pen border = new Pen(UiTheme.BarBorder, 1f))
            {
                g.FillPath(bg, pp);
                g.DrawPath(border, pp);
            }

            Rectangle src = new Rectangle(
                Math.Max(0, Math.Min(_screenBitmap.Width - (sampleRadius * 2 + 1), pt.X - sampleRadius)),
                Math.Max(0, Math.Min(_screenBitmap.Height - (sampleRadius * 2 + 1), pt.Y - sampleRadius)),
                sampleRadius * 2 + 1,
                sampleRadius * 2 + 1);
            Rectangle dst = new Rectangle(lx + 4, ly + 4, boxW, boxH);

            GraphicsState st = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_screenBitmap, dst, src, GraphicsUnit.Pixel);
            g.Restore(st);

            // Crosshair in loupe center
            int cx = dst.X + boxW / 2;
            int cy = dst.Y + boxH / 2;
            using (Pen cross = new Pen(Color.FromArgb(190, 56, 189, 248), 1f))
            {
                g.DrawLine(cross, dst.Left, cy, dst.Right, cy);
                g.DrawLine(cross, cx, dst.Top, cx, dst.Bottom);
            }

            Color px = Color.Black;
            if (pt.X >= 0 && pt.X < _screenBitmap.Width && pt.Y >= 0 && pt.Y < _screenBitmap.Height)
                px = _screenBitmap.GetPixel(pt.X, pt.Y);

            // Live color swatch dot + coords
            using (Brush sw = new SolidBrush(px))
            using (Pen swb = new Pen(Color.FromArgb(140, 255, 255, 255), 1f))
            {
                g.FillEllipse(sw, lx + 7, ly + boxH + 9, 9, 9);
                g.DrawEllipse(swb, lx + 7, ly + boxH + 9, 9, 9);
            }

            string info = string.Format("{0},{1} #{2:X2}{3:X2}{4:X2}",
                _virtualBounds.X + pt.X, _virtualBounds.Y + pt.Y, px.R, px.G, px.B);
            string hint = _captureMode == CaptureMode.DirectLong
                ? "框选滚动区域 · Esc取消"
                : (_captureMode == CaptureMode.DirectPin
                    ? "松开即贴图 · Esc取消"
                    : (_captureMode == CaptureMode.DirectLivePin
                        ? "框选实时区域 · Esc取消"
                        : (_captureMode == CaptureMode.DirectTranslate
                            ? "框选翻译区 · Esc取消"
                            : (_captureMode == CaptureMode.DirectOcr ? "框选文字区 · Esc取消" : "拖拽选区 · C复制色值"))));
            using (Font f = new Font("Consolas", 7.8f))
            using (Font hf = new Font("Microsoft YaHei UI", 7.5f))
            using (Brush fg = new SolidBrush(UiTheme.TextPrimary))
            using (Brush sub = new SolidBrush(UiTheme.TextSecondary))
            {
                g.DrawString(info, f, fg, lx + 19, ly + boxH + 7);
                g.DrawString(hint, hf, sub, lx + 7, ly + boxH + 23);
            }
        }

        private void DrawToolbar(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Soft elevation shadow under floating bar
            using (GraphicsPath sh = RoundedRect(new Rectangle(_toolbarRect.X + 1, _toolbarRect.Y + 4, _toolbarRect.Width, _toolbarRect.Height), 10))
            using (Brush sb = new SolidBrush(UiTheme.BarShadow))
                g.FillPath(sb, sh);

            using (GraphicsPath path = RoundedRect(_toolbarRect, 10))
            using (LinearGradientBrush bg = new LinearGradientBrush(_toolbarRect, UiTheme.BarGradTop, UiTheme.BarGradBot, 90f))
            using (Pen border = new Pen(UiTheme.BarBorder, 1f))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }
            if (UiTheme.IsDark)
            {
                using (Pen spec = new Pen(Color.FromArgb(34, 255, 255, 255), 1f))
                    g.DrawLine(spec, _toolbarRect.Left + 10, _toolbarRect.Top + 1, _toolbarRect.Right - 10, _toolbarRect.Top + 1);
            }

            ToolbarButton hoveredBtn = null;
            using (Pen divPen = new Pen(UiTheme.BorderSubtle, 1f))
            {
                for (int i = 0; i < _toolbarButtons.Count; i++)
                {
                    ToolbarButton btn = _toolbarButtons[i];
                    if (btn.DividerBefore)
                    {
                        int dx = btn.Bounds.Left - 5;
                        g.DrawLine(divPen, dx, _toolbarRect.Top + 10, dx, _toolbarRect.Bottom - 10);
                    }

                    bool active = IsButtonActive(btn.Id);
                    bool hovered = btn.Id == _hoverButtonId;
                    if (hovered) hoveredBtn = btn;

                    Color fill = Color.Transparent;
                    Color iconCol = btn.IconTint.IsEmpty ? UiTheme.TextPrimary : btn.IconTint;
                    if (!UiTheme.IsDark && !btn.IconTint.IsEmpty)
                    {
                        // Slightly deeper tints on white toolbar for razor-sharp contrast
                        if (btn.Id == "long" || btn.Id == "livepin") iconCol = UiTheme.AccentTeal;
                        else if (btn.Id == "ocr" || btn.Id == "pin") iconCol = UiTheme.AccentBlue;
                        else if (btn.Id == "translate") iconCol = UiTheme.AccentViolet;
                    }

                    if (btn.Accent)
                    {
                        fill = hovered ? UiTheme.AccentTealHover : UiTheme.AccentTeal;
                        iconCol = Color.White;
                    }
                    else if (active)
                    {
                        fill = UiTheme.AccentBlue;
                        iconCol = Color.White;
                    }
                    else if (hovered)
                    {
                        fill = btn.Id == "cancel" ? UiTheme.AccentDanger : UiTheme.BgHover;
                        iconCol = btn.Id == "cancel" ? Color.White : UiTheme.TextPrimary;
                    }

                    if (fill != Color.Transparent)
                    {
                        using (GraphicsPath bp = RoundedRect(btn.Bounds, 7))
                        using (Brush bb = new SolidBrush(fill))
                        {
                            g.FillPath(bb, bp);
                        }
                    }

                    RectangleF iconBox = new RectangleF(
                        btn.Bounds.X + (btn.Bounds.Width - 16f) * 0.5f,
                        btn.Bounds.Y + (btn.Bounds.Height - 16f) * 0.5f,
                        16f, 16f);
                    UiTheme.DrawVectorIcon(g, btn.Id, iconBox, iconCol);
                }
            }

            // Sleek floating annotation color & stroke thickness sub-bar
            if (_activeTool != AnnotTool.None && !_subBarRect.IsEmpty)
            {
                using (GraphicsPath sh = RoundedRect(new Rectangle(_subBarRect.X + 1, _subBarRect.Y + 3, _subBarRect.Width, _subBarRect.Height), 8))
                using (Brush sb = new SolidBrush(UiTheme.BarShadow))
                    g.FillPath(sb, sh);

                using (GraphicsPath sp = RoundedRect(_subBarRect, 8))
                using (LinearGradientBrush sbg = new LinearGradientBrush(_subBarRect, UiTheme.BarGradTop, UiTheme.BarGradBot, 90f))
                using (Pen sbd = new Pen(UiTheme.BarBorder, 1f))
                {
                    g.FillPath(sbg, sp);
                    g.DrawPath(sbd, sp);
                }

                for (int i = 0; i < _sizeDotRects.Length; i++)
                {
                    Rectangle r = _sizeDotRects[i];
                    bool sel = Math.Abs(_annotThickness - _strokeSizes[i]) < 0.2f;
                    if (sel)
                    {
                        using (Brush hb = new SolidBrush(UiTheme.BgHover))
                            g.FillEllipse(hb, r);
                    }
                    int d = 4 + i * 3;
                    using (Brush db = new SolidBrush(sel ? UiTheme.AccentBlue : UiTheme.TextSecondary))
                        g.FillEllipse(db, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                }

                int divX = _sizeDotRects[2].Right + 7;
                using (Pen dp = new Pen(UiTheme.BorderSubtle, 1f))
                    g.DrawLine(dp, divX, _subBarRect.Top + 8, divX, _subBarRect.Bottom - 8);

                for (int i = 0; i < _paletteColors.Length; i++)
                {
                    Rectangle r = _colorDotRects[i];
                    bool sel = (_annotColor == _paletteColors[i]);
                    int d = 14;
                    Rectangle dot = new Rectangle(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                    if (sel)
                    {
                        using (Pen ring = new Pen(UiTheme.IsDark ? Color.White : UiTheme.TextPrimary, 1.8f))
                            g.DrawEllipse(ring, dot.X - 2, dot.Y - 2, dot.Width + 4, dot.Height + 4);
                    }
                    using (Brush cb = new SolidBrush(_paletteColors[i]))
                        g.FillEllipse(cb, dot);
                    if (!UiTheme.IsDark && i == 4)
                    {
                        using (Pen wb = new Pen(UiTheme.BorderCard, 1f))
                            g.DrawEllipse(wb, dot);
                    }
                }
            }

            // Sleek floating tooltip pill for hovered icon button
            if (hoveredBtn != null && !string.IsNullOrEmpty(hoveredBtn.Tooltip) && (_activeTool == AnnotTool.None || _subBarRect.IsEmpty))
            {
                using (Font tf = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular))
                {
                    SizeF sz = g.MeasureString(hoveredBtn.Tooltip, tf);
                    int tw = (int)Math.Ceiling(sz.Width) + 14;
                    int th = (int)Math.Ceiling(sz.Height) + 8;
                    int tx = hoveredBtn.Bounds.X + (hoveredBtn.Bounds.Width - tw) / 2;
                    int ty = _toolbarRect.Bottom + 6;
                    if (ty + th > ClientSize.Height - 6) ty = _toolbarRect.Top - th - 6;
                    tx = Math.Max(6, Math.Min(ClientSize.Width - tw - 6, tx));

                    Rectangle tipRect = new Rectangle(tx, ty, tw, th);
                    using (GraphicsPath tp = RoundedRect(tipRect, 6))
                    using (Brush tbg = new SolidBrush(UiTheme.PillBg))
                    using (Pen tbd = new Pen(UiTheme.BarBorder, 1f))
                    using (Brush tfg = new SolidBrush(UiTheme.TextPrimary))
                    {
                        g.FillPath(tbg, tp);
                        g.DrawPath(tbd, tp);
                        g.DrawString(hoveredBtn.Tooltip, tf, tfg, tx + 7, ty + 4);
                    }
                }
            }
        }

        private bool IsButtonActive(string id)
        {
            if (id == "ocr") return _ocrMode;
            if (id == "rect") return _activeTool == AnnotTool.Rect;
            if (id == "arrow") return _activeTool == AnnotTool.Arrow;
            if (id == "pen") return _activeTool == AnnotTool.Pen;
            if (id == "mosaic") return _activeTool == AnnotTool.Mosaic;
            return false;
        }

        private Rectangle[] GetHandleRects()
        {
            int s = 8;
            int hs = s / 2;
            int l = _selection.Left, r = _selection.Right, t = _selection.Top, b = _selection.Bottom;
            int mx = (l + r) / 2, my = (t + b) / 2;
            return new[]
            {
                new Rectangle(l - hs, t - hs, s, s),  // 0 TL
                new Rectangle(mx - hs, t - hs, s, s), // 1 T
                new Rectangle(r - hs, t - hs, s, s),  // 2 TR
                new Rectangle(r - hs, my - hs, s, s), // 3 R
                new Rectangle(r - hs, b - hs, s, s),  // 4 BR
                new Rectangle(mx - hs, b - hs, s, s), // 5 B
                new Rectangle(l - hs, b - hs, s, s),  // 6 BL
                new Rectangle(l - hs, my - hs, s, s), // 7 L
            };
        }

        private int HitTestHandle(Point pt)
        {
            Rectangle[] handles = GetHandleRects();
            for (int i = 0; i < handles.Length; i++)
            {
                Rectangle hit = Rectangle.Inflate(handles[i], 4, 4);
                if (hit.Contains(pt)) return i;
            }
            return -1;
        }

        private static Cursor CursorForHandle(int handle)
        {
            switch (handle)
            {
                case 0: case 4: return Cursors.SizeNWSE;
                case 2: case 6: return Cursors.SizeNESW;
                case 1: case 5: return Cursors.SizeNS;
                case 3: case 7: return Cursors.SizeWE;
                default: return Cursors.Default;
            }
        }

        private Rectangle ResizeSelection(Rectangle init, int handle, int dx, int dy)
        {
            int l = init.Left, t = init.Top, r = init.Right, b = init.Bottom;
            if (handle == 0 || handle == 6 || handle == 7) l += dx;
            if (handle == 2 || handle == 3 || handle == 4) r += dx;
            if (handle == 0 || handle == 1 || handle == 2) t += dy;
            if (handle == 4 || handle == 5 || handle == 6) b += dy;

            int minS = 12;
            if (r - l < minS)
            {
                if (handle == 0 || handle == 6 || handle == 7) l = r - minS;
                else r = l + minS;
            }
            if (b - t < minS)
            {
                if (handle == 0 || handle == 1 || handle == 2) t = b - minS;
                else b = t + minS;
            }

            l = Math.Max(0, l);
            t = Math.Max(0, t);
            r = Math.Min(ClientSize.Width, r);
            b = Math.Min(ClientSize.Height, b);
            return Rectangle.FromLTRB(l, t, r, b);
        }

        private static Rectangle NormalizeRect(Point a, Point b)
        {
            int x = Math.Min(a.X, b.X);
            int y = Math.Min(a.Y, b.Y);
            int w = Math.Abs(a.X - b.X);
            int h = Math.Abs(a.Y - b.Y);
            return new Rectangle(x, y, w, h);
        }

        private static Point ClampPoint(Point pt, Rectangle rect)
        {
            return new Point(
                Math.Max(rect.Left, Math.Min(rect.Right - 1, pt.X)),
                Math.Max(rect.Top, Math.Min(rect.Bottom - 1, pt.Y)));
        }

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
