using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using LitePin;

internal static class TranslateTest
{
    private static int _failures;

    private static int Main()
    {
        Console.WriteLine("=== LitePin End-to-End Image Translation Tests ===");
        try
        {
            TestJsonArrayParsing();
            TestEnglishDarkPageToChineseOverlay();
            TestAutoChineseToEnglish();
            TestGeminiInvalidKeyAutoFallback();
        }
        finally
        {
            RapidOcrClient.Shutdown();
        }

        if (_failures == 0)
        {
            Console.WriteLine("ALL TRANSLATION TESTS PASSED!");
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

    private static void TestJsonArrayParsing()
    {
        Console.WriteLine("[Test 0] Gemini / Gemma JSON array parser");
        string[] a = TranslateService.ParseJsonStringArray("[\"设置\", \"常规\"]", 2);
        Assert(a != null && a[0] == "设置" && a[1] == "常规", "Parses clean JSON array");

        string[] b = TranslateService.ParseJsonStringArray("```json\n[\"性能设置\", \"保存更改\"]\n```", 2);
        Assert(b != null && b[0] == "性能设置" && b[1] == "保存更改", "Strips markdown code fences cleanly");
    }

    private static void TestGeminiInvalidKeyAutoFallback()
    {
        Console.WriteLine("[Test 3] Automatic fallback from Gemini error to Google Translate");
        AppConfig badCfg = new AppConfig
        {
            TranslateEngine = TranslateEngineMode.GeminiApi,
            GeminiApiKey = "invalid-test-key",
            GeminiModel = "gemini-3.5-flash-lite"
        };
        string res = TranslateService.TranslateTextAsync("Settings", badCfg, "zh-CN").GetAwaiter().GetResult();
        Console.WriteLine("  Fallback translated: " + res);
        Assert(!string.IsNullOrEmpty(res) && res.Contains("设置"), "Seamlessly fell back to Google Translate when Gemini failed");
    }

    private static void TestEnglishDarkPageToChineseOverlay()
    {
        Console.WriteLine("[Test 1] Dark-mode English webpage -> OCR -> Paragraph group -> Chinese overlay");
        using (Bitmap bmp = new Bitmap(720, 260, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(18, 22, 30));
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                using (Font hFont = new Font("Segoe UI", 16f, FontStyle.Bold))
                using (Font bFont = new Font("Segoe UI", 11.5f, FontStyle.Regular))
                using (Brush white = new SolidBrush(Color.FromArgb(240, 244, 248)))
                using (Brush gray = new SolidBrush(Color.FromArgb(203, 213, 225)))
                {
                    g.DrawString("Performance Settings", hFont, white, 24, 20);
                    g.DrawString("Enable hardware acceleration to improve scrolling screenshot speed", bFont, gray, 24, 72);
                    g.DrawString("and reduce memory usage when capturing long web pages.", bFont, gray, 24, 98);
                    g.DrawString("Save Changes", bFont, white, 24, 165);
                }
            }

            OcrOutput ocr = OcrService.RecognizeAsync(bmp, null, OcrEngineMode.Auto).GetAwaiter().GetResult();
            Assert(ocr != null && ocr.Lines != null && ocr.Lines.Count >= 4, "OCR detected English lines (" + (ocr != null ? ocr.LineCount : 0) + ")");

            ImageTranslationOutput trans = TranslateService.TranslateImageLinesAsync(bmp, ocr.Lines).GetAwaiter().GetResult();
            Assert(string.IsNullOrEmpty(trans.ErrorMessage), "No translation error (" + trans.ErrorMessage + ")");
            Assert(trans.TargetLanguage == "zh-CN", "Auto target language is zh-CN");
            Assert(trans.Blocks.Count == 3, "Merged 2-line wrapped paragraph into 1 block (total 3 blocks, got " + trans.Blocks.Count + ")");

            foreach (TranslatedBlock b in trans.Blocks)
            {
                Console.WriteLine(string.Format("  [{0}] BG=({1},{2},{3}) -> {4}",
                    b.OriginalText, b.BackgroundColor.R, b.BackgroundColor.G, b.BackgroundColor.B, b.TranslatedText));
                Assert(b.BackgroundColor.R < 50 && b.TextColor.R > 200, "Dark background sampled with light text color");
                Assert(!string.IsNullOrEmpty(b.TranslatedText) && b.TranslatedText != b.OriginalText, "Translated into Chinese");
            }

            using (Bitmap rendered = PinWindowForm.RenderTranslatedBitmap(bmp, trans.Blocks))
            {
                Assert(rendered.Width == bmp.Width && rendered.Height == bmp.Height, "Rendered translated overlay bitmap cleanly");
            }
        }
    }

    private static void TestAutoChineseToEnglish()
    {
        Console.WriteLine("[Test 2] Auto-detect Chinese -> English text translation");
        string res = TranslateService.TranslateTextAsync("轻量化长截屏工具").GetAwaiter().GetResult();
        Console.WriteLine("  Translated: " + res);
        Assert(!string.IsNullOrEmpty(res) && res.IndexOf("screenshot", StringComparison.OrdinalIgnoreCase) >= 0,
            "Chinese auto-translated to English cleanly");
    }
}
