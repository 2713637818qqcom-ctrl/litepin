using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LitePin
{
    internal enum ButtonVariant
    {
        Secondary,
        Primary,
        Success,
        Violet,
        Danger,
        Ghost
    }

    /// <summary>
    /// Dual-theme (Win11 Fluent Light + Dark + Follow System) zero-dependency design system.
    /// </summary>
    internal static class UiTheme
    {
        private static bool _isDark = true;

        public static bool IsDark { get { return _isDark; } }

        // Dynamic surface hierarchy
        public static Color BgSidebar { get { return _isDark ? Color.FromArgb(17, 19, 24) : Color.FromArgb(241, 243, 247); } }
        public static Color BgBase { get { return _isDark ? Color.FromArgb(22, 25, 32) : Color.FromArgb(246, 247, 250); } }
        public static Color BgHeader { get { return _isDark ? Color.FromArgb(24, 27, 35) : Color.FromArgb(246, 247, 250); } }
        public static Color BgCard { get { return _isDark ? Color.FromArgb(30, 34, 44) : Color.FromArgb(255, 255, 255); } }
        public static Color BgElevated { get { return _isDark ? Color.FromArgb(32, 36, 46) : Color.FromArgb(255, 255, 255); } }
        public static Color BgInput { get { return _isDark ? Color.FromArgb(16, 18, 24) : Color.FromArgb(248, 250, 252); } }
        public static Color BgHover { get { return _isDark ? Color.FromArgb(44, 50, 65) : Color.FromArgb(232, 237, 245); } }
        public static Color BgPressed { get { return _isDark ? Color.FromArgb(54, 61, 79) : Color.FromArgb(220, 227, 238); } }

        // Dynamic borders & specular highlights
        public static Color BorderSubtle { get { return _isDark ? Color.FromArgb(46, 52, 66) : Color.FromArgb(226, 231, 240); } }
        public static Color BorderCard { get { return _isDark ? Color.FromArgb(52, 59, 75) : Color.FromArgb(214, 222, 234); } }
        public static Color BorderLight { get { return _isDark ? Color.FromArgb(68, 77, 98) : Color.FromArgb(192, 203, 219); } }
        public static Color SpecularTop { get { return _isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(220, 255, 255, 255); } }
        public static Color BorderFocus { get { return _isDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199); } }

        // Dynamic typography
        public static Color TextPrimary { get { return _isDark ? Color.FromArgb(243, 246, 251) : Color.FromArgb(15, 23, 42); } }
        public static Color TextSecondary { get { return _isDark ? Color.FromArgb(156, 168, 188) : Color.FromArgb(71, 85, 105); } }
        public static Color TextMuted { get { return _isDark ? Color.FromArgb(100, 114, 136) : Color.FromArgb(120, 134, 154); } }

        // Accents (tuned for crisp contrast in both light & dark modes)
        public static Color AccentBlue { get { return _isDark ? Color.FromArgb(14, 165, 233) : Color.FromArgb(2, 132, 199); } }
        public static Color AccentBlueHover { get { return _isDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(14, 165, 233); } }
        public static Color AccentTeal { get { return _isDark ? Color.FromArgb(16, 185, 129) : Color.FromArgb(13, 148, 136); } }
        public static Color AccentTealHover { get { return _isDark ? Color.FromArgb(52, 211, 153) : Color.FromArgb(16, 185, 129); } }
        public static Color AccentViolet { get { return Color.FromArgb(124, 58, 237); } }
        public static Color AccentVioletHover { get { return _isDark ? Color.FromArgb(139, 92, 246) : Color.FromArgb(109, 40, 217); } }
        public static Color AccentAmber { get { return Color.FromArgb(245, 158, 11); } }
        public static Color AccentDanger { get { return Color.FromArgb(220, 38, 38); } }

        // Overlay / floating toolbar surfaces
        public static Color BarGradTop { get { return _isDark ? Color.FromArgb(245, 34, 39, 51) : Color.FromArgb(248, 255, 255, 255); } }
        public static Color BarGradBot { get { return _isDark ? Color.FromArgb(245, 22, 25, 34) : Color.FromArgb(248, 244, 247, 252); } }
        public static Color BarBorder { get { return _isDark ? Color.FromArgb(220, 62, 72, 92) : Color.FromArgb(225, 203, 213, 225); } }
        public static Color BarShadow { get { return _isDark ? Color.FromArgb(105, 0, 0, 0) : Color.FromArgb(52, 15, 23, 42); } }
        public static Color PillBg { get { return _isDark ? Color.FromArgb(236, 22, 25, 34) : Color.FromArgb(245, 255, 255, 255); } }

        public static void ApplyTheme(ThemeMode mode)
        {
            if (mode == ThemeMode.Light) _isDark = false;
            else if (mode == ThemeMode.Dark) _isDark = true;
            else _isDark = !IsWindowsSystemLightTheme();
        }

        public static bool IsWindowsSystemLightTheme()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v is int) return ((int)v) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public static void ApplyModernChrome(Form form, bool smallRadius = false)
        {
            if (form == null) return;
            int pref = smallRadius ? NativeMethods.DWMWCP_ROUNDSMALL : NativeMethods.DWMWCP_ROUND;
            if (form.IsHandleCreated)
            {
                NativeMethods.ApplyWin11WindowStyle(form.Handle, pref, BorderCard, _isDark);
            }
            else
            {
                form.HandleCreated += (s, e) => NativeMethods.ApplyWin11WindowStyle(form.Handle, pref, BorderCard, _isDark);
            }
        }

        public static void StyleContextMenu(ContextMenuStrip menu)
        {
            if (menu == null) return;
            menu.Renderer = new AdaptiveMenuRenderer();
            menu.ShowImageMargin = true;
            menu.ShowCheckMargin = false;
            menu.ImageScalingSize = new Size(16, 16);
            menu.BackColor = BgElevated;
            menu.ForeColor = TextPrimary;
            menu.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);
            menu.Padding = new Padding(5, 6, 5, 6);
            menu.DropShadowEnabled = true;

            menu.HandleCreated += (s, e) =>
            {
                NativeMethods.ApplyWin11WindowStyle(menu.Handle, NativeMethods.DWMWCP_ROUND, BorderCard, _isDark);
            };
            menu.Opening += (s, e) =>
            {
                menu.BackColor = BgElevated;
                menu.ForeColor = TextPrimary;
                if (menu.IsHandleCreated)
                    NativeMethods.ApplyWin11WindowStyle(menu.Handle, NativeMethods.DWMWCP_ROUND, BorderCard, _isDark);
                StyleDropDownItems(menu.Items);
            };
        }

        private static void StyleDropDownItems(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                ToolStripMenuItem mi = item as ToolStripMenuItem;
                if (mi == null) continue;
                mi.ForeColor = mi.Enabled ? TextPrimary : TextMuted;
                mi.Padding = new Padding(4, 5, 10, 5);
                if (mi.HasDropDownItems && mi.DropDown is ToolStripDropDownMenu)
                {
                    ToolStripDropDownMenu dd = (ToolStripDropDownMenu)mi.DropDown;
                    dd.BackColor = BgElevated;
                    dd.ForeColor = TextPrimary;
                    dd.Padding = new Padding(5, 6, 5, 6);
                    dd.ShowImageMargin = true;
                    dd.ShowCheckMargin = false;
                    dd.HandleCreated -= OnSubMenuHandleCreated;
                    dd.HandleCreated += OnSubMenuHandleCreated;
                    StyleDropDownItems(mi.DropDownItems);
                }
            }
        }

        private static void OnSubMenuHandleCreated(object sender, EventArgs e)
        {
            ToolStripDropDownMenu dd = sender as ToolStripDropDownMenu;
            if (dd != null && dd.IsHandleCreated)
            {
                NativeMethods.ApplyWin11WindowStyle(dd.Handle, NativeMethods.DWMWCP_ROUND, BorderCard, _isDark);
            }
        }

        public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            float r = Math.Max(0.5f, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) * 0.5f));
            float d = r * 2f;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            return RoundedRect(new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height), radius);
        }

        public static void DrawCardSurface(Graphics g, Rectangle rect, int radius, Color fill)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rf = new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f);
            using (GraphicsPath p = RoundedRect(rf, radius))
            using (Brush b = new SolidBrush(fill))
            using (Pen bd = new Pen(BorderSubtle, 1f))
            {
                g.FillPath(b, p);
                g.DrawPath(bd, p);
            }
            if (_isDark)
            {
                using (Pen spec = new Pen(SpecularTop, 1f))
                    g.DrawLine(spec, rect.X + radius, rect.Y + 1, rect.Right - radius, rect.Y + 1);
            }
        }

        public static void DrawKeycaps(Graphics g, Rectangle bounds, string shortcutText, Font keyFont, Color textCol, bool muted)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            if (string.IsNullOrWhiteSpace(shortcutText))
            {
                using (Brush b = new SolidBrush(TextMuted))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("未设置", keyFont, b, bounds, sf);
                }
                return;
            }

            string[] parts = shortcutText.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            List<int> widths = new List<int>(parts.Length);
            int capH = Math.Min(bounds.Height - 4, 22);
            int plusW = 12;
            int totalW = 0;

            for (int i = 0; i < parts.Length; i++)
            {
                SizeF sz = g.MeasureString(parts[i], keyFont);
                int w = Math.Max(24, (int)Math.Ceiling(sz.Width) + 12);
                widths.Add(w);
                totalW += w;
                if (i < parts.Length - 1) totalW += plusW;
            }

            int cx = bounds.X + (bounds.Width - totalW) / 2;
            int cy = bounds.Y + (bounds.Height - capH) / 2;

            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (Brush plusBrush = new BrushWrapper(TextMuted).Brush)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    Rectangle capRect = new Rectangle(cx, cy, widths[i], capH);
                    Color capFill = _isDark
                        ? (muted ? Color.FromArgb(26, 30, 39) : Color.FromArgb(38, 44, 58))
                        : (muted ? Color.FromArgb(241, 245, 249) : Color.White);
                    Color capBorder = _isDark
                        ? (muted ? BorderSubtle : Color.FromArgb(72, 82, 104))
                        : Color.FromArgb(203, 213, 225);

                    using (GraphicsPath cp = RoundedRect(capRect, 5))
                    using (Brush cb = new SolidBrush(capFill))
                    using (Pen bd = new Pen(capBorder, 1f))
                    using (Brush tb = new SolidBrush(textCol))
                    {
                        g.FillPath(cb, cp);
                        g.DrawPath(bd, cp);
                        using (Pen bevel = new Pen(_isDark ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(28, 15, 23, 42), 1f))
                            g.DrawLine(bevel, capRect.Left + 4, capRect.Bottom - 1, capRect.Right - 4, capRect.Bottom - 1);
                        g.DrawString(parts[i], keyFont, tb, capRect, sf);
                    }

                    cx += widths[i];
                    if (i < parts.Length - 1)
                    {
                        g.DrawString("+", keyFont, plusBrush, new Rectangle(cx, cy, plusW, capH), sf);
                        cx += plusW;
                    }
                }
            }
        }

        private sealed class BrushWrapper : IDisposable
        {
            public readonly SolidBrush Brush;
            public BrushWrapper(Color c) { Brush = new SolidBrush(c); }
            public void Dispose() { Brush.Dispose(); }
        }

        public static Bitmap CreateMenuIcon(string iconId, Color color)
        {
            Bitmap bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                DrawVectorIcon(g, iconId, new RectangleF(1f, 1f, 14f, 14f), color);
            }
            return bmp;
        }

        public static void DrawVectorIcon(Graphics g, string iconId, RectangleF box, Color color)
        {
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float x = box.X, y = box.Y, w = box.Width, h = box.Height;
            float cx = x + w * 0.5f, cy = y + h * 0.5f;

            using (Pen p = new Pen(color, Math.Max(1.4f, w * 0.105f)))
            using (Brush b = new SolidBrush(color))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                switch (iconId)
                {
                    case "capture":
                        float cm = w * 0.12f, cleg = w * 0.24f;
                        g.DrawLines(p, new[] { new PointF(x + cm, y + cm + cleg), new PointF(x + cm, y + cm), new PointF(x + cm + cleg, y + cm) });
                        g.DrawLines(p, new[] { new PointF(x + w - cm - cleg, y + cm), new PointF(x + w - cm, y + cm), new PointF(x + w - cm, y + cm + cleg) });
                        g.DrawLines(p, new[] { new PointF(x + cm, y + h - cm - cleg), new PointF(x + cm, y + h - cm), new PointF(x + cm + cleg, y + h - cm) });
                        g.DrawLines(p, new[] { new PointF(x + w - cm - cleg, y + h - cm), new PointF(x + w - cm, y + h - cm), new PointF(x + w - cm, y + h - cm - cleg) });
                        g.FillEllipse(b, cx - w * 0.09f, cy - h * 0.09f, w * 0.18f, h * 0.18f);
                        break;

                    case "long":
                        using (GraphicsPath rp = RoundedRect(new RectangleF(x + w * 0.15f, y + h * 0.08f, w * 0.70f, h * 0.84f), 2.5f))
                            g.DrawPath(p, rp);
                        g.DrawLines(p, new[] { new PointF(cx - w * 0.16f, cy - h * 0.11f), new PointF(cx, cy + h * 0.04f), new PointF(cx + w * 0.16f, cy - h * 0.11f) });
                        g.DrawLines(p, new[] { new PointF(cx - w * 0.16f, cy + h * 0.11f), new PointF(cx, cy + h * 0.26f), new PointF(cx + w * 0.16f, cy + h * 0.11f) });
                        break;

                    case "ocr":
                        float m = w * 0.12f, leg = w * 0.20f;
                        g.DrawLines(p, new[] { new PointF(x + m, y + m + leg), new PointF(x + m, y + m), new PointF(x + m + leg, y + m) });
                        g.DrawLines(p, new[] { new PointF(x + w - m - leg, y + m), new PointF(x + w - m, y + m), new PointF(x + w - m, y + m + leg) });
                        g.DrawLines(p, new[] { new PointF(x + m, y + h - m - leg), new PointF(x + m, y + h - m), new PointF(x + m + leg, y + h - m) });
                        g.DrawLines(p, new[] { new PointF(x + w - m - leg, y + h - m), new PointF(x + w - m, y + h - m), new PointF(x + w - m, y + h - m - leg) });
                        g.DrawLine(p, cx - w * 0.19f, y + h * 0.34f, cx + w * 0.19f, y + h * 0.34f);
                        g.DrawLine(p, cx, y + h * 0.34f, cx, y + h * 0.70f);
                        break;

                    case "translate":
                        using (Font tf = new Font("Microsoft YaHei UI", Math.Max(8f, h * 0.62f), FontStyle.Bold, GraphicsUnit.Pixel))
                        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        {
                            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                            g.DrawString("译", tf, b, new RectangleF(x, y - 0.5f, w, h + 1f), sf);
                        }
                        break;

                    case "rect":
                        using (GraphicsPath rp = RoundedRect(new RectangleF(x + w * 0.14f, y + h * 0.20f, w * 0.72f, h * 0.60f), 2.2f))
                            g.DrawPath(p, rp);
                        break;

                    case "arrow":
                        g.DrawLine(p, x + w * 0.20f, y + h * 0.80f, x + w * 0.78f, y + h * 0.22f);
                        g.DrawLines(p, new[]
                        {
                            new PointF(x + w * 0.44f, y + h * 0.22f),
                            new PointF(x + w * 0.78f, y + h * 0.22f),
                            new PointF(x + w * 0.78f, y + h * 0.56f)
                        });
                        break;

                    case "pen":
                        g.DrawLine(p, x + w * 0.22f, y + h * 0.78f, x + w * 0.72f, y + h * 0.22f);
                        g.DrawLine(p, x + w * 0.60f, y + h * 0.16f, x + w * 0.82f, y + h * 0.36f);
                        g.DrawLine(p, x + w * 0.18f, y + h * 0.82f, x + w * 0.36f, y + h * 0.78f);
                        break;

                    case "mosaic":
                        float cell = w * 0.24f;
                        float sx = x + (w - cell * 3f) * 0.5f;
                        float sy = y + (h - cell * 3f) * 0.5f;
                        for (int r = 0; r < 3; r++)
                        {
                            for (int c = 0; c < 3; c++)
                            {
                                using (Brush cb = new SolidBrush((r + c) % 2 == 0 ? color : Color.FromArgb(85, color)))
                                    g.FillRectangle(cb, sx + c * cell, sy + r * cell, cell - 0.8f, cell - 0.8f);
                            }
                        }
                        break;

                    case "undo":
                        g.DrawArc(p, x + w * 0.22f, y + h * 0.32f, w * 0.56f, h * 0.46f, 220, 220);
                        g.DrawLines(p, new[]
                        {
                            new PointF(x + w * 0.22f, y + h * 0.20f),
                            new PointF(x + w * 0.20f, y + h * 0.42f),
                            new PointF(x + w * 0.42f, y + h * 0.40f)
                        });
                        break;

                    case "pin":
                        g.DrawLine(p, x + w * 0.48f, y + h * 0.18f, x + w * 0.82f, y + h * 0.52f);
                        g.DrawLine(p, x + w * 0.56f, y + h * 0.26f, x + w * 0.36f, y + h * 0.46f);
                        g.DrawLine(p, x + w * 0.74f, y + h * 0.44f, x + w * 0.54f, y + h * 0.64f);
                        g.DrawLine(p, x + w * 0.28f, y + h * 0.44f, x + w * 0.56f, y + h * 0.72f);
                        g.DrawLine(p, x + w * 0.42f, y + h * 0.58f, x + w * 0.20f, y + h * 0.82f);
                        break;

                    case "livepin":
                        // Picture-in-picture live viewport frame + live play triangle
                        using (GraphicsPath lp = RoundedRect(new RectangleF(x + w * 0.10f, y + h * 0.16f, w * 0.80f, h * 0.68f), 2.5f))
                            g.DrawPath(p, lp);
                        PointF[] tri = new[]
                        {
                            new PointF(x + w * 0.40f, y + h * 0.34f),
                            new PointF(x + w * 0.40f, y + h * 0.66f),
                            new PointF(x + w * 0.68f, cy)
                        };
                        g.FillPolygon(b, tri);
                        break;

                    case "save":
                        g.DrawLine(p, cx, y + h * 0.16f, cx, y + h * 0.62f);
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - w * 0.20f, y + h * 0.45f),
                            new PointF(cx, y + h * 0.65f),
                            new PointF(cx + w * 0.20f, y + h * 0.45f)
                        });
                        g.DrawLines(p, new[]
                        {
                            new PointF(x + w * 0.18f, y + h * 0.66f),
                            new PointF(x + w * 0.18f, y + h * 0.82f),
                            new PointF(x + w * 0.82f, y + h * 0.82f),
                            new PointF(x + w * 0.82f, y + h * 0.66f)
                        });
                        break;

                    case "copy":
                        using (Pen cp = new Pen(color, Math.Max(1.8f, w * 0.125f)))
                        {
                            cp.StartCap = LineCap.Round;
                            cp.EndCap = LineCap.Round;
                            cp.LineJoin = LineJoin.Round;
                            g.DrawLines(cp, new[]
                            {
                                new PointF(x + w * 0.18f, cy + h * 0.02f),
                                new PointF(cx - w * 0.06f, y + h * 0.74f),
                                new PointF(x + w * 0.84f, y + h * 0.26f)
                            });
                        }
                        break;

                    case "cancel":
                        g.DrawLine(p, x + w * 0.24f, y + h * 0.24f, x + w * 0.76f, y + h * 0.76f);
                        g.DrawLine(p, x + w * 0.76f, y + h * 0.24f, x + w * 0.24f, y + h * 0.76f);
                        break;

                    case "keyboard":
                        using (GraphicsPath kp = RoundedRect(new RectangleF(x + w * 0.10f, y + h * 0.24f, w * 0.80f, h * 0.52f), 2.5f))
                            g.DrawPath(p, kp);
                        g.DrawLine(p, x + w * 0.30f, y + h * 0.62f, x + w * 0.70f, y + h * 0.62f);
                        g.FillEllipse(b, x + w * 0.24f, y + h * 0.38f, w * 0.10f, h * 0.10f);
                        g.FillEllipse(b, x + w * 0.45f, y + h * 0.38f, w * 0.10f, h * 0.10f);
                        g.FillEllipse(b, x + w * 0.66f, y + h * 0.38f, w * 0.10f, h * 0.10f);
                        break;

                    case "settings":
                        g.DrawEllipse(p, cx - w * 0.16f, cy - h * 0.16f, w * 0.32f, h * 0.32f);
                        g.DrawEllipse(p, cx - w * 0.35f, cy - h * 0.35f, w * 0.70f, h * 0.70f);
                        break;

                    case "clipboard":
                        using (GraphicsPath cp = RoundedRect(new RectangleF(x + w * 0.20f, y + h * 0.20f, w * 0.60f, h * 0.68f), 2.2f))
                            g.DrawPath(p, cp);
                        using (GraphicsPath clip = RoundedRect(new RectangleF(x + w * 0.34f, y + h * 0.10f, w * 0.32f, h * 0.18f), 1.5f))
                            g.DrawPath(p, clip);
                        break;

                    case "power":
                        g.DrawArc(p, x + w * 0.18f, y + h * 0.20f, w * 0.64f, h * 0.64f, 305, 290);
                        g.DrawLine(p, cx, y + h * 0.12f, cx, cy);
                        break;
                }
            }
            g.Restore(st);
        }
    }

    internal sealed class ModernButton : Control
    {
        private ButtonVariant _variant = ButtonVariant.Secondary;
        private bool _hovered;
        private bool _pressed;
        private int _radius = 7;
        private string _iconId;

        public ButtonVariant Variant { get { return _variant; } set { _variant = value; Invalidate(); } }
        public int CornerRadius { get { return _radius; } set { _radius = value; Invalidate(); } }
        public string IconId { get { return _iconId; } set { _iconId = value; Invalidate(); } }

        public ModernButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color fillTop, fillBot, border, fg;
            ResolveColors(out fillTop, out fillBot, out border, out fg);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = UiTheme.RoundedRect(rect, _radius))
            {
                if (fillTop.A > 0)
                {
                    using (LinearGradientBrush lgb = new LinearGradientBrush(rect, fillTop, fillBot, 90f))
                        g.FillPath(lgb, path);
                }
                if (border.A > 0)
                {
                    using (Pen p = new Pen(border, 1f)) g.DrawPath(p, path);
                }
            }

            if (UiTheme.IsDark && fillTop.A > 200 && !_pressed)
            {
                using (Pen spec = new Pen(Color.FromArgb(35, 255, 255, 255), 1f))
                    g.DrawLine(spec, _radius, 1.5f, Width - _radius, 1.5f);
            }

            using (Brush tb = new SolidBrush(fg))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                if (!string.IsNullOrEmpty(_iconId) && !string.IsNullOrEmpty(Text))
                {
                    SizeF txtSz = g.MeasureString(Text, Font);
                    float iconSz = Math.Min(14f, Height * 0.48f);
                    float totalW = iconSz + 5f + txtSz.Width;
                    float startX = (Width - totalW) * 0.5f;
                    UiTheme.DrawVectorIcon(g, _iconId, new RectangleF(startX, (Height - iconSz) * 0.5f, iconSz, iconSz), fg);
                    g.DrawString(Text, Font, tb, new RectangleF(startX + iconSz + 4f, 0, txtSz.Width + 4f, Height), sf);
                }
                else if (!string.IsNullOrEmpty(_iconId))
                {
                    float iconSz = Math.Min(15f, Math.Min(Width, Height) * 0.52f);
                    UiTheme.DrawVectorIcon(g, _iconId, new RectangleF((Width - iconSz) * 0.5f, (Height - iconSz) * 0.5f, iconSz, iconSz), fg);
                }
                else
                {
                    g.DrawString(Text, Font, tb, new RectangleF(0, 0, Width, Height), sf);
                }
            }
        }

        private void ResolveColors(out Color top, out Color bot, out Color border, out Color fg)
        {
            bool dark = UiTheme.IsDark;
            if (!Enabled)
            {
                top = bot = dark ? Color.FromArgb(32, 36, 46) : Color.FromArgb(236, 240, 245);
                border = UiTheme.BorderSubtle;
                fg = UiTheme.TextMuted;
                return;
            }

            fg = Color.White;
            switch (_variant)
            {
                case ButtonVariant.Primary:
                    top = _pressed ? Color.FromArgb(2, 132, 199) : (_hovered ? Color.FromArgb(56, 189, 248) : Color.FromArgb(14, 165, 233));
                    bot = _pressed ? Color.FromArgb(3, 105, 161) : (_hovered ? Color.FromArgb(14, 165, 233) : Color.FromArgb(2, 132, 199));
                    border = Color.FromArgb(95, 125, 211, 252);
                    break;
                case ButtonVariant.Success:
                    top = _pressed ? Color.FromArgb(5, 150, 105) : (_hovered ? Color.FromArgb(34, 211, 153) : Color.FromArgb(16, 172, 132));
                    bot = _pressed ? Color.FromArgb(4, 120, 87) : (_hovered ? Color.FromArgb(16, 185, 129) : Color.FromArgb(13, 148, 136));
                    border = Color.FromArgb(85, 110, 231, 183);
                    break;
                case ButtonVariant.Violet:
                    top = _pressed ? Color.FromArgb(109, 40, 217) : (_hovered ? Color.FromArgb(149, 102, 250) : Color.FromArgb(128, 68, 240));
                    bot = _pressed ? Color.FromArgb(91, 33, 182) : (_hovered ? Color.FromArgb(124, 58, 237) : Color.FromArgb(109, 40, 217));
                    border = Color.FromArgb(85, 196, 181, 253);
                    break;
                case ButtonVariant.Danger:
                    if (dark)
                    {
                        top = _pressed ? Color.FromArgb(185, 28, 28) : (_hovered ? Color.FromArgb(220, 38, 38) : Color.FromArgb(62, 34, 42));
                        bot = _pressed ? Color.FromArgb(153, 27, 27) : (_hovered ? Color.FromArgb(185, 28, 28) : Color.FromArgb(50, 28, 36));
                        border = _hovered ? Color.FromArgb(248, 113, 113) : Color.FromArgb(90, 48, 58);
                        fg = _hovered ? Color.White : Color.FromArgb(252, 165, 165);
                    }
                    else
                    {
                        top = bot = _pressed ? Color.FromArgb(185, 28, 28) : (_hovered ? Color.FromArgb(220, 38, 38) : Color.FromArgb(254, 242, 242));
                        border = _hovered ? Color.FromArgb(220, 38, 38) : Color.FromArgb(254, 202, 202);
                        fg = _hovered ? Color.White : Color.FromArgb(185, 28, 28);
                    }
                    break;
                case ButtonVariant.Ghost:
                    top = bot = _pressed ? UiTheme.BgPressed : (_hovered ? UiTheme.BgHover : Color.Transparent);
                    border = Color.Transparent;
                    fg = _hovered ? UiTheme.TextPrimary : UiTheme.TextSecondary;
                    break;
                default: // Secondary
                    if (dark)
                    {
                        top = _pressed ? UiTheme.BgPressed : (_hovered ? Color.FromArgb(50, 57, 74) : Color.FromArgb(40, 46, 60));
                        bot = _pressed ? UiTheme.BgHover : (_hovered ? Color.FromArgb(42, 48, 63) : Color.FromArgb(34, 39, 51));
                    }
                    else
                    {
                        top = _pressed ? UiTheme.BgPressed : (_hovered ? Color.FromArgb(241, 245, 249) : Color.White);
                        bot = _pressed ? UiTheme.BgHover : (_hovered ? Color.FromArgb(232, 238, 246) : Color.FromArgb(248, 250, 252));
                    }
                    border = _hovered ? UiTheme.BorderLight : UiTheme.BorderCard;
                    fg = UiTheme.TextPrimary;
                    break;
            }
        }
    }

    internal sealed class ModernSegmentedControl : Control
    {
        private string[] _items = new string[0];
        private int _selectedIndex;
        private int _hoverIndex = -1;

        public event EventHandler SelectedIndexChanged;

        public string[] Items { get { return _items; } set { _items = value ?? new string[0]; Invalidate(); } }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (_selectedIndex != value && value >= 0 && value < _items.Length)
                {
                    _selectedIndex = value;
                    Invalidate();
                    if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                }
            }
        }

        public ModernSegmentedControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitIndex(e.X);
            if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hoverIndex = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = HitIndex(e.X);
            if (idx >= 0) SelectedIndex = idx;
        }

        private int HitIndex(int x)
        {
            if (_items.Length == 0 || Width <= 0) return -1;
            int idx = (int)((long)x * _items.Length / Width);
            return Math.Max(0, Math.Min(_items.Length - 1, idx));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            bool dark = UiTheme.IsDark;

            RectangleF outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color wellBg = dark ? UiTheme.BgInput : Color.FromArgb(238, 241, 246);
            using (GraphicsPath op = UiTheme.RoundedRect(outer, 8f))
            using (Brush bg = new SolidBrush(wellBg))
            using (Pen bd = new Pen(UiTheme.BorderSubtle, 1f))
            {
                g.FillPath(bg, op);
                g.DrawPath(bd, op);
            }

            if (_items.Length == 0) return;
            float segW = (Width - 6f) / _items.Length;

            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                for (int i = 0; i < _items.Length; i++)
                {
                    RectangleF sr = new RectangleF(3f + i * segW, 3f, segW, Height - 6f);
                    bool selected = (i == _selectedIndex);
                    bool hovered = (i == _hoverIndex);

                    if (selected)
                    {
                        Color sTop = dark ? Color.FromArgb(46, 54, 72) : Color.White;
                        Color sBot = dark ? Color.FromArgb(38, 44, 58) : Color.FromArgb(252, 253, 255);
                        Color sBd = dark ? Color.FromArgb(80, 94, 120) : Color.FromArgb(208, 217, 230);
                        using (GraphicsPath sp = UiTheme.RoundedRect(sr, 6f))
                        using (LinearGradientBrush sb = new LinearGradientBrush(sr, sTop, sBot, 90f))
                        using (Pen sbd = new Pen(sBd, 1f))
                        {
                            g.FillPath(sb, sp);
                            g.DrawPath(sbd, sp);
                        }
                    }
                    else if (hovered)
                    {
                        using (GraphicsPath sp = UiTheme.RoundedRect(sr, 6f))
                        using (Brush hb = new SolidBrush(dark ? Color.FromArgb(26, 30, 40) : Color.FromArgb(228, 234, 243)))
                            g.FillPath(hb, sp);
                    }

                    Color fg = selected ? UiTheme.TextPrimary : (hovered ? UiTheme.TextPrimary : UiTheme.TextSecondary);
                    using (Brush tb = new SolidBrush(fg))
                        g.DrawString(_items[i], Font, tb, sr, sf);
                }
            }
        }
    }

    internal sealed class ModernToggleSwitch : Control
    {
        private bool _checked;
        private bool _hovered;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    Invalidate();
                    if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
                }
            }
        }

        public ModernToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Size = new Size(44, 24);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Checked = !Checked; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool dark = UiTheme.IsDark;

            RectangleF track = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            float r = track.Height * 0.5f;
            Color trackFill = _checked
                ? (_hovered ? UiTheme.AccentTealHover : UiTheme.AccentTeal)
                : (dark
                    ? (_hovered ? Color.FromArgb(54, 62, 78) : Color.FromArgb(40, 46, 60))
                    : (_hovered ? Color.FromArgb(198, 208, 222) : Color.FromArgb(212, 220, 232)));
            Color trackBorder = _checked ? Color.FromArgb(100, 110, 231, 183) : UiTheme.BorderLight;

            using (GraphicsPath tp = UiTheme.RoundedRect(track, r))
            using (Brush tb = new SolidBrush(trackFill))
            using (Pen bd = new Pen(trackBorder, 1f))
            {
                g.FillPath(tb, tp);
                g.DrawPath(bd, tp);
            }

            float knobSize = track.Height - 6f;
            float knobX = _checked ? (track.Right - knobSize - 3f) : (track.Left + 3f);
            float knobY = track.Top + 3f;
            using (Brush kb = new SolidBrush(Color.White))
            {
                g.FillEllipse(kb, knobX, knobY, knobSize, knobSize);
            }
        }
    }

    internal sealed class ModernInputHost : Panel
    {
        private readonly TextBox _inner;
        private bool _focused;

        public ModernInputHost(TextBox innerBox, int padX, int padY)
        {
            _inner = innerBox;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Padding = new Padding(padX, padY, padX, padY);
            RefreshThemeColors();

            innerBox.BorderStyle = BorderStyle.None;
            innerBox.Dock = DockStyle.Fill;
            innerBox.GotFocus += (s, e) => { _focused = true; Invalidate(); };
            innerBox.LostFocus += (s, e) => { _focused = false; Invalidate(); };
            Controls.Add(innerBox);
        }

        public void RefreshThemeColors()
        {
            BackColor = UiTheme.BgInput;
            if (_inner != null)
            {
                _inner.BackColor = UiTheme.BgInput;
                _inner.ForeColor = UiTheme.TextPrimary;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = UiTheme.RoundedRect(r, 7f))
            using (Brush bg = new SolidBrush(UiTheme.BgInput))
            using (Pen bd = new Pen(_focused ? UiTheme.BorderFocus : UiTheme.BorderCard, _focused ? 1.4f : 1f))
            {
                g.FillPath(bg, p);
                g.DrawPath(bd, p);
            }
        }
    }

    internal sealed class AdaptiveMenuRenderer : ToolStripProfessionalRenderer
    {
        public AdaptiveMenuRenderer() : base(new AdaptiveColorTable()) { }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (Brush b = new SolidBrush(UiTheme.BgElevated))
            {
                e.Graphics.FillRectangle(b, e.AffectedBounds);
            }
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (Pen p = new Pen(UiTheme.BorderCard, 1f))
            {
                e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled) return;
            if (e.Item.Selected || e.Item.Pressed)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
                using (GraphicsPath p = UiTheme.RoundedRect(r, 6))
                using (Brush b = new SolidBrush(UiTheme.BgHover))
                {
                    g.FillPath(b, p);
                }
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            ToolStripMenuItem mi = e.Item as ToolStripMenuItem;
            if (mi != null && !string.IsNullOrEmpty(mi.ShortcutKeyDisplayString) && e.Text == mi.ShortcutKeyDisplayString)
                e.TextColor = UiTheme.TextMuted;
            else
                e.TextColor = e.Item.Enabled ? UiTheme.TextPrimary : UiTheme.TextMuted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = e.ImageRectangle;
            using (Pen p = new Pen(UiTheme.AccentBlue, 1.9f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new[]
                {
                    new PointF(r.X + r.Width * 0.20f, r.Y + r.Height * 0.52f),
                    new PointF(r.X + r.Width * 0.42f, r.Y + r.Height * 0.74f),
                    new PointF(r.X + r.Width * 0.82f, r.Y + r.Height * 0.28f)
                });
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(UiTheme.BorderSubtle, 1f))
            {
                e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
            }
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item.Enabled ? UiTheme.TextSecondary : UiTheme.TextMuted;
            base.OnRenderArrow(e);
        }

        private sealed class AdaptiveColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return UiTheme.BgElevated; } }
            public override Color MenuBorder { get { return UiTheme.BorderCard; } }
            public override Color MenuItemBorder { get { return Color.Transparent; } }
            public override Color MenuItemSelected { get { return UiTheme.BgHover; } }
            public override Color ImageMarginGradientBegin { get { return UiTheme.BgElevated; } }
            public override Color ImageMarginGradientMiddle { get { return UiTheme.BgElevated; } }
            public override Color ImageMarginGradientEnd { get { return UiTheme.BgElevated; } }
        }
    }
}
