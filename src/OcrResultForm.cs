using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace LitePin
{
    /// <summary>
    /// Sleek dark floating window displaying OCR recognition results with one-click copy,
    /// paragraph line-merging, and instant language switching.
    /// </summary>
    internal sealed class OcrResultForm : Form
    {
        private readonly Bitmap _sourceImage;
        private readonly AppConfig _config;
        private string _rawText = "";
        private bool _linesMerged;
        private bool _isRunning;

        private float _dpiScale = 1.0f;
        private TextBox _textBox;
        private ComboBox _langCombo;
        private Label _statusLabel;
        private ModernButton _btnCopy;
        private ModernButton _btnMerge;
        private ModernButton _btnClose;

        public OcrResultForm(Bitmap sourceImage, Point initialLocation, AppConfig config)
        {
            if (sourceImage == null) throw new ArgumentNullException("sourceImage");
            _sourceImage = sourceImage;
            _config = config;

            Text = "LitePin · 文字识别 (OCR)";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            BackColor = UiTheme.BgBase;
            ForeColor = UiTheme.TextPrimary;
            UiTheme.ApplyModernChrome(this);

            using (Graphics g = CreateGraphics())
            {
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);
            }
            Size = new Size(S(480), S(380));

            Screen scr = Screen.FromPoint(initialLocation);
            Rectangle wa = scr.WorkingArea;
            int x = Math.Max(wa.Left + 10, Math.Min(initialLocation.X, wa.Right - Width - 10));
            int y = Math.Max(wa.Top + 10, Math.Min(initialLocation.Y, wa.Bottom - Height - 10));
            Location = new Point(x, y);

            BuildUi();
            PopulateLanguages();

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) Close();
                else if (e.Control && e.Shift && e.KeyCode == Keys.C) CopyAll();
            };

            Shown += (s, e) => RunOcrAsync();
        }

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
            Panel header = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(44),
                BackColor = UiTheme.BgHeader
            };
            AttachDrag(header);

            Label title = new Label
            {
                Text = "文字识别 (OCR)",
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = UiTheme.TextPrimary,
                Location = new Point(S(14), S(12)),
                AutoSize = true,
                Cursor = Cursors.SizeAll
            };
            AttachDrag(title);
            header.Controls.Add(title);

            _langCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = UiTheme.BgElevated,
                ForeColor = UiTheme.TextPrimary,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Location = new Point(S(150), S(9)),
                Width = S(245)
            };
            _langCombo.SelectedIndexChanged += (s, e) =>
            {
                if (!Visible || _isRunning) return;
                OcrLanguageOption opt = _langCombo.SelectedItem as OcrLanguageOption;
                if (opt != null && _config != null)
                {
                    _config.OcrLanguageTag = opt.Tag;
                    _config.Save();
                }
                RunOcrAsync();
            };
            header.Controls.Add(_langCombo);

            _btnClose = new ModernButton
            {
                IconId = "cancel",
                Variant = ButtonVariant.Ghost,
                CornerRadius = 6,
                Size = new Size(S(32), S(32)),
                Location = new Point(Width - S(40), S(6))
            };
            _btnClose.Click += (s, e) => Close();
            header.Controls.Add(_btnClose);

            Panel footer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = S(50),
                BackColor = UiTheme.BgHeader
            };

            _statusLabel = new Label
            {
                Text = "正在识别文字…",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = UiTheme.TextSecondary,
                Location = new Point(S(14), S(16)),
                Size = new Size(S(240), S(20))
            };
            footer.Controls.Add(_statusLabel);

            _btnMerge = MakeButton("合并换行", new Rectangle(Width - S(204), S(9), S(90), S(32)), ButtonVariant.Secondary);
            _btnMerge.Click += (s, e) => ToggleMergeLines();
            footer.Controls.Add(_btnMerge);

            _btnCopy = MakeButton("复制全部", new Rectangle(Width - S(106), S(9), S(92), S(32)), ButtonVariant.Success);
            _btnCopy.Click += (s, e) => CopyAll();
            footer.Controls.Add(_btnCopy);

            _textBox = new TextBox
            {
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                Font = new Font("Microsoft YaHei UI", 10f)
            };
            ModernInputHost editorHost = new ModernInputHost(_textBox, S(10), S(8))
            {
                Location = new Point(S(14), S(54)),
                Size = new Size(Width - S(28), Height - header.Height - footer.Height - S(20))
            };

            Controls.Add(editorHost);
            Controls.Add(header);
            Controls.Add(footer);
        }

        private static ModernButton MakeButton(string text, Rectangle bounds, ButtonVariant variant)
        {
            return new ModernButton
            {
                Text = text,
                Bounds = bounds,
                Variant = variant,
                CornerRadius = 7
            };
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

        private void PopulateLanguages()
        {
            List<OcrLanguageOption> langs = OcrService.GetAvailableLanguages();
            _langCombo.Items.Clear();
            foreach (OcrLanguageOption opt in langs)
            {
                _langCombo.Items.Add(opt);
            }

            string preferred = (_config != null && !string.IsNullOrEmpty(_config.OcrLanguageTag))
                ? _config.OcrLanguageTag
                : OcrService.PickDefaultLanguageTag();

            int selectIdx = 0;
            if (!string.IsNullOrEmpty(preferred))
            {
                for (int i = 0; i < langs.Count; i++)
                {
                    if (langs[i].Tag.Equals(preferred, StringComparison.OrdinalIgnoreCase))
                    {
                        selectIdx = i;
                        break;
                    }
                }
            }
            if (_langCombo.Items.Count > 0)
            {
                _langCombo.SelectedIndex = selectIdx;
            }
        }

        private async void RunOcrAsync()
        {
            if (_isRunning || IsDisposed) return;
            _isRunning = true;
            _statusLabel.Text = "正在识别文字…";
            _statusLabel.ForeColor = Color.FromArgb(56, 189, 248);
            _textBox.Text = "";
            _btnCopy.Enabled = false;
            _btnMerge.Enabled = false;

            OcrLanguageOption opt = _langCombo.SelectedItem as OcrLanguageOption;
            string tag = opt != null ? opt.Tag : (_config != null ? _config.OcrLanguageTag : null);
            OcrEngineMode mode = _config != null ? _config.OcrEngine : OcrEngineMode.Auto;

            OcrOutput output = await OcrService.RecognizeAsync(_sourceImage, tag, mode);
            if (IsDisposed) return;

            _isRunning = false;
            _btnCopy.Enabled = true;
            _btnMerge.Enabled = true;

            if (!string.IsNullOrEmpty(output.ErrorMessage))
            {
                _rawText = "";
                _textBox.Text = output.ErrorMessage;
                _statusLabel.Text = "识别失败";
                _statusLabel.ForeColor = Color.FromArgb(248, 113, 113);
                return;
            }

            _rawText = output.Text ?? "";
            _linesMerged = false;
            _btnMerge.Text = "合并换行";
            _textBox.Text = _rawText;

            if (_rawText.Length == 0)
            {
                _statusLabel.Text = "未检测到文字（可尝试切换识别语言）";
                _statusLabel.ForeColor = Color.FromArgb(245, 158, 11);
            }
            else
            {
                string chunkNote = output.ChunkCount > 1 ? string.Format(" · {0} 段", output.ChunkCount) : "";
                _statusLabel.Text = string.Format("识别完成：{0} 行 / {1} 字{2}", output.LineCount, _rawText.Length, chunkNote);
                _statusLabel.ForeColor = Color.FromArgb(110, 231, 183);
            }
        }

        private void ToggleMergeLines()
        {
            if (string.IsNullOrEmpty(_rawText)) return;
            _linesMerged = !_linesMerged;
            if (_linesMerged)
            {
                _textBox.Text = MergeParagraphLines(_rawText);
                _btnMerge.Text = "还原换行";
            }
            else
            {
                _textBox.Text = _rawText;
                _btnMerge.Text = "合并换行";
            }
        }

        private static string MergeParagraphLines(string text)
        {
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (sb.Length > 0)
                {
                    char prevEnd = sb[sb.Length - 1];
                    char nextStart = line[0];
                    bool isCjk = (prevEnd >= 0x4E00 && prevEnd <= 0x9FFF) || (nextStart >= 0x4E00 && nextStart <= 0x9FFF);
                    if (!isCjk) sb.Append(' ');
                }
                sb.Append(line);
            }
            return sb.ToString();
        }

        private void CopyAll()
        {
            string txt = _textBox.Text;
            if (string.IsNullOrEmpty(txt)) return;
            try
            {
                Clipboard.SetText(txt);
                _statusLabel.Text = "已复制全部文字到剪贴板 ✓";
                _statusLabel.ForeColor = Color.FromArgb(110, 231, 183);
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen border = new Pen(Color.FromArgb(70, 82, 100), 1f))
            {
                e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _sourceImage != null)
            {
                _sourceImage.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
