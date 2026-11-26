// Size math for the menu: width limit, scaling, wrapping and label casing. No game or Unity types, so the logic
// tests can run it.
using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Trailer.UI
{
    internal static class PanelLayout
    {
        // The menu never takes more than this much of the screen width, so the game stays visible.
        public const float MaxScreenFraction = 0.35f;
        // Panel layout widths in GUI units. Below the minimum the whole panel is drawn smaller instead.
        public const float MinWidth = 560f;
        public const float MaxWidth = 672f;
        public const float RailWidth = 140f;
        public const float EdgeMargin = 40f;
        public const float MaxRailItem = 38f;
        public const float MinRailItem = 28f;

        private static readonly string[] Acronyms = { "PMC", "MP4", "DOF", "FOV", "UI", "PNG", "YAML", "HUD", "LOD", "AI" };

        // Draw scale that makes something designed `design` wide fit into `available`. Never enlarges.
        public static float Fit(float available, float design) => design <= 0f ? 1f : Math.Min(1f, available / design);

        // Panel layout width and draw scale for a view this wide. width * scale stays inside the limit.
        public static void Panel(float viewWidth, out float width, out float scale)
        {
            float cap = viewWidth * MaxScreenFraction;
            width = Math.Max(MinWidth, Math.Min(MaxWidth, cap));
            scale = Fit(cap, width);
        }

        // Full height when idle. While flying or playing, only the chosen number of rows, but never so short that the
        // tab list stops fitting.
        public static float PanelHeight(float viewHeight, bool compact, int rows, float rowStep, float chrome, int tabs)
        {
            float full = viewHeight - EdgeMargin * 2f;
            if (!compact)
            {
                return full;
            }
            float body = Math.Max(rows * rowStep, tabs * MinRailItem + 12f);
            return Math.Min(full, body + chrome);
        }

        // How many equal buttons fit on one line when the widest one needs `widest`.
        public static int Columns(float rowWidth, float widest, int count, float pad)
        {
            for (int columns = count; columns > 1; columns--)
            {
                if ((rowWidth - pad * (columns + 1)) / columns >= widest)
                {
                    return columns;
                }
            }
            return 1;
        }

        public static int TilesPerLine(float width, float size, float gap) => Math.Max(1, (int)((width + gap) / (size + gap)));

        public static int Lines(int count, int perLine) => Math.Max(1, (count + perLine - 1) / Math.Max(1, perLine));

        // Turns ALL CAPS titles into sentence case and leaves everything else as written.
        public static string Tidy(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text ?? "";
            }
            bool letters = false;
            foreach (char c in text)
            {
                if (char.IsLower(c))
                {
                    return text;
                }
                letters |= char.IsUpper(c);
            }
            if (!letters)
            {
                return text;
            }
            char[] chars = text.ToLower(CultureInfo.CurrentCulture).ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (char.IsLetter(chars[i]))
                {
                    chars[i] = char.ToUpper(chars[i], CultureInfo.CurrentCulture);
                    break;
                }
            }
            string result = new string(chars);
            foreach (string word in Acronyms)
            {
                result = Regex.Replace(result, @"\b" + word + @"\b", word, RegexOptions.IgnoreCase);
            }
            return result;
        }
    }
}
