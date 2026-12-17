using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LitePin
{
    internal enum StitchStatus
    {
        Initialized,
        NoChange,
        Appended,
        ScrolledUpIgnored,
        TooFastOrNoMatch,
        MaxHeightReached
    }

    internal struct StitchResult
    {
        public StitchStatus Status;
        public int DeltaY;
        public double Confidence;
        public int TotalHeight;
        public int StickyTop;
        public int StickyBottom;
    }

    /// <summary>
    /// High-performance scrolling screenshot stitcher using LockBits BGRA strips,
    /// automatic sticky header/footer & scrollbar exclusion, and coarse-to-fine SAD + NCC verification.
    /// Stores appended slices as compact strip bitmaps to keep memory low and append time O(1).
    /// </summary>
    internal sealed class ScrollStitcher : IDisposable
    {
        public const int MaxTotalHeight = 28000;

        private sealed class FrameData
        {
            public int Width;
            public int Height;
            public byte[] Bgra; // Tightly packed Width * Height * 4
        }

        private readonly List<Bitmap> _bodyStrips = new List<Bitmap>();
        private Bitmap _footerBitmap;
        private FrameData _prevFrame;
        private int _width;
        private int _bodyHeight;
        private int _stickyTop;
        private int _stickyBottom;
        private bool _stickyDetected;
        private int _appendedFrames;
        private bool _disposed;

        public int Width { get { return _width; } }
        public int TotalHeight { get { return _bodyHeight + (_footerBitmap != null ? _footerBitmap.Height : 0); } }
        public int FrameCount { get { return _appendedFrames; } }
        public int StickyTop { get { return _stickyTop; } }
        public int StickyBottom { get { return _stickyBottom; } }

        public StitchResult AddFrame(Bitmap frame)
        {
            if (_disposed) throw new ObjectDisposedException("ScrollStitcher");
            if (frame == null) throw new ArgumentNullException("frame");

            FrameData curr = ExtractFrameData(frame);

            if (_prevFrame == null)
            {
                _width = curr.Width;
                _prevFrame = curr;
                _bodyStrips.Add(CloneSlice(curr, 0, curr.Height));
                _bodyHeight = curr.Height;
                _appendedFrames = 1;

                return new StitchResult
                {
                    Status = StitchStatus.Initialized,
                    DeltaY = 0,
                    Confidence = 1.0,
                    TotalHeight = TotalHeight,
                    StickyTop = 0,
                    StickyBottom = 0
                };
            }

            if (curr.Width != _prevFrame.Width || curr.Height != _prevFrame.Height)
            {
                return MakeResult(StitchStatus.TooFastOrNoMatch, 0, 0);
            }

            int w = curr.Width;
            int h = curr.Height;

            // Margins to exclude side scrollbars (typically 14-20px on right)
            int leftMargin = (w > 140) ? 4 : 0;
            int rightMargin = (w > 140) ? 22 : 0;
            int xStart = leftMargin;
            int xEnd = w - rightMargin;
            if (xEnd - xStart < 24)
            {
                xStart = 0;
                xEnd = w;
            }

            // 1. Per-row diff, edge count, and mean luminance (for sticky header/footer detection)
            double[] rowDiff = new double[h];
            int[] rowEdges = new int[h];
            double[] rowMeanLum = new double[h];
            int sampleStepX = Math.Max(1, (xEnd - xStart) / 140);
            int changedRows = 0;
            double totalDiff = 0;

            for (int y = 0; y < h; y++)
            {
                int rowOff = y * w * 4;
                long diffSum = 0;
                long lumSum = 0;
                int edges = 0;
                int count = 0;
                int prevLum = -1;

                for (int x = xStart; x < xEnd; x += sampleStepX)
                {
                    int idx = rowOff + x * 4;
                    int db = Math.Abs(curr.Bgra[idx] - _prevFrame.Bgra[idx]);
                    int dg = Math.Abs(curr.Bgra[idx + 1] - _prevFrame.Bgra[idx + 1]);
                    int dr = Math.Abs(curr.Bgra[idx + 2] - _prevFrame.Bgra[idx + 2]);
                    diffSum += (db + dg + dr);

                    int lum = (curr.Bgra[idx] + (curr.Bgra[idx + 1] << 1) + curr.Bgra[idx + 2]) >> 2;
                    lumSum += lum;
                    if (prevLum >= 0 && Math.Abs(lum - prevLum) >= 12) edges++;
                    prevLum = lum;
                    count++;
                }

                double rd = count > 0 ? (double)diffSum / (count * 3.0) : 0.0;
                rowDiff[y] = rd;
                rowEdges[y] = edges;
                rowMeanLum[y] = count > 0 ? (double)lumSum / count : 0.0;
                totalDiff += rd;
                if (rd > 2.0) changedRows++;
            }

            // Nearly identical frame -> no scroll yet
            if (changedRows < Math.Max(3, h / 120) || (totalDiff / h) < 0.30)
            {
                return MakeResult(StitchStatus.NoChange, 0, 1.0);
            }

            // 2. Detect sticky header and sticky footer
            int maxStickyTop = (int)(h * 0.35);
            int maxStickyBot = (int)(h * 0.30);

            int candTop = DetectStickyHeader(rowDiff, rowEdges, rowMeanLum, h, maxStickyTop);
            int candBot = DetectStickyFooter(rowDiff, rowEdges, rowMeanLum, h, maxStickyBot);

            int effTop = _stickyDetected ? _stickyTop : candTop;
            int effBot = _stickyDetected ? _stickyBottom : candBot;

            int scrollTop = effTop;
            int scrollBottom = h - effBot;
            int effH = scrollBottom - scrollTop;

            if (effH < 48)
            {
                scrollTop = 0;
                scrollBottom = h;
                effH = h;
                effTop = 0;
                effBot = 0;
            }

            // 3. Two-stage coarse-to-fine vertical shift detection
            // Positive dy means user scrolled DOWN: curr[y] matches prev[y + dy]
            int minOverlap = Math.Max(32, Math.Min(effH / 4, 140));
            int maxDy = effH - minOverlap;
            if (maxDy < 4)
            {
                return MakeResult(StitchStatus.TooFastOrNoMatch, 0, 0);
            }

            int coarseCols = Math.Min(96, xEnd - xStart);
            int[] coarseX = BuildSampleColumns(xStart, xEnd, coarseCols);
            byte[] prevGray = ExtractGraySamples(_prevFrame.Bgra, w, h, coarseX);
            byte[] currGray = ExtractGraySamples(curr.Bgra, w, h, coarseX);

            // Stage 1: Coarse scan over downward shifts dy in [3 .. maxDy] with step 2
            int topK = 8;
            int[] bestDys = new int[topK];
            double[] bestScores = new double[topK];
            for (int i = 0; i < topK; i++) { bestDys[i] = -1; bestScores[i] = double.MaxValue; }

            for (int dy = 3; dy <= maxDy; dy += 2)
            {
                int overlap = effH - dy;
                int rowStride = overlap > 260 ? 4 : (overlap > 120 ? 2 : 1);
                double sad = ComputeCoarseSad(prevGray, currGray, coarseCols, scrollTop, scrollBottom, dy, rowStride);
                InsertTopCandidate(bestDys, bestScores, dy, sad);
            }

            // Also scan upward shifts (negative scroll) in case user scrolled back up
            int bestUpDyCoarse = -1;
            double bestUpSadCoarse = double.MaxValue;
            for (int udy = 3; udy <= maxDy; udy += 3)
            {
                int overlap = effH - udy;
                int rowStride = overlap > 260 ? 4 : 2;
                double sad = ComputeCoarseSadUp(prevGray, currGray, coarseCols, scrollTop, scrollBottom, udy, rowStride);
                if (sad < bestUpSadCoarse)
                {
                    bestUpSadCoarse = sad;
                    bestUpDyCoarse = udy;
                }
            }

            // Stage 2: Fine full-RGB + Pearson NCC refinement around top candidates
            int fineCols = Math.Min(180, xEnd - xStart);
            int[] fineX = BuildSampleColumns(xStart, xEnd, fineCols);

            int finalDy = -1;
            double finalSad = double.MaxValue;
            double finalNcc = -1.0;
            double finalFgSad = double.MaxValue;
            double finalBestObj = double.MaxValue;

            bool[] tested = new bool[maxDy + 6];
            for (int k = 0; k < topK; k++)
            {
                int center = bestDys[k];
                if (center < 0) continue;

                int lo = Math.Max(2, center - 4);
                int hi = Math.Min(maxDy, center + 4);
                for (int dy = lo; dy <= hi; dy++)
                {
                    if (tested[dy]) continue;
                    tested[dy] = true;

                    double sad, ncc, stdDev, fgSad;
                    ComputeFineRgbAndNcc(_prevFrame.Bgra, curr.Bgra, w, fineX, scrollTop, scrollBottom, dy, false, out sad, out ncc, out stdDev, out fgSad);

                    // Objective combines pixel accuracy (SAD), foreground edge accuracy, and structural correlation (1 - NCC)
                    double nccPenalty = (stdDev >= 3.0) ? Math.Max(0.0, 1.0 - ncc) * 45.0 : 4.0;
                    double obj = sad + fgSad * 0.25 + nccPenalty;
                    if (obj < finalBestObj)
                    {
                        finalBestObj = obj;
                        finalSad = sad;
                        finalNcc = ncc;
                        finalFgSad = fgSad;
                        finalDy = dy;
                    }
                }
            }

            // Refine best upward shift too for accurate upward-scroll rejection
            double bestUpSad = double.MaxValue;
            double bestUpNcc = -1.0;
            double bestUpFgSad = double.MaxValue;
            if (bestUpDyCoarse > 0)
            {
                int lo = Math.Max(2, bestUpDyCoarse - 4);
                int hi = Math.Min(maxDy, bestUpDyCoarse + 4);
                for (int udy = lo; udy <= hi; udy++)
                {
                    double sad, ncc, stdDev, fgSad;
                    ComputeFineRgbAndNcc(_prevFrame.Bgra, curr.Bgra, w, fineX, scrollTop, scrollBottom, udy, true, out sad, out ncc, out stdDev, out fgSad);
                    if (sad < bestUpSad)
                    {
                        bestUpSad = sad;
                        bestUpNcc = ncc;
                        bestUpFgSad = fgSad;
                    }
                }
            }

            if (finalDy < 2)
            {
                return MakeResult(StitchStatus.TooFastOrNoMatch, 0, 0);
            }

            // Check if this was actually an upward scroll
            bool validUpMatch = (bestUpSad <= 6.5 && bestUpNcc >= 0.92 && bestUpFgSad <= 18.0);
            bool validDownMatch = (finalSad <= 6.5 && finalNcc >= 0.92 && finalFgSad <= 18.0);

            if (validUpMatch && (!validDownMatch || bestUpNcc > finalNcc + 0.04 || bestUpSad + 1.5 < finalSad))
            {
                return MakeResult(StitchStatus.ScrolledUpIgnored, 0, 0);
            }

            if (!validDownMatch)
            {
                return MakeResult(StitchStatus.TooFastOrNoMatch, finalDy, Math.Max(0, finalNcc));
            }

            if (TotalHeight + finalDy > MaxTotalHeight)
            {
                return MakeResult(StitchStatus.MaxHeightReached, 0, 1.0);
            }

            // 4. Commit sticky header/footer bounds on first valid scroll
            if (!_stickyDetected)
            {
                _stickyTop = effTop;
                _stickyBottom = effBot;
                _stickyDetected = true;

                if (_stickyBottom > 0 && _bodyStrips.Count == 1)
                {
                    Bitmap firstFull = _bodyStrips[0];
                    int keepH = firstFull.Height - _stickyBottom;
                    if (keepH > 0)
                    {
                        Bitmap trimmedBody = CloneSlice(_prevFrame, 0, keepH);
                        _bodyStrips[0] = trimmedBody;
                        _bodyHeight = keepH;
                        firstFull.Dispose();
                    }
                }
            }

            // 5. Append newly revealed strip from curr: rows [h - _stickyBottom - finalDy .. h - _stickyBottom)
            int stripY = h - _stickyBottom - finalDy;
            int stripH = finalDy;
            if (stripY < 0)
            {
                stripH += stripY;
                stripY = 0;
            }

            if (stripH > 0)
            {
                _bodyStrips.Add(CloneSlice(curr, stripY, stripH));
                _bodyHeight += stripH;
            }

            // Keep sticky footer updated from latest frame
            if (_stickyBottom > 0)
            {
                if (_footerBitmap != null) _footerBitmap.Dispose();
                _footerBitmap = CloneSlice(curr, h - _stickyBottom, _stickyBottom);
            }

            _prevFrame = curr;
            _appendedFrames++;

            double confidence = Math.Max(0.0, Math.Min(1.0, finalNcc));
            return MakeResult(StitchStatus.Appended, finalDy, confidence);
        }

        private StitchResult MakeResult(StitchStatus status, int dy, double confidence)
        {
            return new StitchResult
            {
                Status = status,
                DeltaY = dy,
                Confidence = confidence,
                TotalHeight = TotalHeight,
                StickyTop = _stickyTop,
                StickyBottom = _stickyBottom
            };
        }

        public Bitmap RenderPreview(int targetWidth, int maxPreviewHeight)
        {
            if (_bodyStrips.Count == 0 || _width <= 0 || TotalHeight <= 0) return null;

            double scale = Math.Min(1.0, (double)targetWidth / _width);
            int outW = Math.Max(1, (int)Math.Round(_width * scale));
            int scaledFullH = Math.Max(1, (int)Math.Round(TotalHeight * scale));
            int outH = Math.Min(maxPreviewHeight, scaledFullH);

            double srcTopY = scaledFullH > maxPreviewHeight
                ? TotalHeight - (maxPreviewHeight / scale)
                : 0.0;

            Bitmap bmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(30, 30, 34));
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;

                int curY = 0;
                for (int i = 0; i < _bodyStrips.Count; i++)
                {
                    Bitmap strip = _bodyStrips[i];
                    int stripBottom = curY + strip.Height;
                    if (stripBottom > srcTopY)
                    {
                        float dstY = (float)((curY - srcTopY) * scale);
                        float dstH = (float)(strip.Height * scale);
                        g.DrawImage(strip, new RectangleF(0, dstY, outW, dstH));
                    }
                    curY = stripBottom;
                }

                if (_footerBitmap != null)
                {
                    float dstY = (float)((curY - srcTopY) * scale);
                    float dstH = (float)(_footerBitmap.Height * scale);
                    g.DrawImage(_footerBitmap, new RectangleF(0, dstY, outW, dstH));
                }
            }
            return bmp;
        }

        public Bitmap BuildFinalBitmap()
        {
            if (_bodyStrips.Count == 0 || _width <= 0 || TotalHeight <= 0) return null;

            Bitmap result = new Bitmap(_width, TotalHeight, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                int y = 0;
                for (int i = 0; i < _bodyStrips.Count; i++)
                {
                    Bitmap strip = _bodyStrips[i];
                    g.DrawImageUnscaled(strip, 0, y);
                    y += strip.Height;
                }
                if (_footerBitmap != null)
                {
                    g.DrawImageUnscaled(_footerBitmap, 0, y);
                }
            }
            return result;
        }

        private static int DetectStickyHeader(double[] rowDiff, int[] rowEdges, double[] rowMeanLum, int height, int maxTop)
        {
            int unchangedPrefix = 0;
            for (int y = 0; y < maxTop; y++)
            {
                if (rowDiff[y] < 1.8) unchangedPrefix = y + 1;
                else break;
            }
            if (unchangedPrefix < 12) return 0;

            // Find the bottom boundary of real header content (either horizontal edges or luminance boundary vs body)
            int lastContentRow = -1;
            double bodyRefLum = (unchangedPrefix < height) ? rowMeanLum[unchangedPrefix] : rowMeanLum[height / 2];

            for (int y = 0; y < unchangedPrefix; y++)
            {
                bool hasEdges = rowEdges[y] >= 2;
                bool distinctBg = Math.Abs(rowMeanLum[y] - bodyRefLum) >= 12.0;
                bool boundaryJump = (y + 1 < height) && Math.Abs(rowMeanLum[y] - rowMeanLum[y + 1]) >= 10.0;
                if (hasEdges || distinctBg || boundaryJump)
                {
                    lastContentRow = y;
                }
            }

            if (lastContentRow >= 10)
            {
                return Math.Min(unchangedPrefix, lastContentRow + 1);
            }
            return 0;
        }

        private static int DetectStickyFooter(double[] rowDiff, int[] rowEdges, double[] rowMeanLum, int height, int maxBot)
        {
            int unchangedSuffix = 0;
            for (int offset = 0; offset < maxBot; offset++)
            {
                int y = height - 1 - offset;
                if (rowDiff[y] < 1.8) unchangedSuffix = offset + 1;
                else break;
            }
            if (unchangedSuffix < 12) return 0;

            int bodyRefY = Math.Max(0, height - 1 - unchangedSuffix);
            double bodyRefLum = rowMeanLum[bodyRefY];
            int highestContentOffset = -1;

            for (int offset = 0; offset < unchangedSuffix; offset++)
            {
                int y = height - 1 - offset;
                bool hasEdges = rowEdges[y] >= 2;
                bool distinctBg = Math.Abs(rowMeanLum[y] - bodyRefLum) >= 12.0;
                bool boundaryJump = (y - 1 >= 0) && Math.Abs(rowMeanLum[y] - rowMeanLum[y - 1]) >= 10.0;
                if (hasEdges || distinctBg || boundaryJump)
                {
                    highestContentOffset = offset;
                }
            }

            if (highestContentOffset >= 10)
            {
                return Math.Min(unchangedSuffix, highestContentOffset + 1);
            }
            return 0;
        }

        private static int[] BuildSampleColumns(int xStart, int xEnd, int count)
        {
            int span = xEnd - xStart;
            if (count >= span)
            {
                int[] all = new int[span];
                for (int i = 0; i < span; i++) all[i] = xStart + i;
                return all;
            }
            int[] cols = new int[count];
            for (int i = 0; i < count; i++)
            {
                cols[i] = xStart + (int)((long)i * (span - 1) / (count - 1));
            }
            return cols;
        }

        private static byte[] ExtractGraySamples(byte[] bgra, int w, int h, int[] cols)
        {
            int cLen = cols.Length;
            byte[] gray = new byte[h * cLen];
            for (int y = 0; y < h; y++)
            {
                int srcRow = y * w * 4;
                int dstRow = y * cLen;
                for (int i = 0; i < cLen; i++)
                {
                    int idx = srcRow + cols[i] * 4;
                    gray[dstRow + i] = (byte)((bgra[idx] + (bgra[idx + 1] << 1) + bgra[idx + 2]) >> 2);
                }
            }
            return gray;
        }

        private static double ComputeCoarseSad(byte[] prevGray, byte[] currGray, int cols, int scrollTop, int scrollBottom, int dy, int rowStride)
        {
            long sum = 0;
            long count = 0;
            int limit = scrollBottom - dy;
            for (int y = scrollTop; y < limit; y += rowStride)
            {
                int currOff = y * cols;
                int prevOff = (y + dy) * cols;
                for (int i = 0; i < cols; i++)
                {
                    sum += Math.Abs(currGray[currOff + i] - prevGray[prevOff + i]);
                }
                count += cols;
            }
            return count > 0 ? (double)sum / count : 255.0;
        }

        private static double ComputeCoarseSadUp(byte[] prevGray, byte[] currGray, int cols, int scrollTop, int scrollBottom, int udy, int rowStride)
        {
            long sum = 0;
            long count = 0;
            int limit = scrollBottom - udy;
            for (int y = scrollTop; y < limit; y += rowStride)
            {
                int prevOff = y * cols;
                int currOff = (y + udy) * cols;
                for (int i = 0; i < cols; i++)
                {
                    sum += Math.Abs(currGray[currOff + i] - prevGray[prevOff + i]);
                }
                count += cols;
            }
            return count > 0 ? (double)sum / count : 255.0;
        }

        private static void ComputeFineRgbAndNcc(
            byte[] prevBgra, byte[] currBgra, int w, int[] cols,
            int scrollTop, int scrollBottom, int dy, bool upward,
            out double sad, out double ncc, out double stdDev, out double fgSad)
        {
            long diffSum = 0;
            long fgDiffSum = 0;
            long fgSamples = 0;
            double sumA = 0, sumB = 0;
            double sumA2 = 0, sumB2 = 0;
            double sumAB = 0;
            long samples = 0;

            int overlap = scrollBottom - scrollTop - dy;
            int rowStride = overlap > 240 ? 2 : 1;
            int limit = scrollBottom - dy;
            int cLen = cols.Length;

            for (int y = scrollTop; y < limit; y += rowStride)
            {
                int currRow = (upward ? (y + dy) : y) * w * 4;
                int prevRow = (upward ? y : (y + dy)) * w * 4;
                int lastLa = -1;
                int lastLb = -1;

                for (int i = 0; i < cLen; i++)
                {
                    int x4 = cols[i] * 4;
                    int ci = currRow + x4;
                    int pi = prevRow + x4;

                    int cb = currBgra[ci], cg = currBgra[ci + 1], cr = currBgra[ci + 2];
                    int pb = prevBgra[pi], pg = prevBgra[pi + 1], pr = prevBgra[pi + 2];

                    int pixDiff = Math.Abs(cb - pb) + Math.Abs(cg - pg) + Math.Abs(cr - pr);
                    diffSum += pixDiff;

                    int laInt = (cb + (cg << 1) + cr) >> 2;
                    int lbInt = (pb + (pg << 1) + pr) >> 2;

                    // High-contrast / edge pixels (text, borders, icons, accent bars)
                    if (lastLa >= 0 && (Math.Abs(laInt - lastLa) >= 12 || Math.Abs(lbInt - lastLb) >= 12))
                    {
                        fgDiffSum += pixDiff;
                        fgSamples++;
                    }
                    lastLa = laInt;
                    lastLb = lbInt;

                    double la = laInt;
                    double lb = lbInt;
                    sumA += la;
                    sumB += lb;
                    sumA2 += la * la;
                    sumB2 += lb * lb;
                    sumAB += la * lb;
                    samples++;
                }
            }

            if (samples <= 1)
            {
                sad = 255.0;
                ncc = -1.0;
                stdDev = 0.0;
                fgSad = 255.0;
                return;
            }

            sad = (double)diffSum / (samples * 3.0);
            fgSad = fgSamples > 10 ? (double)fgDiffSum / (fgSamples * 3.0) : sad;

            double meanA = sumA / samples;
            double meanB = sumB / samples;
            double varA = Math.Max(0.0, (sumA2 / samples) - meanA * meanA);
            double varB = Math.Max(0.0, (sumB2 / samples) - meanB * meanB);
            double cov = (sumAB / samples) - meanA * meanB;

            double denom = Math.Sqrt(varA * varB);
            stdDev = Math.Sqrt(Math.Min(varA, varB));

            if (denom < 1e-3)
            {
                ncc = (sad < 1.0) ? 0.5 : 0.0;
            }
            else
            {
                ncc = cov / denom;
            }
        }

        private static void InsertTopCandidate(int[] dys, double[] scores, int dy, double score)
        {
            int k = dys.Length;
            for (int i = 0; i < k; i++)
            {
                if (dys[i] >= 0 && Math.Abs(dys[i] - dy) <= 6)
                {
                    if (score < scores[i])
                    {
                        dys[i] = dy;
                        scores[i] = score;
                    }
                    return;
                }
            }

            int worstIdx = 0;
            for (int i = 1; i < k; i++)
            {
                if (scores[i] > scores[worstIdx]) worstIdx = i;
            }
            if (score < scores[worstIdx])
            {
                dys[worstIdx] = dy;
                scores[worstIdx] = score;
            }
        }

        private static FrameData ExtractFrameData(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            byte[] data = new byte[w * h * 4];
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = w * 4;
                if (bd.Stride == rowBytes)
                {
                    Marshal.Copy(bd.Scan0, data, 0, data.Length);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr src = new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride);
                        Marshal.Copy(src, data, y * rowBytes, rowBytes);
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return new FrameData { Width = w, Height = h, Bgra = data };
        }

        private static Bitmap CloneSlice(FrameData frame, int startY, int sliceHeight)
        {
            Bitmap bmp = new Bitmap(frame.Width, sliceHeight, PixelFormat.Format32bppArgb);
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, frame.Width, sliceHeight), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = frame.Width * 4;
                if (bd.Stride == rowBytes)
                {
                    Marshal.Copy(frame.Bgra, startY * rowBytes, bd.Scan0, sliceHeight * rowBytes);
                }
                else
                {
                    for (int y = 0; y < sliceHeight; y++)
                    {
                        IntPtr dst = new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride);
                        Marshal.Copy(frame.Bgra, (startY + y) * rowBytes, dst, rowBytes);
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return bmp;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = 0; i < _bodyStrips.Count; i++)
            {
                if (_bodyStrips[i] != null) _bodyStrips[i].Dispose();
            }
            _bodyStrips.Clear();
            if (_footerBitmap != null)
            {
                _footerBitmap.Dispose();
                _footerBitmap = null;
            }
            _prevFrame = null;
        }
    }
}
