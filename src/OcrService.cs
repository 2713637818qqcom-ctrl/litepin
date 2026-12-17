using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace LitePin
{
    internal sealed class OcrLanguageOption
    {
        public string Tag { get; set; }
        public string DisplayName { get; set; }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    internal sealed class OcrWordBox
    {
        public string Text;
        public RectangleF Bounds; // Original source-image pixel coordinates
        public int LineIndex;
        public int GlobalIndex;
        public bool HasExplicitSpacing;
        public bool SpaceBefore;
    }

    internal sealed class OcrLineBox
    {
        public string Text;
        public RectangleF Bounds; // Original source-image pixel coordinates
        public List<OcrWordBox> Words = new List<OcrWordBox>();
    }

    internal sealed class OcrOutput
    {
        public string Text { get; set; }
        public string LanguageTag { get; set; }
        public string LanguageDisplayName { get; set; }
        public string EngineName { get; set; }
        public int LineCount { get; set; }
        public int ChunkCount { get; set; }
        public string ErrorMessage { get; set; }
        public List<OcrLineBox> Lines { get; set; }
    }

    /// <summary>
    /// Interactive reading-order text hit-testing, drag selection, highlight merging,
    /// and smart CJK/English text extraction directly over an image.
    /// </summary>
    internal sealed class OcrTextSelector
    {
        private readonly List<OcrLineBox> _lines;
        private readonly List<OcrWordBox> _words = new List<OcrWordBox>();

        private int _anchorIndex = -1;
        private int _focusIndex = -1;

        public bool HasText { get { return _words.Count > 0; } }
        public bool HasSelection { get { return _anchorIndex >= 0 && _focusIndex >= 0; } }
        public int LineCount { get { return _lines.Count; } }
        public IList<OcrLineBox> Lines { get { return _lines; } }

        public OcrTextSelector(List<OcrLineBox> lines)
        {
            _lines = lines ?? new List<OcrLineBox>();
            // Sort lines in natural top-to-bottom, left-to-right reading order
            _lines.Sort((a, b) =>
            {
                float cyA = a.Bounds.Top + a.Bounds.Height * 0.5f;
                float cyB = b.Bounds.Top + b.Bounds.Height * 0.5f;
                float tol = Math.Min(a.Bounds.Height, b.Bounds.Height) * 0.45f;
                if (Math.Abs(cyA - cyB) <= tol)
                {
                    return a.Bounds.Left.CompareTo(b.Bounds.Left);
                }
                return a.Bounds.Top.CompareTo(b.Bounds.Top);
            });

            int gIdx = 0;
            for (int li = 0; li < _lines.Count; li++)
            {
                OcrLineBox line = _lines[li];
                for (int wi = 0; wi < line.Words.Count; wi++)
                {
                    OcrWordBox w = line.Words[wi];
                    w.LineIndex = li;
                    w.GlobalIndex = gIdx++;
                    _words.Add(w);
                }
            }
        }

        /// <summary>
        /// Returns the word index under the cursor (with a slight padding so hovering between adjacent chars feels seamless),
        /// or -1 if the cursor is over empty space.
        /// </summary>
        public int HitTestWord(PointF imgPt, float padX, float padY)
        {
            for (int li = 0; li < _lines.Count; li++)
            {
                OcrLineBox line = _lines[li];
                RectangleF lb = RectangleF.Inflate(line.Bounds, padX, padY);
                if (!lb.Contains(imgPt)) continue;

                // Direct word hit first
                for (int wi = 0; wi < line.Words.Count; wi++)
                {
                    OcrWordBox w = line.Words[wi];
                    if (RectangleF.Inflate(w.Bounds, padX, padY).Contains(imgPt))
                    {
                        return w.GlobalIndex;
                    }
                }

                // If cursor is inside the line box (e.g. tiny gap between words), snap to nearest word on that line
                return FindClosestWordInLine(line, imgPt.X);
            }
            return -1;
        }

        public bool IsPointOnText(PointF imgPt, float padX, float padY)
        {
            return HitTestWord(imgPt, padX, padY) >= 0;
        }

        /// <summary>
        /// Finds the nearest word in reading order for a drag endpoint (even if dragged outside text bounds).
        /// </summary>
        public int FindNearestWord(PointF imgPt)
        {
            if (_words.Count == 0) return -1;

            int bestLine = -1;
            float bestLineDist = float.MaxValue;

            for (int li = 0; li < _lines.Count; li++)
            {
                OcrLineBox line = _lines[li];
                float vDist = 0f;
                if (imgPt.Y < line.Bounds.Top) vDist = line.Bounds.Top - imgPt.Y;
                else if (imgPt.Y > line.Bounds.Bottom) vDist = imgPt.Y - line.Bounds.Bottom;

                float hDist = 0f;
                if (imgPt.X < line.Bounds.Left) hDist = line.Bounds.Left - imgPt.X;
                else if (imgPt.X > line.Bounds.Right) hDist = imgPt.X - line.Bounds.Right;

                // Prioritize vertical proximity strongly (lines), then horizontal proximity (columns)
                float score = vDist * 4.0f + hDist * 0.6f;
                if (score < bestLineDist)
                {
                    bestLineDist = score;
                    bestLine = li;
                }
            }

            if (bestLine < 0) return -1;
            return FindClosestWordInLine(_lines[bestLine], imgPt.X);
        }

        private static int FindClosestWordInLine(OcrLineBox line, float x)
        {
            if (line.Words.Count == 0) return -1;
            int best = line.Words[0].GlobalIndex;
            float bestDist = float.MaxValue;
            for (int i = 0; i < line.Words.Count; i++)
            {
                OcrWordBox w = line.Words[i];
                float d = 0f;
                if (x < w.Bounds.Left) d = w.Bounds.Left - x;
                else if (x > w.Bounds.Right) d = x - w.Bounds.Right;
                else return w.GlobalIndex;

                if (d < bestDist)
                {
                    bestDist = d;
                    best = w.GlobalIndex;
                }
            }
            return best;
        }

        public void BeginSelectionAt(PointF imgPt)
        {
            int idx = HitTestWord(imgPt, 5f, 4f);
            if (idx < 0) idx = FindNearestWord(imgPt);
            _anchorIndex = idx;
            _focusIndex = idx;
        }

        public void UpdateSelectionTo(PointF imgPt)
        {
            if (_anchorIndex < 0) return;
            int idx = FindNearestWord(imgPt);
            if (idx >= 0) _focusIndex = idx;
        }

        public bool SelectLineAt(PointF imgPt)
        {
            int idx = HitTestWord(imgPt, 6f, 5f);
            if (idx < 0) return false;
            int li = _words[idx].LineIndex;
            OcrLineBox line = _lines[li];
            if (line.Words.Count == 0) return false;
            _anchorIndex = line.Words[0].GlobalIndex;
            _focusIndex = line.Words[line.Words.Count - 1].GlobalIndex;
            return true;
        }

        public void SelectAll()
        {
            if (_words.Count == 0) return;
            _anchorIndex = 0;
            _focusIndex = _words.Count - 1;
        }

        public void ClearSelection()
        {
            _anchorIndex = -1;
            _focusIndex = -1;
        }

        public string GetSelectedText(bool mergeLines)
        {
            if (!HasSelection) return "";
            int lo = Math.Min(_anchorIndex, _focusIndex);
            int hi = Math.Max(_anchorIndex, _focusIndex);
            return ExtractRangeText(lo, hi, mergeLines);
        }

        public string GetAllText(bool mergeLines)
        {
            if (_words.Count == 0) return "";
            return ExtractRangeText(0, _words.Count - 1, mergeLines);
        }

        private string ExtractRangeText(int lo, int hi, bool mergeLines)
        {
            lo = Math.Max(0, lo);
            hi = Math.Min(_words.Count - 1, hi);
            if (lo > hi) return "";

            StringBuilder result = new StringBuilder();
            int curLine = -1;
            List<OcrWordBox> lineWords = new List<OcrWordBox>();

            for (int i = lo; i <= hi; i++)
            {
                OcrWordBox w = _words[i];
                if (curLine != -1 && w.LineIndex != curLine)
                {
                    AppendFormattedLine(result, lineWords, mergeLines);
                    lineWords.Clear();
                }
                curLine = w.LineIndex;
                lineWords.Add(w);
            }
            if (lineWords.Count > 0)
            {
                AppendFormattedLine(result, lineWords, mergeLines);
            }
            return result.ToString();
        }

        private static void AppendFormattedLine(StringBuilder result, List<OcrWordBox> words, bool mergeLines)
        {
            if (words.Count == 0) return;

            string lineText;
            if (words[0].HasExplicitSpacing)
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < words.Count; i++)
                {
                    if (i > 0 && words[i].SpaceBefore) sb.Append(' ');
                    sb.Append(words[i].Text);
                }
                lineText = sb.ToString().Trim();
            }
            else
            {
                List<string> tokens = new List<string>(words.Count);
                for (int i = 0; i < words.Count; i++) tokens.Add(words[i].Text);
                lineText = OcrService.JoinTokensSmart(tokens);
            }

            if (lineText.Length == 0) return;

            if (result.Length > 0)
            {
                if (mergeLines)
                {
                    char prevEnd = result[result.Length - 1];
                    char nextStart = lineText[0];
                    if (!(OcrService.IsCjkOrCjkPunct(prevEnd) || OcrService.IsCjkOrCjkPunct(nextStart)))
                    {
                        result.Append(' ');
                    }
                }
                else
                {
                    result.Append(Environment.NewLine);
                }
            }
            result.Append(lineText);
        }

        /// <summary>
        /// Returns smooth merged highlight rectangles (one continuous bar per line) in image pixel coordinates.
        /// </summary>
        public List<RectangleF> GetSelectionRects()
        {
            List<RectangleF> rects = new List<RectangleF>();
            if (!HasSelection) return rects;

            int lo = Math.Max(0, Math.Min(_anchorIndex, _focusIndex));
            int hi = Math.Min(_words.Count - 1, Math.Max(_anchorIndex, _focusIndex));

            int curLine = -1;
            RectangleF acc = RectangleF.Empty;

            for (int i = lo; i <= hi; i++)
            {
                OcrWordBox w = _words[i];
                if (w.LineIndex != curLine)
                {
                    if (!acc.IsEmpty) rects.Add(acc);
                    curLine = w.LineIndex;
                    acc = w.Bounds;
                }
                else
                {
                    acc = RectangleF.Union(acc, w.Bounds);
                }
            }
            if (!acc.IsEmpty) rects.Add(acc);
            return rects;
        }

        public RectangleF GetSelectionBounds()
        {
            List<RectangleF> rects = GetSelectionRects();
            if (rects.Count == 0) return RectangleF.Empty;
            RectangleF union = rects[0];
            for (int i = 1; i < rects.Count; i++) union = RectangleF.Union(union, rects[i]);
            return union;
        }
    }

    /// <summary>
    /// Zero-dependency offline OCR powered by Windows 10/11 built-in WinRT OcrEngine.
    /// Produces both clean text and exact word/line bounding boxes in original image coordinates
    /// for direct PixPin-style on-image text selection.
    /// </summary>
    internal static class OcrService
    {
        public static List<OcrLanguageOption> GetAvailableLanguages()
        {
            List<OcrLanguageOption> list = new List<OcrLanguageOption>();
            try
            {
                foreach (Language lang in OcrEngine.AvailableRecognizerLanguages)
                {
                    list.Add(new OcrLanguageOption
                    {
                        Tag = lang.LanguageTag,
                        DisplayName = string.Format("{0} ({1})", lang.DisplayName, lang.LanguageTag)
                    });
                }
            }
            catch { }
            return list;
        }

        public static string PickDefaultLanguageTag()
        {
            try
            {
                IReadOnlyList<Language> langs = OcrEngine.AvailableRecognizerLanguages;
                if (langs == null || langs.Count == 0) return null;

                foreach (Language l in langs)
                {
                    if (l.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
                        l.LanguageTag.Equals("zh-CN", StringComparison.OrdinalIgnoreCase))
                    {
                        return l.LanguageTag;
                    }
                }
                foreach (Language l in langs)
                {
                    if (l.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                        return l.LanguageTag;
                }
                OcrEngine profile = OcrEngine.TryCreateFromUserProfileLanguages();
                if (profile != null && profile.RecognizerLanguage != null)
                {
                    return profile.RecognizerLanguage.LanguageTag;
                }
                return langs[0].LanguageTag;
            }
            catch
            {
                return null;
            }
        }

        public static Task<OcrOutput> RecognizeAsync(Bitmap sourceBitmap, string preferredLanguageTag, OcrEngineMode engineMode = OcrEngineMode.Auto)
        {
            if (sourceBitmap == null) throw new ArgumentNullException("sourceBitmap");
            Bitmap workingCopy = new Bitmap(sourceBitmap);
            return Task.Run(() =>
            {
                try
                {
                    // Prefer local RapidOCR (PP-OCRv6) when enabled & available (unless user explicitly requested a specific WinRT language override)
                    if (engineMode == OcrEngineMode.Auto && RapidOcrClient.IsAvailable())
                    {
                        OcrOutput rapid = RapidOcrClient.Recognize(workingCopy);
                        if (rapid != null && string.IsNullOrEmpty(rapid.ErrorMessage))
                        {
                            return rapid;
                        }
                    }

                    return RecognizeInternalAsync(workingCopy, preferredLanguageTag).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    return new OcrOutput
                    {
                        Text = "",
                        Lines = new List<OcrLineBox>(),
                        ErrorMessage = "文字识别失败: " + ex.Message
                    };
                }
                finally
                {
                    workingCopy.Dispose();
                }
            });
        }

        private static async Task<OcrOutput> RecognizeInternalAsync(Bitmap bitmap, string preferredLanguageTag)
        {
            OcrEngine engine = CreateEngine(preferredLanguageTag);
            if (engine == null)
            {
                return new OcrOutput
                {
                    Text = "",
                    Lines = new List<OcrLineBox>(),
                    ErrorMessage = "未找到可用的 Windows OCR 语言包。请在「Windows 设置 → 时间和语言 → 语言」中安装中文或英文语言包。"
                };
            }

            int maxDim = (int)OcrEngine.MaxImageDimension;
            if (maxDim < 1200) maxDim = 2600;

            const int padPx = 32;
            int usableMaxDim = maxDim - padPx * 2 - 16;

            // Detect dark-mode background via fast histogram median luminance
            Color bgColor;
            bool isDarkMode = DetectDarkModeAndBackground(bitmap, out bgColor);

            // Upscale desktop screenshots (~1.9x) so 12-15px UI fonts hit WinRT OCR's sweet spot (~26-30px) without over-magnifying large headings
            double targetScale = bitmap.Width <= 1800 ? 1.9 : 1.5;
            if (bitmap.Width * targetScale > usableMaxDim)
            {
                targetScale = (double)usableMaxDim / bitmap.Width;
            }
            if (targetScale < 0.25) targetScale = 0.25;

            int origChunkMaxH = Math.Max(300, Math.Min(1100, (int)Math.Floor(usableMaxDim / targetScale)));
            List<OcrLineBox> allLineBoxes = new List<OcrLineBox>();
            int chunks = 0;

            if (bitmap.Height <= origChunkMaxH)
            {
                chunks = 1;
                List<OcrLineBox> lines = await RecognizePreprocessedChunkAsync(
                    engine, bitmap, 0, targetScale, padPx, isDarkMode, bgColor).ConfigureAwait(false);
                allLineBoxes.AddRange(lines);
            }
            else
            {
                const int overlapOrigPx = 64;
                int y = 0;
                while (y < bitmap.Height)
                {
                    int h = Math.Min(origChunkMaxH, bitmap.Height - y);
                    using (Bitmap slice = CropBitmap(bitmap, new Rectangle(0, y, bitmap.Width, h)))
                    {
                        chunks++;
                        List<OcrLineBox> chunkLines = await RecognizePreprocessedChunkAsync(
                            engine, slice, y, targetScale, padPx, isDarkMode, bgColor).ConfigureAwait(false);
                        AppendDeduplicatedLineBoxes(allLineBoxes, chunkLines);
                    }
                    if (y + h >= bitmap.Height) break;
                    y += (origChunkMaxH - overlapOrigPx);
                }
            }

            List<string> textLines = new List<string>(allLineBoxes.Count);
            for (int i = 0; i < allLineBoxes.Count; i++) textLines.Add(allLineBoxes[i].Text);

            return new OcrOutput
            {
                Text = string.Join(Environment.NewLine, textLines.ToArray()),
                Lines = allLineBoxes,
                LanguageTag = engine.RecognizerLanguage != null ? engine.RecognizerLanguage.LanguageTag : "",
                LanguageDisplayName = engine.RecognizerLanguage != null ? engine.RecognizerLanguage.DisplayName : "",
                EngineName = "Windows OCR",
                LineCount = allLineBoxes.Count,
                ChunkCount = chunks,
                ErrorMessage = null
            };
        }

        private static bool DetectDarkModeAndBackground(Bitmap bmp, out Color dominantBg)
        {
            int[] hist = new int[256];
            long[] sumR = new long[256];
            long[] sumG = new long[256];
            long[] sumB = new long[256];
            int total = 0;

            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stepX = Math.Max(1, bmp.Width / 64);
                int stepY = Math.Max(1, bmp.Height / 64);
                int stride = bd.Stride;
                byte[] rowBuf = new byte[bmp.Width * 4];

                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    IntPtr src = new IntPtr(bd.Scan0.ToInt64() + (long)y * stride);
                    Marshal.Copy(src, rowBuf, 0, rowBuf.Length);
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        int i = x * 4;
                        int b = rowBuf[i], g = rowBuf[i + 1], r = rowBuf[i + 2];
                        int lum = (r * 77 + g * 150 + b * 29) >> 8;
                        hist[lum]++;
                        sumR[lum] += r;
                        sumG[lum] += g;
                        sumB[lum] += b;
                        total++;
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }

            int acc = 0;
            int medianLum = 255;
            int half = total / 2;
            for (int l = 0; l < 256; l++)
            {
                acc += hist[l];
                if (acc >= half)
                {
                    medianLum = l;
                    break;
                }
            }

            long rAcc = 0, gAcc = 0, bAcc = 0, cAcc = 0;
            int lo = Math.Max(0, medianLum - 6);
            int hi = Math.Min(255, medianLum + 6);
            for (int l = lo; l <= hi; l++)
            {
                rAcc += sumR[l];
                gAcc += sumG[l];
                bAcc += sumB[l];
                cAcc += hist[l];
            }

            dominantBg = cAcc > 0
                ? Color.FromArgb((int)(rAcc / cAcc), (int)(gAcc / cAcc), (int)(bAcc / cAcc))
                : Color.White;

            return medianLum < 115;
        }

        private static async Task<List<OcrLineBox>> RecognizePreprocessedChunkAsync(
            OcrEngine engine, Bitmap origChunk, int origChunkY, double targetScale, int padPx, bool invertDarkMode, Color bgColor)
        {
            int nw = Math.Max(1, (int)Math.Round(origChunk.Width * targetScale));
            int nh = Math.Max(1, (int)Math.Round(origChunk.Height * targetScale));
            double actualScaleX = (double)nw / origChunk.Width;
            double actualScaleY = (double)nh / origChunk.Height;

            Color padColor = invertDarkMode
                ? Color.FromArgb(255 - bgColor.R, 255 - bgColor.G, 255 - bgColor.B)
                : bgColor;

            using (Bitmap prep = new Bitmap(nw + padPx * 2, nh + padPx * 2, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(prep))
                {
                    g.Clear(padColor);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(origChunk, padPx, padPx, nw, nh);
                }

                ApplyOcrPreprocessFilter(prep, padPx, nw, nh, invertDarkMode, 0.0f);

                using (SoftwareBitmap softBmp = ToSoftwareBitmap(prep))
                {
                    OcrResult result = await AwaitWinRt(engine.RecognizeAsync(softBmp)).ConfigureAwait(false);
                    List<OcrLineBox> lines = new List<OcrLineBox>();
                    if (result == null || result.Lines == null) return lines;

                    foreach (OcrLine line in result.Lines)
                    {
                        if (line == null || line.Words == null || line.Words.Count == 0) continue;

                        OcrLineBox lb = new OcrLineBox();
                        List<string> tokens = new List<string>(line.Words.Count);
                        RectangleF lineUnion = RectangleF.Empty;

                        foreach (OcrWord w in line.Words)
                        {
                            string t = (w.Text ?? "").Trim();
                            if (t.Length == 0) continue;

                            Rect r = w.BoundingRect;
                            float ox = (float)((r.X - padPx) / actualScaleX);
                            float oy = (float)(origChunkY + (r.Y - padPx) / actualScaleY);
                            float ow = (float)(r.Width / actualScaleX);
                            float oh = (float)(r.Height / actualScaleY);

                            if (ox < 0f) { ow += ox; ox = 0f; }
                            if (oy < origChunkY) { oh -= (origChunkY - oy); oy = origChunkY; }
                            if (ow <= 0.5f || oh <= 0.5f) continue;

                            RectangleF origRect = new RectangleF(ox, oy, ow, oh);
                            lb.Words.Add(new OcrWordBox
                            {
                                Text = t,
                                Bounds = origRect
                            });
                            tokens.Add(t);
                            lineUnion = lineUnion.IsEmpty ? origRect : RectangleF.Union(lineUnion, origRect);
                        }

                        if (lb.Words.Count > 0)
                        {
                            lb.Text = JoinTokensSmart(tokens);
                            lb.Bounds = lineUnion;
                            lines.Add(lb);
                        }
                    }
                    return lines;
                }
            }
        }

        private static void ApplyOcrPreprocessFilter(Bitmap bmp, int pad, int innerW, int innerH, bool invert, float sharpen)
        {
            if (!invert && sharpen <= 0.01f) return;

            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int w = bmp.Width;
                int h = bmp.Height;
                int stride = bd.Stride;
                byte[] buf = new byte[stride * h];
                Marshal.Copy(bd.Scan0, buf, 0, buf.Length);

                if (invert)
                {
                    int yEnd = Math.Min(h, pad + innerH);
                    int xEnd = Math.Min(w, pad + innerW);
                    for (int y = pad; y < yEnd; y++)
                    {
                        int r0 = y * stride;
                        for (int x = pad; x < xEnd; x++)
                        {
                            int i = r0 + x * 4;
                            buf[i] = (byte)(255 - buf[i]);
                            buf[i + 1] = (byte)(255 - buf[i + 1]);
                            buf[i + 2] = (byte)(255 - buf[i + 2]);
                        }
                    }
                }

                if (sharpen > 0.01f)
                {
                    byte[] copy = (byte[])buf.Clone();
                    int yStart = Math.Max(1, pad - 1);
                    int yEnd = Math.Min(h - 1, pad + innerH + 1);
                    int xStart = Math.Max(1, pad - 1);
                    int xEnd = Math.Min(w - 1, pad + innerW + 1);

                    for (int y = yStart; y < yEnd; y++)
                    {
                        int r0 = y * stride;
                        for (int x = xStart; x < xEnd; x++)
                        {
                            int i = r0 + x * 4;
                            for (int c = 0; c < 3; c++)
                            {
                                int center = copy[i + c];
                                int avg = (copy[i - 4 + c] + copy[i + 4 + c] + copy[i - stride + c] + copy[i + stride + c]) >> 2;
                                int val = center + (int)((center - avg) * sharpen);
                                if (val < 0) val = 0;
                                else if (val > 255) val = 255;
                                buf[i + c] = (byte)val;
                            }
                        }
                    }
                }

                Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        private static OcrEngine CreateEngine(string preferredLanguageTag)
        {
            if (!string.IsNullOrEmpty(preferredLanguageTag))
            {
                try
                {
                    Language lang = new Language(preferredLanguageTag);
                    if (OcrEngine.IsLanguageSupported(lang))
                    {
                        OcrEngine e = OcrEngine.TryCreateFromLanguage(lang);
                        if (e != null) return e;
                    }
                }
                catch { }
            }

            string defTag = PickDefaultLanguageTag();
            if (!string.IsNullOrEmpty(defTag))
            {
                try
                {
                    OcrEngine e = OcrEngine.TryCreateFromLanguage(new Language(defTag));
                    if (e != null) return e;
                }
                catch { }
            }

            return OcrEngine.TryCreateFromUserProfileLanguages();
        }

        private static Task<T> AwaitWinRt<T>(IAsyncOperation<T> op)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
            op.Completed = (info, status) =>
            {
                if (status == AsyncStatus.Completed)
                {
                    try { tcs.TrySetResult(info.GetResults()); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                }
                else if (status == AsyncStatus.Canceled)
                {
                    tcs.TrySetCanceled();
                }
                else
                {
                    tcs.TrySetException(info.ErrorCode ?? new Exception("WinRT OCR operation failed."));
                }
            };
            return tcs.Task;
        }

        private static SoftwareBitmap ToSoftwareBitmap(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            byte[] pixels = new byte[w * h * 4];

            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = w * 4;
                if (bd.Stride == rowBytes)
                {
                    Marshal.Copy(bd.Scan0, pixels, 0, pixels.Length);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr src = new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride);
                        Marshal.Copy(src, pixels, y * rowBytes, rowBytes);
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }

            using (DataWriter writer = new DataWriter())
            {
                writer.WriteBytes(pixels);
                IBuffer buffer = writer.DetachBuffer();
                return SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
            }
        }

        public static string JoinTokensSmart(IList<string> tokens)
        {
            if (tokens == null || tokens.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            string prev = null;
            for (int i = 0; i < tokens.Count; i++)
            {
                string cur = (tokens[i] ?? "").Trim();
                if (cur.Length == 0) continue;

                if (prev != null)
                {
                    char lastCh = prev[prev.Length - 1];
                    char firstCh = cur[0];
                    bool needSpace = !(IsCjkOrCjkPunct(lastCh) || IsCjkOrCjkPunct(firstCh));
                    if (needSpace && !IsNoSpacePunctBefore(firstCh) && !IsNoSpacePunctAfter(lastCh))
                    {
                        sb.Append(' ');
                    }
                }
                sb.Append(cur);
                prev = cur;
            }
            return sb.ToString().Trim();
        }

        public static bool IsCjkOrCjkPunct(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF)
                || (c >= 0x3400 && c <= 0x4DBF)
                || (c >= 0x3000 && c <= 0x303F)
                || (c >= 0xFF00 && c <= 0xFFEF)
                || (c >= 0x3040 && c <= 0x30FF);
        }

        private static bool IsNoSpacePunctBefore(char c)
        {
            return c == ',' || c == '.' || c == ':' || c == ';' || c == '!' || c == '?' || c == ')' || c == ']' || c == '}';
        }

        private static bool IsNoSpacePunctAfter(char c)
        {
            return c == '(' || c == '[' || c == '{' || c == '/' || c == '\\';
        }

        private static void AppendDeduplicatedLineBoxes(List<OcrLineBox> target, List<OcrLineBox> nextChunk)
        {
            if (nextChunk == null || nextChunk.Count == 0) return;
            if (target.Count == 0)
            {
                target.AddRange(nextChunk);
                return;
            }

            int maxOverlap = Math.Min(4, Math.Min(target.Count, nextChunk.Count));
            int skip = 0;
            for (int k = maxOverlap; k >= 1; k--)
            {
                bool match = true;
                for (int i = 0; i < k; i++)
                {
                    if (!string.Equals(target[target.Count - k + i].Text, nextChunk[i].Text, StringComparison.Ordinal))
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    skip = k;
                    break;
                }
            }

            for (int i = skip; i < nextChunk.Count; i++)
            {
                target.Add(nextChunk[i]);
            }
        }

        private static Bitmap CropBitmap(Bitmap src, Rectangle rect)
        {
            Bitmap dst = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.DrawImage(src, new Rectangle(0, 0, rect.Width, rect.Height), rect, GraphicsUnit.Pixel);
            }
            return dst;
        }
    }
}
