using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using LitePin;

internal static class StitcherTest
{
    private static int _failures;

    private static int Main()
    {
        Console.WriteLine("=== LitePin ScrollStitcher Automated Tests ===");

        TestStandardScrolling();
        TestStickyHeaderFooterAndScrollbar();
        TestDuplicateUpwardAndFastJump();
        BenchmarkLatency();

        if (_failures == 0)
        {
            Console.WriteLine("ALL TESTS PASSED!");
            return 0;
        }
        Console.WriteLine("FAILED: " + _failures + " test(s).");
        return 1;
    }

    private static Bitmap RenderSyntheticPage(int width, int height)
    {
        Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(248, 250, 252));
            using (Font hFont = new Font("Segoe UI", 13f, FontStyle.Bold))
            using (Font bFont = new Font("Segoe UI", 9.5f, FontStyle.Regular))
            using (Brush dark = new SolidBrush(Color.FromArgb(30, 41, 59)))
            using (Brush muted = new SolidBrush(Color.FromArgb(100, 116, 139)))
            {
                int y = 16;
                int card = 0;
                while (y < height - 20)
                {
                    int cardH = 95 + (card % 4) * 28;
                    Color accent = Color.FromArgb(40 + (card * 37) % 180, 90 + (card * 53) % 140, 120 + (card * 29) % 120);
                    using (Brush cardBg = new SolidBrush(Color.White))
                    using (Pen border = new Pen(Color.FromArgb(226, 232, 240), 1f))
                    using (Brush bar = new SolidBrush(accent))
                    {
                        g.FillRectangle(cardBg, 24, y, width - 64, cardH - 12);
                        g.DrawRectangle(border, 24, y, width - 64, cardH - 12);
                        g.FillRectangle(bar, 24, y, 6, cardH - 12);
                    }
                    g.DrawString(string.Format("Section #{0:D2} - Unique Heading {1}", card, (card * 7919) % 10000), hFont, dark, 42, y + 10);
                    g.DrawString(string.Format("Row Y={0}, checksum={1:X4}, testing crisp text alignment.", y, card * 1337), bFont, muted, 42, y + 40);
                    if (cardH > 110)
                    {
                        g.DrawString("Additional paragraph content for realistic vertical texture variation.", bFont, muted, 42, y + 64);
                    }
                    y += cardH;
                    card++;
                }
            }
        }
        return bmp;
    }

    private static Bitmap SliceViewport(Bitmap page, int scrollY, int viewW, int viewH, int stickyTop, int stickyBot, bool drawScrollbar)
    {
        Bitmap vp = new Bitmap(viewW, viewH, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(vp))
        {
            // Draw scrollable interior
            int bodyH = viewH - stickyTop - stickyBot;
            g.DrawImage(page,
                new Rectangle(0, stickyTop, viewW, bodyH),
                new Rectangle(0, scrollY, viewW, bodyH),
                GraphicsUnit.Pixel);

            if (stickyTop > 0)
            {
                using (Brush hb = new SolidBrush(Color.FromArgb(15, 23, 42)))
                using (Font f = new Font("Segoe UI", 11f, FontStyle.Bold))
                using (Brush wb = new SolidBrush(Color.White))
                {
                    g.FillRectangle(hb, 0, 0, viewW, stickyTop);
                    g.DrawString("FIXED TOP NAVBAR  |  Home  Docs  Settings", f, wb, 16, stickyTop / 2 - 10);
                }
            }

            if (stickyBot > 0)
            {
                int fy = viewH - stickyBot;
                using (Brush fb = new SolidBrush(Color.FromArgb(30, 41, 59)))
                using (Font f = new Font("Segoe UI", 9.5f, FontStyle.Regular))
                using (Brush wb = new SolidBrush(Color.FromArgb(203, 213, 225)))
                {
                    g.FillRectangle(fb, 0, fy, viewW, stickyBot);
                    g.DrawString("Fixed bottom status bar - Type a message...", f, wb, 16, fy + stickyBot / 2 - 8);
                }
            }

            if (drawScrollbar)
            {
                int trackX = viewW - 14;
                using (Brush track = new SolidBrush(Color.FromArgb(226, 232, 240)))
                using (Brush thumb = new SolidBrush(Color.FromArgb(100, 116, 139)))
                {
                    g.FillRectangle(track, trackX, stickyTop, 14, bodyH);
                    double frac = (double)scrollY / Math.Max(1, page.Height - bodyH);
                    int thumbH = Math.Max(28, bodyH / 5);
                    int thumbY = stickyTop + (int)((bodyH - thumbH) * frac);
                    g.FillRectangle(thumb, trackX + 2, thumbY, 10, thumbH);
                }
            }
        }
        return vp;
    }

    private static double MeanPixelError(Bitmap a, Bitmap b, int xStart, int xEnd, int yStart, int yEnd)
    {
        long sum = 0;
        long cnt = 0;
        for (int y = yStart; y < yEnd; y += 2)
        {
            for (int x = xStart; x < xEnd; x += 2)
            {
                Color ca = a.GetPixel(x, y);
                Color cb = b.GetPixel(x, y);
                sum += Math.Abs(ca.R - cb.R) + Math.Abs(ca.G - cb.G) + Math.Abs(ca.B - cb.B);
                cnt += 3;
            }
        }
        return cnt > 0 ? (double)sum / cnt : 0.0;
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond)
        {
            Console.WriteLine("  [FAIL] " + msg);
            _failures++;
        }
        else
        {
            Console.WriteLine("  [PASS] " + msg);
        }
    }

    private static void TestStandardScrolling()
    {
        Console.WriteLine("[Test 1] Standard scrolling with variable step sizes");
        int w = 720, viewH = 540, pageH = 1800;
        int[] steps = { 120, 185, 63, 210, 95, 147 };

        using (Bitmap page = RenderSyntheticPage(w, pageH))
        using (ScrollStitcher stitcher = new ScrollStitcher())
        {
            int scrollY = 0;
            using (Bitmap f0 = SliceViewport(page, scrollY, w, viewH, 0, 0, false))
            {
                StitchResult r0 = stitcher.AddFrame(f0);
                Assert(r0.Status == StitchStatus.Initialized, "Frame 0 initialized");
            }

            foreach (int dy in steps)
            {
                scrollY += dy;
                using (Bitmap fn = SliceViewport(page, scrollY, w, viewH, 0, 0, false))
                {
                    StitchResult r = stitcher.AddFrame(fn);
                    Assert(r.Status == StitchStatus.Appended && r.DeltaY == dy,
                        string.Format("Step +{0}px detected as +{1}px (status={2})", dy, r.DeltaY, r.Status));
                }
            }

            int expectedH = viewH + scrollY;
            using (Bitmap finalImg = stitcher.BuildFinalBitmap())
            {
                Assert(finalImg.Height == expectedH, string.Format("Final height exact ({0} == {1})", finalImg.Height, expectedH));
                double err = MeanPixelError(finalImg, page, 0, w, 0, expectedH);
                Assert(err < 0.01, string.Format("Pixel-exact reconstruction (MAE={0:F4})", err));
            }
        }
    }

    private static void TestStickyHeaderFooterAndScrollbar()
    {
        Console.WriteLine("[Test 2] Sticky header (56px) + sticky footer (44px) + moving scrollbar");
        int w = 760, viewH = 560, stickyTop = 56, stickyBot = 44, pageH = 1800;
        int[] steps = { 110, 165, 92, 140 };

        using (Bitmap page = RenderSyntheticPage(w, pageH))
        using (ScrollStitcher stitcher = new ScrollStitcher())
        {
            int scrollY = 0;
            using (Bitmap f0 = SliceViewport(page, scrollY, w, viewH, stickyTop, stickyBot, true))
            {
                stitcher.AddFrame(f0);
            }

            foreach (int dy in steps)
            {
                scrollY += dy;
                using (Bitmap fn = SliceViewport(page, scrollY, w, viewH, stickyTop, stickyBot, true))
                {
                    StitchResult r = stitcher.AddFrame(fn);
                    Assert(r.Status == StitchStatus.Appended && Math.Abs(r.DeltaY - dy) <= 1,
                        string.Format("Sticky step +{0}px -> detected +{1}px (topFix={2}, botFix={3})",
                            dy, r.DeltaY, r.StickyTop, r.StickyBottom));
                }
            }

            int expectedH = viewH + scrollY;
            using (Bitmap finalImg = stitcher.BuildFinalBitmap())
            {
                Assert(Math.Abs(finalImg.Height - expectedH) <= 2,
                    string.Format("Final height matches ({0} vs {1})", finalImg.Height, expectedH));
                // Check interior body pixels (excluding header, footer, and right scrollbar)
                int bodyH = finalImg.Height - stickyTop - stickyBot;
                using (Bitmap expectedBody = new Bitmap(w, bodyH, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(expectedBody))
                    {
                        g.DrawImage(page, new Rectangle(0, 0, w, bodyH), new Rectangle(0, 0, w, bodyH), GraphicsUnit.Pixel);
                    }
                    // Compare interior against expectedBody
                    long diffSum = 0, cnt = 0;
                    for (int y = 0; y < bodyH; y += 3)
                    {
                        for (int x = 10; x < w - 24; x += 3)
                        {
                            Color c1 = finalImg.GetPixel(x, stickyTop + y);
                            Color c2 = expectedBody.GetPixel(x, y);
                            diffSum += Math.Abs(c1.R - c2.R) + Math.Abs(c1.G - c2.G) + Math.Abs(c1.B - c2.B);
                            cnt += 3;
                        }
                    }
                    double mae = (double)diffSum / cnt;
                    Assert(mae < 0.5, string.Format("Sticky body seamless without duplicate headers/footers (MAE={0:F4})", mae));
                }
            }
        }
    }

    private static void TestDuplicateUpwardAndFastJump()
    {
        Console.WriteLine("[Test 3] Duplicate frame, upward scroll, fast jump rejection & recovery");
        int w = 640, viewH = 480, pageH = 2200;
        using (Bitmap page = RenderSyntheticPage(w, pageH))
        using (ScrollStitcher stitcher = new ScrollStitcher())
        {
            using (Bitmap f0 = SliceViewport(page, 200, w, viewH, 0, 0, false))
            {
                stitcher.AddFrame(f0);
                // Duplicate frame
                StitchResult dup = stitcher.AddFrame(f0);
                Assert(dup.Status == StitchStatus.NoChange, "Duplicate frame returns NoChange");
            }

            // Upward scroll (from 200 -> 120)
            using (Bitmap fUp = SliceViewport(page, 120, w, viewH, 0, 0, false))
            {
                StitchResult rUp = stitcher.AddFrame(fUp);
                Assert(rUp.Status == StitchStatus.ScrolledUpIgnored, "Upward scroll ignored cleanly (status=" + rUp.Status + ")");
            }

            // Fast jump with zero overlap (200 -> 900)
            using (Bitmap fJump = SliceViewport(page, 900, w, viewH, 0, 0, false))
            {
                StitchResult rJump = stitcher.AddFrame(fJump);
                Assert(rJump.Status == StitchStatus.TooFastOrNoMatch, "Zero-overlap fast jump rejected (status=" + rJump.Status + ")");
            }

            // Recovery scroll back to valid overlap (200 -> 350, dy = 150)
            using (Bitmap fRec = SliceViewport(page, 350, w, viewH, 0, 0, false))
            {
                StitchResult rRec = stitcher.AddFrame(fRec);
                Assert(rRec.Status == StitchStatus.Appended && rRec.DeltaY == 150,
                    string.Format("Recovery frame stitches accurately (+{0}px)", rRec.DeltaY));
            }
        }
    }

    private static void BenchmarkLatency()
    {
        Console.WriteLine("[Test 4] Performance benchmark (1000x700 viewport)");
        int w = 1000, viewH = 700, pageH = 3000;
        using (Bitmap page = RenderSyntheticPage(w, pageH))
        using (ScrollStitcher stitcher = new ScrollStitcher())
        {
            using (Bitmap f0 = SliceViewport(page, 0, w, viewH, 0, 0, false))
            {
                stitcher.AddFrame(f0);
            }

            Stopwatch sw = Stopwatch.StartNew();
            int frames = 10;
            for (int i = 1; i <= frames; i++)
            {
                using (Bitmap fi = SliceViewport(page, i * 180, w, viewH, 0, 0, false))
                {
                    stitcher.AddFrame(fi);
                }
            }
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / frames;
            Console.WriteLine(string.Format("  Average stitch time per 1000x700 frame: {0:F1} ms", avgMs));
            Assert(avgMs < 80.0, string.Format("Stitch latency fast enough for real-time ({0:F1} ms < 80 ms)", avgMs));
        }
    }
}
