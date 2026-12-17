using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LitePin
{
    internal sealed class TranslatedBlock
    {
        public RectangleF Bounds;         // Original image pixel coordinates
        public string OriginalText;
        public string TranslatedText;
        public Color BackgroundColor;
        public Color TextColor;
        public float EstimatedLineHeight;
        public bool IsMultiLine;
    }

    internal sealed class ImageTranslationOutput
    {
        public List<TranslatedBlock> Blocks = new List<TranslatedBlock>();
        public string TargetLanguage;
        public string EngineUsed;
        public string ErrorMessage;
    }

    internal sealed class GeminiTestResult
    {
        public bool Success;
        public long ElapsedMs;
        public string Message;
    }

    /// <summary>
    /// Zero-dependency translation service supporting:
    /// - Google Gemini REST API (context-aware JSON batch translation, e.g. gemini-3.5-flash-lite / gemma-4)
    /// - Free Google Translate multi-endpoint automatic fallback
    /// - Smart OCR paragraph merging and local background/foreground color sampling.
    /// </summary>
    internal static class TranslateService
    {
        private static readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        public const string DefaultGeminiBaseUrl = "https://generativelanguage.googleapis.com/v1beta";

        static TranslateService()
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            }
            catch { }
        }

        public static string PickTargetLanguage(string sampleText)
        {
            if (string.IsNullOrEmpty(sampleText)) return "zh-CN";
            int cjk = 0;
            int latin = 0;
            for (int i = 0; i < sampleText.Length; i++)
            {
                char c = sampleText[i];
                if (c >= 0x4E00 && c <= 0x9FFF) cjk++;
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) latin++;
            }
            if (cjk >= 4 && cjk > latin) return "en";
            return "zh-CN";
        }

        public static Task<GeminiTestResult> TestGeminiConnectionAsync(string apiKey, string model, string baseUrl)
        {
            return Task.Run(() =>
            {
                if (string.IsNullOrWhiteSpace(apiKey))
                {
                    return new GeminiTestResult { Success = false, Message = "请先填写 Gemini API Key。" };
                }
                if (string.IsNullOrWhiteSpace(model))
                {
                    return new GeminiTestResult { Success = false, Message = "请填写模型 ID。" };
                }

                Stopwatch sw = Stopwatch.StartNew();
                string err;
                string[] res = TryGeminiBatch(new[] { "Settings", "General" }, "zh-CN", apiKey.Trim(), model.Trim(), baseUrl, out err);
                sw.Stop();

                if (res != null && res.Length == 2)
                {
                    return new GeminiTestResult
                    {
                        Success = true,
                        ElapsedMs = sw.ElapsedMilliseconds,
                        Message = string.Format("连接成功 ({0} ms)：Settings → {1}，General → {2}",
                            sw.ElapsedMilliseconds, res[0], res[1])
                    };
                }

                return new GeminiTestResult
                {
                    Success = false,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Message = string.IsNullOrEmpty(err) ? "连接失败，请检查 Key、模型 ID 与网络。" : err
                };
            });
        }

        public static Task<string> TranslateTextAsync(string text, AppConfig config = null, string targetLang = null)
        {
            return Task.Run(() =>
            {
                if (string.IsNullOrWhiteSpace(text)) return "";
                string tl = string.IsNullOrEmpty(targetLang) ? PickTargetLanguage(text) : targetLang;
                string[] lines = text.Replace("\r\n", "\n").Split('\n');
                string engineUsed;
                string[] translated = TranslateBatchWithRouting(lines, tl, config, out engineUsed);
                return translated != null ? string.Join(Environment.NewLine, translated) : null;
            });
        }

        public static Task<ImageTranslationOutput> TranslateImageLinesAsync(
            Bitmap sourceImage, IList<OcrLineBox> ocrLines, AppConfig config = null, string targetLang = null)
        {
            Bitmap imgCopy = new Bitmap(sourceImage);
            List<OcrLineBox> linesCopy = ocrLines != null ? new List<OcrLineBox>(ocrLines) : new List<OcrLineBox>();

            return Task.Run(() =>
            {
                try
                {
                    if (linesCopy.Count == 0)
                    {
                        return new ImageTranslationOutput { ErrorMessage = "未检测到可翻译的文字。" };
                    }

                    List<TranslatedBlock> blocks = GroupLinesIntoBlocks(imgCopy, linesCopy);
                    if (blocks.Count == 0)
                    {
                        return new ImageTranslationOutput { ErrorMessage = "未检测到可翻译的文字。" };
                    }

                    StringBuilder sample = new StringBuilder();
                    string[] originals = new string[blocks.Count];
                    for (int i = 0; i < blocks.Count; i++)
                    {
                        originals[i] = blocks[i].OriginalText;
                        sample.Append(blocks[i].OriginalText).Append(' ');
                    }

                    string tl = string.IsNullOrEmpty(targetLang) ? PickTargetLanguage(sample.ToString()) : targetLang;
                    string engineUsed;
                    string[] translated = TranslateBatchWithRouting(originals, tl, config, out engineUsed);

                    if (translated == null || translated.Length == 0)
                    {
                        return new ImageTranslationOutput
                        {
                            TargetLanguage = tl,
                            EngineUsed = engineUsed,
                            ErrorMessage = "翻译请求失败，请检查网络连接或 API 设置后重试。"
                        };
                    }

                    for (int i = 0; i < blocks.Count; i++)
                    {
                        blocks[i].TranslatedText = i < translated.Length && !string.IsNullOrEmpty(translated[i])
                            ? translated[i].Trim()
                            : blocks[i].OriginalText;
                    }

                    return new ImageTranslationOutput
                    {
                        Blocks = blocks,
                        TargetLanguage = tl,
                        EngineUsed = engineUsed,
                        ErrorMessage = null
                    };
                }
                catch (Exception ex)
                {
                    return new ImageTranslationOutput { ErrorMessage = "翻译失败: " + ex.Message };
                }
                finally
                {
                    imgCopy.Dispose();
                }
            });
        }

        private static string[] TranslateBatchWithRouting(string[] texts, string targetLang, AppConfig config, out string engineUsed)
        {
            bool useGemini = config != null
                && config.TranslateEngine == TranslateEngineMode.GeminiApi
                && !string.IsNullOrWhiteSpace(config.GeminiApiKey);

            if (useGemini)
            {
                string model = string.IsNullOrWhiteSpace(config.GeminiModel) ? "gemini-3.5-flash-lite" : config.GeminiModel.Trim();
                string err;
                string[] geminiOut = TryGeminiChunked(texts, targetLang, config.GeminiApiKey.Trim(), model, config.GeminiBaseUrl, out err);
                if (geminiOut != null)
                {
                    engineUsed = "Gemini";
                    return geminiOut;
                }

                // Automatic fallback to free Google Translate if Gemini hits quota/network error
                string[] fb = TranslateBatchGoogle(texts, targetLang);
                engineUsed = fb != null ? "Google 兜底" : "Gemini 失败";
                return fb;
            }

            engineUsed = "Google";
            return TranslateBatchGoogle(texts, targetLang);
        }

        private static string[] TryGeminiChunked(string[] texts, string targetLang, string apiKey, string model, string baseUrl, out string error)
        {
            error = null;
            if (texts == null || texts.Length == 0) return new string[0];

            List<string> results = new List<string>(texts.Length);
            int idx = 0;
            while (idx < texts.Length)
            {
                List<string> chunk = new List<string>();
                int chars = 0;
                // Keep batch comfortably sized (~60 items / ~3500 chars) -> 1 single request for almost all screenshots!
                while (idx < texts.Length && (chunk.Count == 0 || (chars + texts[idx].Length < 3500 && chunk.Count < 60)))
                {
                    string clean = (texts[idx] ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                    chunk.Add(clean);
                    chars += clean.Length + 4;
                    idx++;
                }

                string[] chunkOut = TryGeminiBatch(chunk.ToArray(), targetLang, apiKey, model, baseUrl, out error);
                if (chunkOut == null) return null;
                results.AddRange(chunkOut);
            }
            return results.ToArray();
        }

        private static string[] TryGeminiBatch(string[] items, string targetLang, string apiKey, string model, string baseUrl, out string error)
        {
            error = null;
            try
            {
                string rootUrl = string.IsNullOrWhiteSpace(baseUrl) ? DefaultGeminiBaseUrl : baseUrl.Trim().TrimEnd('/');
                string url = string.Format("{0}/models/{1}:generateContent", rootUrl, Uri.EscapeDataString(model));

                string targetName = targetLang == "en" ? "natural, concise English" : "natural, idiomatic Simplified Chinese";
                string inputJson = _json.Serialize(items);
                string prompt = string.Format(
                    "You are a UI and document screenshot translator. Translate every string in the JSON array below into {0}. " +
                    "Use context across all items so UI labels are idiomatic (e.g., Settings -> 设置, General -> 常规). " +
                    "Keep code identifiers, file paths, keyboard shortcuts, URLs, and product names intact when appropriate. " +
                    "Return ONLY a valid JSON array of strings with the EXACT same length ({1}) and order. No markdown fences, no explanations.\n" +
                    "Input:\n{2}",
                    targetName, items.Length, inputJson);

                Dictionary<string, object> genCfg = new Dictionary<string, object>
                {
                    { "temperature", 0.1 }
                };
                // Gemini models support strict JSON mime mode; Gemma models may reject responseMimeType so omit for Gemma
                if (model.StartsWith("gemini", StringComparison.OrdinalIgnoreCase))
                {
                    genCfg["responseMimeType"] = "application/json";
                }

                Dictionary<string, object> payload = new Dictionary<string, object>
                {
                    {
                        "contents", new object[]
                        {
                            new Dictionary<string, object>
                            {
                                { "parts", new object[] { new Dictionary<string, object> { { "text", prompt } } } }
                            }
                        }
                    },
                    { "generationConfig", genCfg }
                };

                string reqBody = _json.Serialize(payload);
                string respBody = HttpPostJson(url, reqBody, apiKey, out error);
                if (string.IsNullOrEmpty(respBody)) return null;

                string modelText = ExtractGeminiResponseText(respBody);
                if (string.IsNullOrEmpty(modelText))
                {
                    error = "模型返回为空。";
                    return null;
                }

                string[] parsed = ParseJsonStringArray(modelText, items.Length);
                if (parsed == null)
                {
                    error = "模型输出格式解析失败。";
                    return null;
                }
                return parsed;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static string HttpPostJson(string url, string jsonBody, string apiKey, out string error)
        {
            error = null;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Headers["x-goog-api-key"] = apiKey;
            req.UserAgent = "LitePin/1.0";
            req.Timeout = 18000;
            req.ReadWriteTimeout = 18000;

            byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
            req.ContentLength = bytes.Length;
            using (Stream s = req.GetRequestStream())
            {
                s.Write(bytes, 0, bytes.Length);
            }

            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream rs = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(rs, Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    string body = "";
                    try
                    {
                        using (Stream es = errResp.GetResponseStream())
                        using (StreamReader sr = new StreamReader(es, Encoding.UTF8))
                        {
                            body = sr.ReadToEnd();
                        }
                    }
                    catch { }

                    string apiMsg = ExtractGeminiErrorMessage(body);
                    error = string.Format("HTTP {0}: {1}", (int)errResp.StatusCode,
                        string.IsNullOrEmpty(apiMsg) ? errResp.StatusDescription : apiMsg);
                }
                else
                {
                    error = "网络错误: " + wex.Message;
                }
                return null;
            }
        }

        private static string ExtractGeminiErrorMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                Dictionary<string, object> root = _json.Deserialize<Dictionary<string, object>>(body);
                if (root != null && root.ContainsKey("error"))
                {
                    Dictionary<string, object> errObj = root["error"] as Dictionary<string, object>;
                    if (errObj != null && errObj.ContainsKey("message"))
                    {
                        return Convert.ToString(errObj["message"]);
                    }
                }
            }
            catch { }
            return body.Length > 160 ? body.Substring(0, 160) : body;
        }

        private static string ExtractGeminiResponseText(string respJson)
        {
            Dictionary<string, object> root = _json.Deserialize<Dictionary<string, object>>(respJson);
            if (root == null || !root.ContainsKey("candidates")) return null;
            ArrayList candidates = root["candidates"] as ArrayList;
            if (candidates == null || candidates.Count == 0) return null;

            Dictionary<string, object> c0 = candidates[0] as Dictionary<string, object>;
            if (c0 == null || !c0.ContainsKey("content")) return null;
            Dictionary<string, object> content = c0["content"] as Dictionary<string, object>;
            if (content == null || !content.ContainsKey("parts")) return null;
            ArrayList parts = content["parts"] as ArrayList;
            if (parts == null || parts.Count == 0) return null;

            StringBuilder sb = new StringBuilder();
            foreach (object p in parts)
            {
                Dictionary<string, object> pd = p as Dictionary<string, object>;
                if (pd != null && pd.ContainsKey("text") && pd["text"] != null)
                {
                    sb.Append(Convert.ToString(pd["text"]));
                }
            }
            return sb.ToString().Trim();
        }

        public static string[] ParseJsonStringArray(string rawText, int expectedCount)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return null;
            string s = rawText.Trim();

            // Strip markdown code fences if a non-JSON-mode model (e.g. Gemma) wrapped the array
            if (s.StartsWith("```"))
            {
                int firstNl = s.IndexOf('\n');
                if (firstNl >= 0) s = s.Substring(firstNl + 1);
                int lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
                if (lastFence >= 0) s = s.Substring(0, lastFence);
                s = s.Trim();
            }

            int start = s.IndexOf('[');
            int end = s.LastIndexOf(']');
            if (start < 0 || end <= start) return null;
            string arrayJson = s.Substring(start, end - start + 1);

            try
            {
                ArrayList arr = _json.Deserialize<ArrayList>(arrayJson);
                if (arr == null || arr.Count == 0) return null;

                string[] outArr = new string[expectedCount];
                for (int i = 0; i < expectedCount; i++)
                {
                    outArr[i] = (i < arr.Count && arr[i] != null) ? Convert.ToString(arr[i]).Trim() : "";
                }
                return outArr;
            }
            catch
            {
                return null;
            }
        }

        private static List<TranslatedBlock> GroupLinesIntoBlocks(Bitmap img, List<OcrLineBox> rawLines)
        {
            List<OcrLineBox> sorted = new List<OcrLineBox>(rawLines);
            sorted.Sort((a, b) =>
            {
                float cyA = a.Bounds.Top + a.Bounds.Height * 0.5f;
                float cyB = b.Bounds.Top + b.Bounds.Height * 0.5f;
                float tol = Math.Min(a.Bounds.Height, b.Bounds.Height) * 0.45f;
                if (Math.Abs(cyA - cyB) <= tol) return a.Bounds.Left.CompareTo(b.Bounds.Left);
                return a.Bounds.Top.CompareTo(b.Bounds.Top);
            });

            List<List<OcrLineBox>> groups = new List<List<OcrLineBox>>();
            foreach (OcrLineBox line in sorted)
            {
                string txt = (line.Text ?? "").Trim();
                if (txt.Length == 0) continue;

                List<OcrLineBox> targetGroup = null;
                for (int gi = groups.Count - 1; gi >= Math.Max(0, groups.Count - 4); gi--)
                {
                    List<OcrLineBox> g = groups[gi];
                    OcrLineBox prev = g[g.Count - 1];
                    if (ShouldMergeIntoParagraph(prev, line))
                    {
                        targetGroup = g;
                        break;
                    }
                }

                if (targetGroup != null) targetGroup.Add(line);
                else groups.Add(new List<OcrLineBox> { line });
            }

            List<TranslatedBlock> blocks = new List<TranslatedBlock>(groups.Count);
            foreach (List<OcrLineBox> g in groups)
            {
                RectangleF union = g[0].Bounds;
                float hSum = 0f;
                StringBuilder sb = new StringBuilder();

                for (int i = 0; i < g.Count; i++)
                {
                    union = RectangleF.Union(union, g[i].Bounds);
                    hSum += g[i].Bounds.Height;
                    string t = g[i].Text.Trim();
                    if (i > 0 && sb.Length > 0 && t.Length > 0)
                    {
                        char prevEnd = sb[sb.Length - 1];
                        if (prevEnd == '-' && sb.Length > 1 && char.IsLetter(sb[sb.Length - 2]))
                        {
                            sb.Length--;
                        }
                        else if (!(OcrService.IsCjkOrCjkPunct(prevEnd) || OcrService.IsCjkOrCjkPunct(t[0])))
                        {
                            sb.Append(' ');
                        }
                    }
                    sb.Append(t);
                }

                Color bgColor, fgColor;
                SampleLocalColors(img, union, out bgColor, out fgColor);

                blocks.Add(new TranslatedBlock
                {
                    Bounds = union,
                    OriginalText = sb.ToString(),
                    TranslatedText = "",
                    BackgroundColor = bgColor,
                    TextColor = fgColor,
                    EstimatedLineHeight = hSum / g.Count,
                    IsMultiLine = g.Count > 1
                });
            }

            return blocks;
        }

        private static bool ShouldMergeIntoParagraph(OcrLineBox prev, OcrLineBox next)
        {
            float avgH = (prev.Bounds.Height + next.Bounds.Height) * 0.5f;
            if (avgH < 6f) return false;

            float hRatio = Math.Max(prev.Bounds.Height, next.Bounds.Height) / Math.Max(1f, Math.Min(prev.Bounds.Height, next.Bounds.Height));
            if (hRatio > 1.28f) return false;

            float vGap = next.Bounds.Top - prev.Bounds.Bottom;
            if (vGap < -avgH * 0.25f || vGap > avgH * 0.68f) return false;

            if (Math.Abs(next.Bounds.Left - prev.Bounds.Left) > Math.Max(26f, avgH * 1.4f)) return false;
            float overlapX = Math.Min(prev.Bounds.Right, next.Bounds.Right) - Math.Max(prev.Bounds.Left, next.Bounds.Left);
            if (overlapX < Math.Min(prev.Bounds.Width, next.Bounds.Width) * 0.35f) return false;

            string pt = (prev.Text ?? "").Trim();
            string nt = (next.Text ?? "").Trim();
            if (pt.Length < 18) return false;
            if (nt.StartsWith("•") || nt.StartsWith("-") || nt.StartsWith("*") || nt.StartsWith("·")) return false;
            if (pt.EndsWith(".") || pt.EndsWith("。") || pt.EndsWith("!") || pt.EndsWith("?") || pt.EndsWith(":") || pt.EndsWith("："))
                return false;

            return true;
        }

        private static void SampleLocalColors(Bitmap img, RectangleF bounds, out Color bgColor, out Color textColor)
        {
            int w = img.Width;
            int h = img.Height;
            int x0 = Math.Max(0, (int)Math.Floor(bounds.Left) - 2);
            int y0 = Math.Max(0, (int)Math.Floor(bounds.Top) - 2);
            int x1 = Math.Min(w - 1, (int)Math.Ceiling(bounds.Right) + 2);
            int y1 = Math.Min(h - 1, (int)Math.Ceiling(bounds.Bottom) + 2);

            List<int> rList = new List<int>();
            List<int> gList = new List<int>();
            List<int> bList = new List<int>();

            int stepX = Math.Max(1, (x1 - x0) / 16);
            int stepY = Math.Max(1, (y1 - y0) / 8);

            for (int x = x0; x <= x1; x += stepX)
            {
                AddPixel(img, x, y0, rList, gList, bList);
                AddPixel(img, x, y1, rList, gList, bList);
            }
            for (int y = y0; y <= y1; y += stepY)
            {
                AddPixel(img, x0, y, rList, gList, bList);
                AddPixel(img, x1, y, rList, gList, bList);
            }

            if (rList.Count == 0)
            {
                bgColor = Color.White;
                textColor = Color.FromArgb(18, 22, 28);
                return;
            }

            rList.Sort();
            gList.Sort();
            bList.Sort();
            int mid = rList.Count / 2;
            int br = rList[mid];
            int bg = gList[mid];
            int bb = bList[mid];

            bgColor = Color.FromArgb(245, br, bg, bb);
            int lum = (br * 77 + bg * 150 + bb * 29) >> 8;
            textColor = lum < 130
                ? Color.FromArgb(242, 246, 250)
                : Color.FromArgb(17, 24, 39);
        }

        private static void AddPixel(Bitmap img, int x, int y, List<int> rList, List<int> gList, List<int> bList)
        {
            if (x < 0 || x >= img.Width || y < 0 || y >= img.Height) return;
            Color c = img.GetPixel(x, y);
            rList.Add(c.R);
            gList.Add(c.G);
            bList.Add(c.B);
        }

        private static string[] TranslateBatchGoogle(string[] texts, string targetLang)
        {
            if (texts == null || texts.Length == 0) return new string[0];

            List<string> results = new List<string>(texts.Length);
            int idx = 0;
            while (idx < texts.Length)
            {
                List<string> chunk = new List<string>();
                int charCount = 0;
                while (idx < texts.Length && (chunk.Count == 0 || (charCount + texts[idx].Length < 1800 && chunk.Count < 35)))
                {
                    string clean = (texts[idx] ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                    chunk.Add(clean);
                    charCount += clean.Length + 1;
                    idx++;
                }

                string[] chunkOut = TranslateChunkGoogleWithFallback(chunk.ToArray(), targetLang);
                if (chunkOut == null) return null;
                results.AddRange(chunkOut);
            }
            return results.ToArray();
        }

        private static string[] TranslateChunkGoogleWithFallback(string[] chunk, string targetLang)
        {
            string joined = string.Join("\n", chunk);

            string res = TryGoogleSinglePost("https://translate.google.com/translate_a/single?client=dict-chrome-ex&sl=auto&tl=" + Uri.EscapeDataString(targetLang) + "&dt=t", joined);
            if (!string.IsNullOrEmpty(res))
            {
                string[] split = SplitPreservingCount(res, chunk.Length);
                if (split != null) return split;
            }

            res = TryGoogleClients5Post("https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl=auto&tl=" + Uri.EscapeDataString(targetLang), joined);
            if (!string.IsNullOrEmpty(res))
            {
                string[] split = SplitPreservingCount(res, chunk.Length);
                if (split != null) return split;
            }

            res = TryGoogleSinglePost("https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=" + Uri.EscapeDataString(targetLang) + "&dt=t", joined);
            if (!string.IsNullOrEmpty(res))
            {
                string[] split = SplitPreservingCount(res, chunk.Length);
                if (split != null) return split;
            }

            return null;
        }

        private static string TryGoogleSinglePost(string url, string text)
        {
            try
            {
                string resp = HttpPostForm(url, "q=" + Uri.EscapeDataString(text));
                if (string.IsNullOrEmpty(resp)) return null;

                ArrayList root = _json.Deserialize<ArrayList>(resp);
                if (root == null || root.Count == 0) return null;
                ArrayList sentences = root[0] as ArrayList;
                if (sentences == null) return null;

                StringBuilder sb = new StringBuilder();
                foreach (object item in sentences)
                {
                    ArrayList seg = item as ArrayList;
                    if (seg != null && seg.Count > 0 && seg[0] != null)
                    {
                        sb.Append(Convert.ToString(seg[0]));
                    }
                }
                return sb.ToString();
            }
            catch
            {
                return null;
            }
        }

        private static string TryGoogleClients5Post(string url, string text)
        {
            try
            {
                string resp = HttpPostForm(url, "q=" + Uri.EscapeDataString(text));
                if (string.IsNullOrEmpty(resp)) return null;

                object parsed = _json.DeserializeObject(resp);
                ArrayList arr = parsed as ArrayList;
                if (arr != null && arr.Count > 0)
                {
                    if (arr[0] is string) return (string)arr[0];
                    ArrayList inner = arr[0] as ArrayList;
                    if (inner != null && inner.Count > 0 && inner[0] is string) return (string)inner[0];
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static string HttpPostForm(string url, string formBody)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/x-www-form-urlencoded; charset=utf-8";
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36";
            req.Timeout = 9000;
            req.ReadWriteTimeout = 9000;

            byte[] data = Encoding.UTF8.GetBytes(formBody);
            req.ContentLength = data.Length;
            using (Stream s = req.GetRequestStream())
            {
                s.Write(data, 0, data.Length);
            }

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream rs = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(rs, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        private static string[] SplitPreservingCount(string translatedJoined, int expectedCount)
        {
            string[] lines = translatedJoined.Replace("\r\n", "\n").Split('\n');
            if (lines.Length == expectedCount) return lines;

            List<string> cleaned = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string s = lines[i].Trim();
                if (s.Length > 0 || cleaned.Count < expectedCount) cleaned.Add(s);
            }
            if (cleaned.Count == expectedCount) return cleaned.ToArray();

            string[] outArr = new string[expectedCount];
            for (int i = 0; i < expectedCount; i++)
            {
                outArr[i] = i < cleaned.Count ? cleaned[i] : "";
            }
            if (cleaned.Count > expectedCount && expectedCount > 0)
            {
                StringBuilder tail = new StringBuilder(outArr[expectedCount - 1]);
                for (int i = expectedCount; i < cleaned.Count; i++)
                {
                    if (cleaned[i].Length > 0) tail.Append(" ").Append(cleaned[i]);
                }
                outArr[expectedCount - 1] = tail.ToString().Trim();
            }
            return outArr;
        }
    }
}
