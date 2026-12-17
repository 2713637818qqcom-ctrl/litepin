using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace LitePin
{
    internal enum HotkeyPreset
    {
        AltKeys = 0,
        FunctionKeys = 1
    }

    internal enum OcrEngineMode
    {
        Auto = 0,       // Prefer local RapidOCR (PP-OCRv6), fallback to Windows OCR
        WindowsOcr = 1  // Force Windows built-in WinRT OCR
    }

    internal enum TranslateEngineMode
    {
        GoogleFree = 0,
        GeminiApi = 1
    }

    internal enum ThemeMode
    {
        System = 0,
        Light = 1,
        Dark = 2
    }

    /// <summary>
    /// Serializable global hotkey binding (modifiers + virtual key).
    /// </summary>
    internal struct HotkeyBinding : IEquatable<HotkeyBinding>
    {
        public uint Modifiers; // NativeMethods.MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_WIN
        public Keys Key;

        public bool IsEmpty { get { return Key == Keys.None; } }

        public HotkeyBinding(uint modifiers, Keys key)
        {
            Modifiers = key == Keys.None ? 0u : modifiers;
            Key = key;
        }

        public static HotkeyBinding None { get { return new HotkeyBinding(0, Keys.None); } }

        public bool Equals(HotkeyBinding other)
        {
            return Modifiers == other.Modifiers && Key == other.Key;
        }

        public override bool Equals(object obj)
        {
            return obj is HotkeyBinding && Equals((HotkeyBinding)obj);
        }

        public override int GetHashCode()
        {
            return ((int)Modifiers << 16) ^ (int)Key;
        }

        public override string ToString()
        {
            if (IsEmpty) return "";
            List<string> parts = new List<string>();
            if ((Modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((Modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
            if ((Modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((Modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");
            parts.Add(FormatKeyName(Key));
            return string.Join("+", parts.ToArray());
        }

        public string ToDisplayString()
        {
            return IsEmpty ? "未设置" : ToString();
        }

        public static HotkeyBinding Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return None;
            uint mods = 0;
            Keys key = Keys.None;

            string[] tokens = text.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in tokens)
            {
                string t = raw.Trim();
                if (t.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || t.Equals("Control", StringComparison.OrdinalIgnoreCase))
                    mods |= NativeMethods.MOD_CONTROL;
                else if (t.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                    mods |= NativeMethods.MOD_ALT;
                else if (t.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                    mods |= NativeMethods.MOD_SHIFT;
                else if (t.Equals("Win", StringComparison.OrdinalIgnoreCase))
                    mods |= NativeMethods.MOD_WIN;
                else
                    key = ParseKeyName(t);
            }

            if (key == Keys.None) return None;
            return new HotkeyBinding(mods, key);
        }

        public static bool IsFunctionOrSpecialStandaloneKey(Keys key)
        {
            return (key >= Keys.F1 && key <= Keys.F24)
                || key == Keys.PrintScreen
                || key == Keys.Pause
                || key == Keys.Insert;
        }

        private static string FormatKeyName(Keys key)
        {
            if (key >= Keys.D0 && key <= Keys.D9) return ((char)('0' + (key - Keys.D0))).ToString();
            if (key == Keys.Oemtilde) return "`";
            if (key == Keys.OemMinus) return "-";
            if (key == Keys.Oemplus) return "=";
            if (key == Keys.OemOpenBrackets) return "[";
            if (key == Keys.OemCloseBrackets) return "]";
            if (key == Keys.OemPipe) return "\\";
            if (key == Keys.OemSemicolon) return ";";
            if (key == Keys.OemQuotes) return "'";
            if (key == Keys.Oemcomma) return ",";
            if (key == Keys.OemPeriod) return ".";
            if (key == Keys.OemQuestion) return "/";
            if (key == Keys.PrintScreen) return "PrtSc";
            return key.ToString();
        }

        private static Keys ParseKeyName(string name)
        {
            if (name.Length == 1 && name[0] >= '0' && name[0] <= '9')
                return Keys.D0 + (name[0] - '0');
            if (name == "`") return Keys.Oemtilde;
            if (name == "-") return Keys.OemMinus;
            if (name == "=") return Keys.Oemplus;
            if (name == "[") return Keys.OemOpenBrackets;
            if (name == "]") return Keys.OemCloseBrackets;
            if (name == "\\") return Keys.OemPipe;
            if (name == ";") return Keys.OemSemicolon;
            if (name == "'") return Keys.OemQuotes;
            if (name == ",") return Keys.Oemcomma;
            if (name == ".") return Keys.OemPeriod;
            if (name == "/") return Keys.OemQuestion;
            if (name.Equals("PrtSc", StringComparison.OrdinalIgnoreCase)) return Keys.PrintScreen;

            Keys parsed;
            if (Enum.TryParse(name, true, out parsed)) return parsed;
            return Keys.None;
        }
    }

    internal sealed class AppConfig
    {
        public HotkeyBinding HotkeyCapture { get; set; }
        public HotkeyBinding HotkeyCapturePin { get; set; }
        public HotkeyBinding HotkeyLivePin { get; set; }
        public HotkeyBinding HotkeyLong { get; set; }
        public HotkeyBinding HotkeyOcr { get; set; }
        public HotkeyBinding HotkeyTranslate { get; set; }
        public HotkeyBinding HotkeyPin { get; set; }

        public int AutoScrollStepDelta { get; set; }
        public int AutoScrollIntervalMs { get; set; }
        public string LastSaveDirectory { get; set; }
        public string OcrLanguageTag { get; set; }
        public OcrEngineMode OcrEngine { get; set; }
        public TranslateEngineMode TranslateEngine { get; set; }
        public string GeminiApiKey { get; set; }
        public string GeminiModel { get; set; }
        public string GeminiBaseUrl { get; set; }
        public ThemeMode Theme { get; set; }

        private static string ConfigPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "LitePin");
                if (!Directory.Exists(dir))
                {
                    try { Directory.CreateDirectory(dir); } catch { }
                }
                return Path.Combine(dir, "config.ini");
            }
        }

        public AppConfig()
        {
            ApplyPreset(HotkeyPreset.AltKeys);
            AutoScrollStepDelta = -240;
            AutoScrollIntervalMs = 260;
            LastSaveDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            OcrLanguageTag = "";
            OcrEngine = OcrEngineMode.Auto;
            TranslateEngine = TranslateEngineMode.GoogleFree;
            GeminiApiKey = "";
            GeminiModel = "gemini-3.5-flash-lite";
            GeminiBaseUrl = "https://generativelanguage.googleapis.com/v1beta";
            Theme = ThemeMode.System;
        }

        public void ApplyPreset(HotkeyPreset preset)
        {
            if (preset == HotkeyPreset.FunctionKeys)
            {
                HotkeyCapture = new HotkeyBinding(0, Keys.F1);
                HotkeyCapturePin = new HotkeyBinding(NativeMethods.MOD_CONTROL, Keys.D1);
                HotkeyLivePin = new HotkeyBinding(NativeMethods.MOD_CONTROL, Keys.D2);
                HotkeyLong = new HotkeyBinding(0, Keys.F2);
                HotkeyPin = new HotkeyBinding(0, Keys.F3);
                HotkeyOcr = new HotkeyBinding(0, Keys.F4);
                HotkeyTranslate = new HotkeyBinding(0, Keys.F5);
            }
            else
            {
                HotkeyCapture = new HotkeyBinding(NativeMethods.MOD_ALT, Keys.A);
                HotkeyCapturePin = new HotkeyBinding(NativeMethods.MOD_CONTROL, Keys.D1);
                HotkeyLivePin = new HotkeyBinding(NativeMethods.MOD_CONTROL, Keys.D2);
                HotkeyLong = new HotkeyBinding(NativeMethods.MOD_ALT, Keys.L);
                HotkeyOcr = new HotkeyBinding(NativeMethods.MOD_ALT, Keys.O);
                HotkeyTranslate = new HotkeyBinding(NativeMethods.MOD_ALT, Keys.T);
                HotkeyPin = new HotkeyBinding(NativeMethods.MOD_ALT, Keys.P);
            }
        }

        public static AppConfig Load()
        {
            AppConfig cfg = new AppConfig();
            try
            {
                string path = ConfigPath;
                if (!File.Exists(path)) return cfg;

                bool hasExplicitHotkeys = false;
                int legacyPreset = -1;

                foreach (string rawLine in File.ReadAllLines(path))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (key.Equals("Hotkeys", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(val, out legacyPreset);
                    }
                    else if (key.Equals("HotkeyCapture", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.HotkeyCapture = HotkeyBinding.Parse(val);
                        hasExplicitHotkeys = true;
                    }
                    else if (key.Equals("HotkeyCapturePin", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.HotkeyCapturePin = HotkeyBinding.Parse(val);
                        hasExplicitHotkeys = true;
                    }
                    else if (key.Equals("HotkeyLivePin", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.HotkeyLivePin = HotkeyBinding.Parse(val);
                        hasExplicitHotkeys = true;
                    }
                    else if (key.Equals("HotkeyLong", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.HotkeyLong = HotkeyBinding.Parse(val);
                        hasExplicitHotkeys = true;
                    }
                    else if (key.Equals("HotkeyOcr", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.HotkeyOcr = HotkeyBinding.Parse(val);
                        hasExplicitHotkeys = true;
                    }
                    else if (key.Equals("HotkeyTranslate", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.HotkeyTranslate = HotkeyBinding.Parse(val);
                        hasExplicitHotkeys = true;
                    }
                    else if (key.Equals("HotkeyPin", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.HotkeyPin = HotkeyBinding.Parse(val);
                        hasExplicitHotkeys = true;
                    }
                    else if (key.Equals("AutoScrollStepDelta", StringComparison.OrdinalIgnoreCase))
                    {
                        int parsed;
                        if (int.TryParse(val, out parsed) && parsed <= -60 && parsed >= -960)
                            cfg.AutoScrollStepDelta = parsed;
                    }
                    else if (key.Equals("AutoScrollIntervalMs", StringComparison.OrdinalIgnoreCase))
                    {
                        int parsed;
                        if (int.TryParse(val, out parsed) && parsed >= 100 && parsed <= 1200)
                            cfg.AutoScrollIntervalMs = parsed;
                    }
                    else if (key.Equals("LastSaveDirectory", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Directory.Exists(val))
                            cfg.LastSaveDirectory = val;
                    }
                    else if (key.Equals("OcrLanguageTag", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.OcrLanguageTag = val;
                    }
                    else if (key.Equals("OcrEngine", StringComparison.OrdinalIgnoreCase))
                    {
                        int parsed;
                        if (int.TryParse(val, out parsed) && Enum.IsDefined(typeof(OcrEngineMode), parsed))
                            cfg.OcrEngine = (OcrEngineMode)parsed;
                    }
                    else if (key.Equals("TranslateEngine", StringComparison.OrdinalIgnoreCase))
                    {
                        int parsed;
                        if (int.TryParse(val, out parsed) && Enum.IsDefined(typeof(TranslateEngineMode), parsed))
                            cfg.TranslateEngine = (TranslateEngineMode)parsed;
                    }
                    else if (key.Equals("GeminiApiKey", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.GeminiApiKey = val;
                    }
                    else if (key.Equals("GeminiModel", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(val)) cfg.GeminiModel = val;
                    }
                    else if (key.Equals("GeminiBaseUrl", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(val)) cfg.GeminiBaseUrl = val.TrimEnd('/');
                    }
                    else if (key.Equals("Theme", StringComparison.OrdinalIgnoreCase))
                    {
                        int parsed;
                        if (int.TryParse(val, out parsed) && Enum.IsDefined(typeof(ThemeMode), parsed))
                            cfg.Theme = (ThemeMode)parsed;
                    }
                }

                if (!hasExplicitHotkeys && legacyPreset >= 0 && Enum.IsDefined(typeof(HotkeyPreset), legacyPreset))
                {
                    cfg.ApplyPreset((HotkeyPreset)legacyPreset);
                }
            }
            catch { }
            return cfg;
        }

        public void Save()
        {
            try
            {
                string[] lines = new[]
                {
                    "# LitePin Configuration",
                    "HotkeyCapture=" + HotkeyCapture.ToString(),
                    "HotkeyCapturePin=" + HotkeyCapturePin.ToString(),
                    "HotkeyLivePin=" + HotkeyLivePin.ToString(),
                    "HotkeyLong=" + HotkeyLong.ToString(),
                    "HotkeyOcr=" + HotkeyOcr.ToString(),
                    "HotkeyTranslate=" + HotkeyTranslate.ToString(),
                    "HotkeyPin=" + HotkeyPin.ToString(),
                    "AutoScrollStepDelta=" + AutoScrollStepDelta,
                    "AutoScrollIntervalMs=" + AutoScrollIntervalMs,
                    "LastSaveDirectory=" + (LastSaveDirectory ?? ""),
                    "OcrLanguageTag=" + (OcrLanguageTag ?? ""),
                    "OcrEngine=" + (int)OcrEngine,
                    "TranslateEngine=" + (int)TranslateEngine,
                    "GeminiApiKey=" + (GeminiApiKey ?? ""),
                    "GeminiModel=" + (GeminiModel ?? "gemini-3.5-flash-lite"),
                    "GeminiBaseUrl=" + (GeminiBaseUrl ?? "https://generativelanguage.googleapis.com/v1beta"),
                    "Theme=" + (int)Theme
                };
                File.WriteAllLines(ConfigPath, lines);
            }
            catch { }
        }
    }
}
