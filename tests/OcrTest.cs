using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using LitePin;

internal static class OcrTest
{
    private static int _failures;

    private static int Main(string[] args)
    {
        Console.WriteLine("=== LitePin End-to-End RapidOCR (PP-OCRv6) & Selection Tests ===");
        Console.WriteLine("RapidOCR Available: " + RapidOcrClient.IsAvailable());
        Assert(RapidOcrClient.IsAvailable(), "RapidOCR local worker detected");

        try
        {
            TestMixedChineseAndEnglishAndSelection();
            TestDarkModeSmallWideUiScreenshot();
            TestLongImageChunkedOcr();

            if (args.Length > 0 && File.Exists(args[0]))
            {
                TestRealUserScreenshot(args[0]);
            }
        }
        finally
        {
            RapidOcrClient.Shutdown();
        }

        if (_failures == 0)
        {
            Console.WriteLine("ALL OCR TESTS PASSED!");
            return 0;
        }
        Console.WriteLine("FAILED: " + _failures + " test(s).");
        return 1;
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

    private static void TestMixedChineseAndEnglishAndSelection()
    {
        Console.WriteLine("[Test 1] Mixed Chinese + English RapidOCR & character-level drag selection");
        using (Bitmap bmp = new Bitmap(680, 180, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (Font f = new Font("Microsoft YaHei UI", 22f, FontStyle.Regular))
                using (Brush b = new SolidBrush(Color.Black))
                {
                    g.DrawString("LitePin 轻量化长截屏工具", f, b, 24, 28);
                    g.DrawString("支持区域截图、屏幕贴图与文字识别", f, b, 24, 92);
                }
            }

            OcrOutput res = OcrService.RecognizeAsync(bmp, null, OcrEngineMode.Auto).GetAwaiter().GetResult();
            Console.WriteLine("  Engine: " + res.EngineName);
            Console.WriteLine("  Text:   " + res.Text.Replace("\r\n", " | "));

            Assert(string.IsNullOrEmpty(res.ErrorMessage), "No OCR error");
            Assert(res.EngineName != null && res.EngineName.Contains("RapidOCR"), "Used RapidOCR engine");
            Assert(res.Lines != null && res.Lines.Count == 2, "Returned 2 structured lines");

            OcrTextSelector sel = new OcrTextSelector(res.Lines);
            RectangleF l1 = res.Lines[0].Bounds;
            RectangleF l2 = res.Lines[1].Bounds;

            sel.SelectLineAt(new PointF(l1.Left + 20, l1.Top + l1.Height / 2));
            string line1Txt = sel.GetSelectedText(false);
            Console.WriteLine("  Line 1 selected: " + line1Txt);
            Assert(line1Txt.Contains("LitePin") && line1Txt.Contains("轻量化长截屏工具"), "Line 1 exact ('" + line1Txt + "')");

            sel.BeginSelectionAt(new PointF(l1.Left + 4, l1.Top + l1.Height / 2));
            sel.UpdateSelectionTo(new PointF(l2.Right - 4, l2.Top + l2.Height / 2));
            string merged = sel.GetSelectedText(true);
            Console.WriteLine("  Merged selected: " + merged);
            Assert(!merged.Contains("\n") && merged.Contains("文字识别"), "Merged 2-line selection exact");
        }
    }

    private static void TestDarkModeSmallWideUiScreenshot()
    {
        Console.WriteLine("[Test 2] Dark-mode 1024x180 small 13px UI screenshot + bottom-edge line");
        using (Bitmap bmp = new Bitmap(1024, 180, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(11, 14, 20));
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                using (Font f = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular))
                using (Font fb = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold))
                using (Brush fg = new SolidBrush(Color.FromArgb(226, 232, 240)))
                {
                    g.DrawString("任何贴图打开后会自动在后台静默识字（不弹窗、不遮挡画面）。", f, fg, 24, 14);
                    g.DrawString("直接按住左键拖拽即可像网页一样蓝色高亮选词。", f, fg, 24, 54);
                    g.DrawString("双击文字直接选中整行；Ctrl+A 全选图上全部文字。", fb, fg, 24, 96);
                    g.DrawString("Alt+A 框选后点工具栏「文字」，直接在原图上高亮所有可复制文字行。", f, fg, 24, 152);
                }
            }

            OcrOutput res = OcrService.RecognizeAsync(bmp, null, OcrEngineMode.Auto).GetAwaiter().GetResult();
            Console.WriteLine("  " + res.Text.Replace("\r\n", " | "));
            Assert(res.Text.Contains("任何贴图打开后会自动在后台静默识字"), "Line 1 spotless");
            Assert(res.Text.Contains("直接按住左键拖拽即可像网页一样蓝色高亮选词"), "Line 2 spotless (zero broken chars)");
            Assert(res.Text.Contains("双击文字直接选中整行") && res.Text.Contains("Ctrl+A"), "Line 3 bold white + Ctrl+A spotless");
            Assert(res.Text.Contains("高亮所有可复制文字行"), "Line 4 bottom-edge spotless");
        }
    }

    private static void TestLongImageChunkedOcr()
    {
        Console.WriteLine("[Test 3] Long screenshot multi-chunk RapidOCR (700 x 3200 px)");
        using (Bitmap bmp = new Bitmap(700, 3200, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (Font f = new Font("Microsoft YaHei UI", 20f, FontStyle.Regular))
                using (Brush b = new SolidBrush(Color.Black))
                {
                    g.DrawString("顶部段落：第一段测试文本", f, b, 30, 80);
                    g.DrawString("中部段落：跨越分段边界的文字", f, b, 30, 2140);
                    g.DrawString("底部段落：长图最末尾内容", f, b, 30, 3050);
                }
            }

            OcrOutput res = OcrService.RecognizeAsync(bmp, null, OcrEngineMode.Auto).GetAwaiter().GetResult();
            Console.WriteLine("  Chunks=" + res.ChunkCount + " | " + res.Text.Replace("\r\n", " | "));
            Assert(res.ChunkCount >= 2, "Chunked long image (" + res.ChunkCount + " chunks)");
            Assert(res.Text.Contains("第一段测试文本") && res.Text.Contains("长图最末尾内容"), "Top & bottom recognized");
            OcrLineBox last = res.Lines[res.Lines.Count - 1];
            Assert(last.Bounds.Y > 3020 && last.Bounds.Y < 3120, "Bottom Y offset exact (" + last.Bounds.Y + ")");
        }
    }

    private static void TestRealUserScreenshot(string path)
    {
        Console.WriteLine("[Test 4] Real user uploaded screenshot end-to-end check");
        using (Bitmap bmp = new Bitmap(path))
        {
            OcrOutput res = OcrService.RecognizeAsync(bmp, null, OcrEngineMode.Auto).GetAwaiter().GetResult();
            OcrTextSelector sel = new OcrTextSelector(res.Lines);
            sel.SelectAll();
            string allText = sel.GetSelectedText(false);
            Console.WriteLine("  Selected all text via OcrTextSelector:");
            foreach (string ln in allText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                Console.WriteLine("    " + ln);
            }
            Assert(allText.Contains("自适应") && allText.Contains("高质量放大"), "Line 1 accurate");
            Assert(allText.Contains("深色模式自动反色") && allText.Contains("白底黑字后再识别"), "Line 2 accurate");
            Assert(allText.Contains("彻底解决顶边/底边最后一行被漏检的问题"), "Line 3 accurate");
            Assert(allText.Contains("OcrTest.cs") && allText.Contains("加粗行和贴底"), "Line 4 accurate");
            Assert(allText.Contains("坦诚说明"), "Bottom line detected");
        }
    }
}
