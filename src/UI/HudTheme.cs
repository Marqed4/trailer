// HudTheme: shared look of the menu, styled after a Linux desktop. Holds the colors, fonts, GUIStyles and textures,
// and the small IMGUI drawing helpers. Textures and icons are drawn in code at startup, no image files.
using System;
using Trailer.Core;
using UnityEngine;

namespace Trailer.UI
{
    // One full set of UI colors.
    internal sealed class HudPalette
    {
        public Color Label;
        public Color Value;
        public Color Dim;
        public Color Line;
        public Color LineBright;
        public Color Border;
        public Color RowFill;
        public Color RowFillSelected;
        public Color TabFill;
        public Color TabFillActive;
        public Color ValueBox;
        public Color ValueBoxText;
        public Color Highlight;
        public Color HighlightText;
        public Color Danger;
        public Color Hud;
        public Color Card;
        public Color Window;
        // The panel, pose editor and timeline sit over the game, so they are slightly see-through.
        public Color PanelBack;
        public Color RailBack;
    }

    internal static class HudTheme
    {
        // The colors all drawing code reads.
        public static readonly HudPalette P = new HudPalette
        {
            Label = Rgb(0xE0, 0xE3, 0xE6), Value = Rgb(0xFC, 0xFC, 0xFC), Dim = Rgb(0xC3, 0xC7, 0xCB, 0.6f),
            Line = Rgb(0x4D, 0x52, 0x57), LineBright = Rgb(0x3D, 0xAE, 0xE9), Border = Rgb(0x5F, 0x62, 0x65),
            RowFill = Rgb(0x1B, 0x1E, 0x20, 0.9f), RowFillSelected = Rgb(0x3B, 0x43, 0x49, 0.95f),
            TabFill = Rgb(0x23, 0x26, 0x29, 0.97f), TabFillActive = Rgb(0x31, 0x36, 0x3B),
            ValueBox = Rgb(0x31, 0x36, 0x3B), ValueBoxText = Rgb(0xFC, 0xFC, 0xFC),
            Highlight = Rgb(0x3D, 0xAE, 0xE9), HighlightText = Rgb(0x08, 0x13, 0x1A), Danger = Rgb(0xFF, 0x8F, 0x8F),
            Hud = Rgb(0xFC, 0xFC, 0xFC, 0.8f), Card = Rgb(0x31, 0x36, 0x3B, 0.5f), Window = Rgb(0x23, 0x26, 0x29, 0.97f),
            PanelBack = Rgb(0x23, 0x26, 0x29, 0.85f), RailBack = Rgb(0x1B, 0x1E, 0x20, 0.35f)
        };

        private static Color Rgb(int r, int g, int b, float a = 1f) => new Color(r / 255f, g / 255f, b / 255f, a);

        public static Font Regular { get; private set; }
        public static Font Bold { get; private set; }
        public static Font Mono { get; private set; }
        public static string FontSource { get; private set; } = "not loaded";

        // White 1x1 texture, tinted to draw rectangles.
        public static Texture2D White;
        public static Texture2D TriLeft;
        public static Texture2D TriLeftHollow;
        public static Texture2D TriRight;
        public static Texture2D TriRightHollow;
        public static Texture2D DotH;
        public static Texture2D DotV;

        // Icons by name (filled in BuildTextures); Icon() returns White for an unknown name.
        private static readonly System.Collections.Generic.Dictionary<string, Texture2D> _icons = new System.Collections.Generic.Dictionary<string, Texture2D>();

        public static Texture2D Icon(string name) => _icons.TryGetValue(name, out Texture2D t) ? t : White;

        // Text styles used across the windows.
        public static GUIStyle Label;
        public static GUIStyle LabelSelected;
        public static GUIStyle Value;
        public static GUIStyle ValueSelected;
        public static GUIStyle BoxText;
        public static GUIStyle BoxTextHi;
        public static GUIStyle Legend;
        public static GUIStyle HudSmall;
        public static GUIStyle HudBrand;
        public static GUIStyle Note;
        public static GUIStyle NoteMono;
        public static GUIStyle Field;
        public static GUIStyle Section;
        public static GUIStyle Message;
        public static GUIStyle Title;
        public static GUIStyle GridLabel;
        // Panel only. Row labels are right aligned like a desktop settings form.
        public static GUIStyle RowLabel;
        public static GUIStyle RowValue;
        public static GUIStyle RowText;
        public static GUIStyle RowInfo;
        public static GUIStyle RowButton;
        public static GUIStyle RowButtonHi;
        public static GUIStyle RowButtonDanger;
        public static GUIStyle Heading;
        public static GUIStyle RailText;
        public static GUIStyle RailTextActive;
        public static GUIStyle Status;

        private static bool _ready;

        // Call at the start of any GUI pass: builds fonts, textures and styles once.
        public static void Ensure()
        {
            if (!_ready)
            {
                _ready = true;
                LoadFonts();
                BuildTextures();
                BuildStyles();
            }
        }

        // Window background for the larger pop-ups.
        public static void Window(Rect r) => Fill(r, P.Window);

        // Flat rectangle: tints the white texture through GUI.color, then restores the old color.
        public static void Fill(Rect r, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, White);
            GUI.color = prev;
        }

        // Filled rectangle with rounded corners. Repaint only.
        public static void Round(Rect r, Color c, float radius = 3f) => Rounded(r, c, 0f, radius);

        // One unit outline with rounded corners. Repaint only.
        public static void Outline(Rect r, Color c, float radius = 3f) => Rounded(r, c, 1f, radius);

        private static void Rounded(Rect r, Color c, float border, float radius)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            Color prev = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(r, White, ScaleMode.StretchToFill, true, 0f, c, border, radius);
            GUI.color = prev;
        }

        public static void Tex(Rect r, Texture2D tex, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, tex);
            GUI.color = prev;
        }

        public static void Border(Rect r, Color c, float w = 1f)
        {
            Fill(new Rect(r.x, r.y, r.width, w), c);
            Fill(new Rect(r.x, r.yMax - w, r.width, w), c);
            Fill(new Rect(r.x, r.y, w, r.height), c);
            Fill(new Rect(r.xMax - w, r.y, w, r.height), c);
        }

        // Dotted line from a repeating 8 px texture; y is rounded to stay on a pixel.
        public static void DottedH(float x0, float x1, float y, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTextureWithTexCoords(new Rect(x0, Mathf.Round(y), x1 - x0, 1f), DotH, new Rect(0f, 0f, (x1 - x0) / 8f, 1f));
            GUI.color = prev;
        }

        public static void DottedV(float x, float y0, float y1, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTextureWithTexCoords(new Rect(Mathf.Round(x), y0, 1f, y1 - y0), DotV, new Rect(0f, 0f, 1f, (y1 - y0) / 8f));
            GUI.color = prev;
        }

        // Creates every GUIStyle once.
        private static void BuildStyles()
        {
            Label = TextStyle(14, Bold, P.Label, TextAnchor.MiddleLeft);
            LabelSelected = TextStyle(14, Bold, P.Value, TextAnchor.MiddleLeft);
            Value = TextStyle(14, Regular, P.Value, TextAnchor.MiddleCenter);
            ValueSelected = TextStyle(14, Bold, P.Highlight, TextAnchor.MiddleCenter);
            BoxText = TextStyle(13, Regular, P.ValueBoxText, TextAnchor.MiddleCenter);
            BoxTextHi = TextStyle(13, Bold, P.HighlightText, TextAnchor.MiddleCenter);
            Legend = TextStyle(14, Regular, P.Label, TextAnchor.MiddleLeft);
            HudSmall = TextStyle(13, Mono ?? Regular, P.Hud, TextAnchor.MiddleCenter);
            HudBrand = TextStyle(34, Bold, P.Hud, TextAnchor.LowerLeft);
            Color noteColor = Rgb(0xC3, 0xC7, 0xCB);
            Note = Wrapped(13, Regular, noteColor, TextAnchor.UpperLeft);
            Note.padding = new RectOffset(10, 10, 2, 4);
            NoteMono = Wrapped(12, Mono ?? Regular, noteColor, TextAnchor.UpperLeft);
            NoteMono.padding = new RectOffset(10, 10, 2, 4);
            Section = Wrapped(16, Bold, P.Value, TextAnchor.LowerLeft);
            Section.padding = new RectOffset(2, 2, 4, 2);
            Message = Wrapped(13, Regular, P.Highlight, TextAnchor.MiddleLeft);
            Title = TextStyle(22, Bold, P.Value, TextAnchor.MiddleLeft);
            GridLabel = TextStyle(9, Mono ?? Regular, P.Hud, TextAnchor.UpperLeft);

            RowLabel = Wrapped(14, Regular, P.Label, TextAnchor.MiddleRight);
            RowValue = Wrapped(14, Regular, P.Value, TextAnchor.MiddleLeft);
            RowText = Wrapped(14, Regular, P.Value, TextAnchor.MiddleLeft);
            RowInfo = Wrapped(13, Regular, noteColor, TextAnchor.MiddleRight);
            RowButton = Wrapped(13, Regular, P.Value, TextAnchor.MiddleCenter);
            RowButtonHi = Wrapped(13, Bold, P.HighlightText, TextAnchor.MiddleCenter);
            RowButtonDanger = Wrapped(13, Regular, P.Danger, TextAnchor.MiddleCenter);
            Heading = TextStyle(14, Bold, P.Value, TextAnchor.MiddleCenter);
            Heading.clipping = TextClipping.Clip;
            RailText = Wrapped(14, Regular, P.Value, TextAnchor.MiddleLeft);
            RailTextActive = Wrapped(14, Bold, P.HighlightText, TextAnchor.MiddleLeft);
            Status = Wrapped(12, Regular, noteColor, TextAnchor.MiddleLeft);

            Field = TextStyle(14, Regular, P.Value, TextAnchor.MiddleCenter);
            Field.normal.background = Solid(Rgb(0x1B, 0x1E, 0x20, 0.95f));
            Field.focused.background = Solid(new Color(P.Highlight.r, P.Highlight.g, P.Highlight.b, 0.3f));
            Field.focused.textColor = Color.white;
            Field.clipping = TextClipping.Clip;
        }

        private static GUIStyle Wrapped(int size, Font font, Color color, TextAnchor anchor)
        {
            GUIStyle style = TextStyle(size, font, color, anchor);
            style.wordWrap = true;
            return style;
        }

        private static GUIStyle TextStyle(int size, Font font, Color color, TextAnchor anchor)
        {
            return new GUIStyle
            {
                font = font,
                fontSize = size,
                alignment = anchor,
                richText = false,
                normal = { textColor = color },
                padding = new RectOffset(2, 2, 1, 1),
                margin = new RectOffset(0, 0, 0, 0),
                clipping = TextClipping.Overflow
            };
        }

        // Desktop fonts from the OS, first one found wins, and logs what it used in FontSource.
        private static void LoadFonts()
        {
            try
            {
                Regular = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Noto Sans", "Arial" }, 14);
                Bold = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI Semibold", "Noto Sans SemiBold", "Segoe UI", "Arial" }, 14);
                Mono = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Lucida Console", "Courier New" }, 13);
                FontSource = "OS font (Segoe UI)";
            }
            catch (Exception ex)
            {
                PhotoLog.Debug("Font load failed: " + ex.Message);
                FontSource = "Unity default (" + ex.Message + ")";
            }
        }

        // Draws all icons, arrows, dotted and glow textures in code using the Painter, no image files.
        // Cracked.
        private static void BuildTextures()
        {
            White = Solid(Color.white);
            TriLeft = Triangle(left: true, hollow: false);
            TriLeftHollow = Triangle(left: true, hollow: true);
            TriRight = Triangle(left: false, hollow: false);
            TriRightHollow = Triangle(left: false, hollow: true);
            DotH = new Texture2D(8, 1, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            DotV = new Texture2D(1, 8, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            for (int i = 0; i < 8; i++)
            {
                Color c = i < 3 ? Color.white : new Color(1f, 1f, 1f, 0f);
                DotH.SetPixel(i, 0, c);
                DotV.SetPixel(0, i, c);
            }
            DotH.Apply();
            DotV.Apply();

            _icons["camera"] = Paint(p => { p.Line(8, 3, 8, 22, 2.4f); p.Line(8, 22, 27, 22, 2.4f); p.Line(3, 8, 22, 8, 2.4f); p.Line(22, 8, 22, 28, 2.4f); });
            _icons["motion"] = Paint(p => { p.Line(16, 4, 16, 28, 2.2f); p.Line(4, 16, 28, 16, 2.2f); p.Line(16, 4, 12, 8, 2.2f); p.Line(16, 4, 20, 8, 2.2f); p.Line(16, 28, 12, 24, 2.2f); p.Line(16, 28, 20, 24, 2.2f); p.Line(4, 16, 8, 12, 2.2f); p.Line(4, 16, 8, 20, 2.2f); p.Line(28, 16, 24, 12, 2.2f); p.Line(28, 16, 24, 20, 2.2f); });
            _icons["time"] = Paint(p => { p.Ring(16, 16, 11, 2.4f); p.Line(16, 16, 16, 9, 2.4f); p.Line(16, 16, 21, 19, 2.4f); });
            _icons["paths"] = Paint(p => { p.Line(5, 24, 12, 13, 2f); p.Line(12, 13, 20, 18, 2f); p.Line(20, 18, 27, 7, 2f); p.Disc(5, 24, 3.2f); p.Disc(12, 13, 3.2f); p.Disc(20, 18, 3.2f); p.Disc(27, 7, 3.2f); });
            _icons["dof"] = Paint(p => { p.Ring(16, 16, 11, 2.2f); for (int i = 0; i < 6; i++) { float a = i * Mathf.PI / 3f; p.Line(16 + Mathf.Cos(a) * 4f, 16 + Mathf.Sin(a) * 4f, 16 + Mathf.Cos(a + 1.2f) * 11f, 16 + Mathf.Sin(a + 1.2f) * 11f, 2f); } });
            _icons["effects"] = Paint(p => { p.Ring(16, 16, 11, 2.4f); for (int y = 6; y <= 26; y++) { float h = Mathf.Sqrt(Mathf.Max(0f, 121f - (y - 16f) * (y - 16f))); p.Line(16, y, 16 + h - 1f, y, 1.2f); } });
            _icons["lights"] = Paint(p => { p.Ring(16, 12, 7, 2.2f); p.Line(13, 19, 13, 25, 2.2f); p.Line(19, 19, 19, 25, 2.2f); p.Line(13, 25, 19, 25, 2.2f); p.Line(14, 28, 18, 28, 2.2f); });
            _icons["props"] = Paint(p => { p.Box(6, 11, 21, 26, 2.2f); p.Box(11, 6, 26, 21, 2.2f); p.Line(6, 11, 11, 6, 2.2f); p.Line(21, 11, 26, 6, 2.2f); p.Line(6, 26, 11, 21, 2.2f); p.Line(21, 26, 26, 21, 2.2f); });
            _icons["environment"] = Paint(p => { p.Disc(11, 11, 4.5f); for (int i = 0; i < 8; i++) { float a = i * Mathf.PI / 4f; p.Line(11 + Mathf.Cos(a) * 7f, 11 + Mathf.Sin(a) * 7f, 11 + Mathf.Cos(a) * 9.5f, 11 + Mathf.Sin(a) * 9.5f, 1.8f); } p.Ring(19, 21, 6, 2.2f); p.Ring(12, 23, 4.5f, 2.2f); p.Line(8, 27, 25, 27, 2.2f); });
            _icons["characters"] = Paint(p => { p.Disc(16, 10, 5.5f); p.Ring(16, 31, 12, 2.6f); });
            _icons["fight"] = Paint(p => { p.Ring(16, 16, 10, 2.2f); p.Line(16, 2, 16, 11, 2.2f); p.Line(16, 21, 16, 30, 2.2f); p.Line(2, 16, 11, 16, 2.2f); p.Line(21, 16, 30, 16, 2.2f); p.Disc(16, 16, 2.2f); });
            _icons["outfit"] = Paint(p => { p.Line(12, 5, 4, 11, 2.2f); p.Line(4, 11, 8, 16, 2.2f); p.Line(8, 16, 10, 14, 2.2f); p.Line(10, 14, 10, 27, 2.2f); p.Line(10, 27, 22, 27, 2.2f); p.Line(22, 27, 22, 14, 2.2f); p.Line(22, 14, 24, 16, 2.2f); p.Line(24, 16, 28, 11, 2.2f); p.Line(28, 11, 20, 5, 2.2f); p.Line(12, 5, 16, 9, 2.2f); p.Line(16, 9, 20, 5, 2.2f); });
            _icons["overlays"] = Paint(p => { p.Box(9, 4, 28, 23, 2.2f); p.Box(4, 9, 23, 28, 2.2f); p.Line(16, 13, 18, 17, 2f); p.Line(18, 17, 22, 17, 2f); p.Line(22, 17, 19, 20, 2f); });
            _icons["frame"] = Paint(p => { p.Box(3, 7, 29, 25, 2.2f); p.Box(9, 11, 23, 21, 1.6f); });
            _icons["presets"] = Paint(p => { p.Box(5, 6, 27, 27, 2.2f); p.Line(10, 6, 10, 13, 2.2f); p.Line(10, 13, 22, 13, 2.2f); p.Line(22, 13, 22, 6, 2.2f); p.Line(10, 19, 22, 19, 2f); p.Line(10, 23, 18, 23, 2f); });
            _icons["addons"] = Paint(p => { p.Box(4, 9, 22, 27, 2.2f); p.Line(25, 4, 25, 16, 2.4f); p.Line(19, 10, 31, 10, 2.4f); p.Line(9, 16, 17, 16, 2f); p.Line(9, 21, 15, 21, 2f); });
            _icons["capture"] = Paint(p => { p.Box(4, 10, 28, 26, 2.2f); p.Ring(16, 18, 5, 2.2f); p.Line(11, 10, 13, 6, 2.2f); p.Line(13, 6, 19, 6, 2.2f); p.Line(19, 6, 21, 10, 2.2f); });
            _icons["debug"] = Paint(p => { p.Box(3, 6, 29, 26, 2f); p.Line(8, 12, 13, 16, 2.2f); p.Line(13, 16, 8, 20, 2.2f); p.Line(16, 21, 23, 21, 2.2f); });
            _icons["search"] = Paint(p => { p.Ring(13, 13, 8, 2.6f); p.Line(19, 19, 27, 27, 3f); });
            _icons["clear"] = Paint(p => { p.Line(8, 8, 24, 24, 2.8f); p.Line(24, 8, 8, 24, 2.8f); });
        }

        // 32x32 alpha canvas with simple shapes (line, ring, disc, box). Each shape keeps the max alpha per pixel, with soft
        // edges from the distance.
        private sealed class Painter
        {
            public readonly float[,] A = new float[32, 32];

            private void Plot(Func<float, float, float> distance, float halfWidth)
            {
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        float d = distance(x + 0.5f, y + 0.5f);
                        A[x, y] = Mathf.Max(A[x, y], Mathf.Clamp01(halfWidth + 0.5f - d));
                    }
                }
            }

            public void Line(float x0, float y0, float x1, float y1, float w)
            {
                Plot((x, y) => SegmentDistance(x, y, x0, y0, x1, y1), w * 0.5f);
            }

            public void Ring(float cx, float cy, float r, float w, bool upperHalfOnly = false, bool lowerHalfOnly = false)
            {
                Plot((x, y) =>
                {
                    if ((upperHalfOnly && y > cy) || (lowerHalfOnly && y < cy))
                    {
                        return float.MaxValue;
                    }
                    return Mathf.Abs(Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r);
                }, w * 0.5f);
            }

            public void Disc(float cx, float cy, float r)
            {
                Plot((x, y) => Mathf.Max(0f, Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r), 0f);
            }

            public void Box(float x0, float y0, float x1, float y1, float w)
            {
                Line(x0, y0, x1, y0, w);
                Line(x1, y0, x1, y1, w);
                Line(x1, y1, x0, y1, w);
                Line(x0, y1, x0, y0, w);
            }
        }

        private static Texture2D Paint(Action<Painter> paint)
        {
            var p = new Painter();
            paint(p);
            return Raster(32, (x, y) => p.A[x, y]);
        }

        private static Texture2D Triangle(bool left, bool hollow)
        {
            Vector2 a = left ? new Vector2(4f, 16f) : new Vector2(28f, 16f);
            Vector2 b = left ? new Vector2(28f, 5f) : new Vector2(4f, 5f);
            Vector2 c = left ? new Vector2(28f, 27f) : new Vector2(4f, 27f);
            return Raster(32, (x, y) =>
            {
                float px = x + 0.5f;
                float py = y + 0.5f;
                float d = Mathf.Min(SegmentDistance(px, py, a.x, a.y, b.x, b.y), Mathf.Min(SegmentDistance(px, py, b.x, b.y, c.x, c.y), SegmentDistance(px, py, c.x, c.y, a.x, a.y)));
                bool inside = Inside(new Vector2(px, py), a, b, c);
                if (hollow)
                {
                    return Mathf.Clamp01(1.3f + 0.5f - d);
                }
                return inside ? 1f : Mathf.Clamp01(0.5f - d + 0.5f);
            });
        }

        private static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Cross(p, a, b);
            float d2 = Cross(p, b, c);
            float d3 = Cross(p, c, a);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0;
            bool pos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(neg && pos);
        }

        private static float Cross(Vector2 p, Vector2 a, Vector2 b) => (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);

        private static float SegmentDistance(float px, float py, float x0, float y0, float x1, float y1)
        {
            float dx = x1 - x0;
            float dy = y1 - y0;
            float len2 = dx * dx + dy * dy;
            float t = len2 > 0f ? Mathf.Clamp01(((px - x0) * dx + (py - y0) * dy) / len2) : 0f;
            float cx = x0 + t * dx - px;
            float cy = y0 + t * dy - py;
            return Mathf.Sqrt(cx * cx + cy * cy);
        }

        // Makes a white texture whose alpha comes from a function; rows are flipped so y=0 is the top.
        private static Texture2D Raster(int size, Func<int, int, float> alpha)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    tex.SetPixel(x, size - 1 - y, new Color(1f, 1f, 1f, alpha(x, y)));
                }
            }
            tex.Apply();
            return tex;
        }

        private static Texture2D Solid(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }
    }
}
