// HudKit: the immediate-mode control kit for the main Trailer panel (rows, sliders, selectors, buttons, text fields).
// Each control is one themed row with mouse and keyboard focus; the tabs call these every OnGUI pass.
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed class HudKit
    {
        // Control-name prefix for text fields; InputContext checks it to know a HUD text field is focused.
        public const string FieldPrefix = "Trailer.Field.";
        public const float RowHeight = 34f;
        public const float RowGap = 4f;
        // Left 36% of a row is the right aligned label, the rest goes to the control (see ControlRect).
        private const float LabelFraction = 0.36f;
        private const float ValueBoxWidth = 70f;
        private const float ControlGap = 10f;
        private const float EndPad = 8f;
        private const float ButtonPad = 6f;
        private const float ButtonHeight = 28f;
        private const float TileSize = 60f;
        private const float TileGap = 12f;

        // Per-row sub-focus, e.g. which button in a button row. _buffers holds the text being typed in number fields,
        // keyed by field.
        private readonly Dictionary<int, int> _segmentFocus = new Dictionary<int, int>();
        private readonly Dictionary<string, string> _buffers = new Dictionary<string, string>();

        // _row counts rows this pass; _lastCount is the total from the last Repaint, used to clamp Focus.
        // _move/_step/_activate are queued keyboard input, applied during the Layout event.
        private int _row;
        private int _lastCount;
        private int _move;
        private int _step;
        private bool _activate;
        // Hover only steals focus when the mouse actually moved, so a camping cursor doesn't hijack keyboard navigation.
        private Vector2 _prevMouse = new Vector2(-1f, -1f);
        private bool _mouseMoved;
        private bool _focused;

        // Width of the rows, set by the panel before drawing. Wrapping and row heights are worked out from it.
        public float Width { get; set; } = 400f;

        // Index of the focused row (keyboard or mouse). ScrollToFocus asks the caller to scroll it into view.
        public int Focus { get; private set; }
        public Rect FocusRect { get; private set; }
        public bool ScrollToFocus { get; set; }

        private float LabelWidth => Width * LabelFraction;
        private float ControlWidth => Width * (1f - LabelFraction) - ControlGap - EndPad;

        public void ResetFocus()
        {
            Focus = 0;
            ScrollToFocus = true;
            _buffers.Clear();
            _segmentFocus.Clear();
        }

        // Queues keyboard input (up/down, left/right, enter) to be consumed on the next Layout event.
        public void Queue(int move, int step, bool activate)
        {
            _move += move;
            _step += step;
            _activate |= activate;
        }

        // Call before drawing a tab's rows: resets the row counter and applies queued up/down movement.
        public void BeginContent()
        {
            _row = 0;
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                Vector2 mouse = e.mousePosition;
                _mouseMoved = (mouse - _prevMouse).sqrMagnitude > 0.25f && !Input.GetMouseButton(1);
                _prevMouse = mouse;
            }
            if (e.type == EventType.Layout && _move != 0 && _lastCount > 0)
            {
                Focus = Mathf.Clamp(Focus + _move, 0, _lastCount - 1);
                _move = 0;
                ScrollToFocus = true;
            }
        }

        // Call after the rows: saves the row count and clears left/right and activate input once Layout has seen it.
        public void EndContent()
        {
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                _lastCount = _row;
                if (Focus >= _lastCount && _lastCount > 0)
                {
                    Focus = _lastCount - 1;
                }
            }
            if (e.type == EventType.Layout)
            {
                _step = 0;
                _activate = false;
            }
        }

        // Claims the next row, sets focus from mouse hover or click, and highlights it when focused (Repaint only).
        private Rect NextRow(float height = RowHeight)
        {
            Rect r = GUILayoutUtility.GetRect(10f, height, GUILayout.ExpandWidth(true));
            int index = _row++;
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                if (_mouseMoved && r.Contains(e.mousePosition))
                {
                    Focus = index;
                }
            }
            else if (e.type == EventType.MouseDown && r.Contains(e.mousePosition))
            {
                Focus = index;
            }

            _focused = index == Focus;
            if (_focused && e.type == EventType.Repaint)
            {
                FocusRect = r;
                HudTheme.Round(r, HudTheme.P.RowFillSelected);
                HudTheme.Outline(r, HudTheme.P.LineBright);
            }
            GUILayout.Space(RowGap);
            return r;
        }

        // Keyboard left/right for the focused row only, read during Layout so it fires once per press.
        // Semi-auto.
        private bool KeyStep(out int step)
        {
            step = 0;
            if (_focused && Event.current.type == EventType.Layout && _step != 0)
            {
                step = _step;
                return true;
            }
            return false;
        }

        private bool KeyActivate() => _focused && Event.current.type == EventType.Layout && _activate;

        private static string Shown(string label) => PanelLayout.Tidy(Core.Locale.T(label));

        private static float TextHeight(GUIStyle style, string text, float width) => style.CalcHeight(new GUIContent(text), width);

        private static float TextWidth(GUIStyle style, string text) => style.CalcSize(new GUIContent(text)).x;

        // A row tall enough for its label and for `content`, both of which may wrap.
        private Rect LabelRow(string label, float content = 0f)
        {
            string text = Shown(label);
            float height = Mathf.Max(RowHeight, TextHeight(HudTheme.RowLabel, text, LabelWidth - 6f) + 8f, content);
            Rect r = NextRow(height);
            GUI.Label(new Rect(r.x + 6f, r.y, LabelWidth - 6f, r.height), text, HudTheme.RowLabel);
            return r;
        }

        // The right-hand chunk of a row where the control gets drawn.
        private Rect ControlRect(Rect r) => new Rect(r.x + r.width * LabelFraction + ControlGap, r.y, r.width * (1f - LabelFraction) - ControlGap - EndPad, r.height);

        // A raised button face. Repaint only.
        private static void Face(Rect box, bool highlighted)
        {
            HudTheme.Round(box, highlighted ? HudTheme.P.Highlight : HudTheme.P.ValueBox);
            HudTheme.Outline(box, highlighted ? HudTheme.P.Highlight : HudTheme.P.Border);
        }

        public void Section(string title)
        {
            string text = Shown(title ?? "");
            float height = Mathf.Max(30f, TextHeight(HudTheme.Section, text, Width) + 4f);
            GUILayout.Space(6f);
            Rect r = GUILayoutUtility.GetRect(10f, height, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                GUI.Label(new Rect(r.x, r.y, r.width, r.height - 4f), text, HudTheme.Section);
                HudTheme.Fill(new Rect(r.x, r.yMax - 1f, r.width, 1f), HudTheme.P.Line);
            }
            GUILayout.Space(6f);
        }

        public void Note(string text, bool mono = false)
        {
            GUILayout.Label(mono ? text : Core.Locale.T(text), mono ? HudTheme.NoteMono : HudTheme.Note);
        }

        public void Value(string label, string value)
        {
            string shown = Core.Locale.Show(value);
            Rect r = LabelRow(label, TextHeight(HudTheme.RowValue, shown, ControlWidth) + 8f);
            GUI.Label(ControlRect(r), shown, HudTheme.RowValue);
        }

        // Row with a draggable slider; step is the keyboard step.
        public float Slider(string label, float value, float min, float max, float step, string format = "0.00", string suffix = "")
        {
            Rect r = LabelRow(label);
            Rect c = ControlRect(r);
            if (KeyStep(out int s))
            {
                value = Mathf.Clamp(value + s * step, min, max);
            }
            value = Track(c, value, min, max, value.ToString(format, CultureInfo.InvariantCulture) + suffix);
            return value;
        }

        // Slider on a log10 scale, so wide ranges (min must be above 0) feel even. Good sens curve.
        public float LogSlider(string label, float value, float min, float max, string format = "0.0", string suffix = "")
        {
            Rect r = LabelRow(label);
            Rect c = ControlRect(r);
            float lv = Mathf.Log10(Mathf.Max(value, min));
            if (KeyStep(out int s))
            {
                lv = Mathf.Clamp(lv + s * 0.05f, Mathf.Log10(min), Mathf.Log10(max));
            }
            lv = Track(c, lv, Mathf.Log10(min), Mathf.Log10(max), value.ToString(format, CultureInfo.InvariantCulture) + suffix);
            return Mathf.Pow(10f, lv);
        }

        public int IntSlider(string label, int value, int min, int max, string suffix = "")
        {
            Rect r = LabelRow(label);
            Rect c = ControlRect(r);
            if (KeyStep(out int s))
            {
                value = Mathf.Clamp(value + s, min, max);
            }
            return Mathf.RoundToInt(Track(c, value, min, max, value.ToString(CultureInfo.InvariantCulture) + suffix));
        }

        // Draws the slider groove, handle and value box. Dragging uses GUIUtility.hotControl so the drag keeps working
        // outside the rect.
        private float Track(Rect c, float value, float min, float max, string text)
        {
            int id = GUIUtility.GetControlID(FocusType.Passive);
            var box = new Rect(c.xMax - ValueBoxWidth, c.center.y - 12f, ValueBoxWidth, 24f);
            var area = new Rect(c.x, c.y, box.x - c.x - 8f, c.height);
            float x0 = area.x + 7f;
            float x1 = area.xMax - 7f;
            Event e = Event.current;

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && area.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        value = FromX(e.mousePosition.x, x0, x1, min, max);
                        GUI.changed = true;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        value = FromX(e.mousePosition.x, x0, x1, min, max);
                        GUI.changed = true;
                        e.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    float t = Mathf.Approximately(max, min) ? 0f : Mathf.Clamp01((value - min) / (max - min));
                    float cy = c.center.y;
                    float hx = Mathf.Lerp(x0, x1, t);
                    bool hi = _focused || GUIUtility.hotControl == id;
                    HudTheme.Round(new Rect(x0, cy - 2f, x1 - x0, 4f), HudTheme.P.Border, 2f);
                    HudTheme.Round(new Rect(x0, cy - 2f, hx - x0, 4f), HudTheme.P.Highlight, 2f);
                    var knob = new Rect(hx - 7f, cy - 7f, 14f, 14f);
                    HudTheme.Round(knob, HudTheme.P.ValueBox, 7f);
                    HudTheme.Outline(knob, hi ? HudTheme.P.Highlight : HudTheme.P.Value, 7f);
                    HudTheme.Round(box, HudTheme.P.RowFill);
                    HudTheme.Outline(box, hi ? HudTheme.P.Highlight : HudTheme.P.Border);
                    GUI.Label(box, text, HudTheme.RowButton);
                    break;
            }
            return Mathf.Clamp(value, Mathf.Min(min, max), Mathf.Max(min, max));
        }

        private static float FromX(float x, float x0, float x1, float min, float max)
        {
            return Mathf.Lerp(min, max, Mathf.InverseLerp(x0, x1, x));
        }

        // Combo box with a left/right arrow that wraps around. Click areas are invisible buttons (GUIStyle.none), visuals
        // get drawn on Repaint.
        public int Selector(string label, string[] options, int index)
        {
            index = Mathf.Clamp(index, 0, options.Length - 1);
            const float side = 28f;
            Rect r = LabelRow(label, TextHeight(HudTheme.RowButton, Core.Locale.T(options[index]), ControlWidth - side * 2f) + 14f);
            Rect c = ControlRect(r);
            if (KeyStep(out int s))
            {
                index = Wrap(index + s, options.Length);
            }

            var box = new Rect(c.x, c.y + 4f, c.width, c.height - 8f);
            float arrow = 12f;
            var left = new Rect(box.x + 8f, box.center.y - arrow * 0.5f, arrow, arrow);
            var right = new Rect(box.xMax - 8f - arrow, box.center.y - arrow * 0.5f, arrow, arrow);
            var mid = new Rect(box.x + side, box.y, box.width - side * 2f, box.height);

            if (GUI.Button(Expand(left, 8f), GUIContent.none, GUIStyle.none))
            {
                index = Wrap(index - 1, options.Length);
            }
            if (GUI.Button(Expand(right, 8f), GUIContent.none, GUIStyle.none) || GUI.Button(mid, GUIContent.none, GUIStyle.none))
            {
                index = Wrap(index + 1, options.Length);
            }
            if (Event.current.type == EventType.Repaint)
            {
                Color arrowColor = _focused ? HudTheme.P.LineBright : HudTheme.P.Label;
                Face(box, false);
                HudTheme.Tex(left, _focused ? HudTheme.TriLeft : HudTheme.TriLeftHollow, arrowColor);
                HudTheme.Tex(right, _focused ? HudTheme.TriRight : HudTheme.TriRightHollow, arrowColor);
                GUI.Label(mid, Core.Locale.T(options[index]), HudTheme.RowButton);
            }
            return index;
        }

        // Shows a Pack selector when the filter is active and returns only the keys from the chosen pack.
        public string[] Packs(Core.PackFilter filter, string root, string[] keys)
        {
            string[] options = filter.Options(keys, root);
            if (!filter.Active)
            {
                return keys;
            }
            filter.Pick(options, Selector("Pack", options, filter.Index(options)));
            string info = filter.Info(root);
            if (info != null)
            {
                Note(info);
            }
            return filter.Apply(keys);
        }

        // Check box. Left/right on the focused row flips it.
        public bool Toggle(string label, bool value)
        {
            Rect r = LabelRow(label);
            Rect c = ControlRect(r);
            if (KeyStep(out int s) && s % 2 != 0)
            {
                value = !value;
            }
            if (GUI.Button(c, GUIContent.none, GUIStyle.none))
            {
                value = !value;
            }
            if (Event.current.type == EventType.Repaint)
            {
                var box = new Rect(c.x, c.center.y - 9f, 18f, 18f);
                HudTheme.Round(box, HudTheme.P.RowFill);
                HudTheme.Outline(box, value || _focused ? HudTheme.P.Highlight : HudTheme.P.Border);
                if (value)
                {
                    HudTheme.Round(new Rect(box.x + 4f, box.y + 4f, 10f, 10f), HudTheme.P.Highlight, 2f);
                }
                GUI.Label(new Rect(box.xMax + 8f, c.y, c.width - 26f, c.height), Core.Locale.T(value ? "On" : "Off"), HudTheme.RowValue);
            }
            return value;
        }

        // Selector over an enum by index; names must be in the same order as the enum values.
        public TEnum Enum<TEnum>(string label, TEnum value, string[] names) where TEnum : struct, System.Enum
        {
            int i = Selector(label, names, Convert.ToInt32(value));
            return (TEnum)System.Enum.ToObject(typeof(TEnum), i);
        }

        public bool Action(string label, string button)
        {
            string text = Shown(button);
            Rect r = LabelRow(label, TextHeight(HudTheme.RowButtonHi, text, ControlWidth - 8f) + 14f);
            Rect c = ControlRect(r);
            var box = new Rect(c.x, c.y + 3f, c.width, c.height - 6f);
            bool clicked = GUI.Button(r, GUIContent.none, GUIStyle.none) || KeyActivate();
            if (Event.current.type == EventType.Repaint)
            {
                Face(box, _focused);
                GUI.Label(box, text, _focused ? HudTheme.RowButtonHi : HudTheme.RowButton);
            }
            return clicked;
        }

        // Several buttons that share one line, wrapping onto more lines when their text would not fit. Returns the
        // clicked index, or -1.
        public int Buttons(params string[] labels)
        {
            var shown = new string[labels.Length];
            float widest = 0f;
            for (int i = 0; i < labels.Length; i++)
            {
                shown[i] = Shown(labels[i]);
                widest = Mathf.Max(widest, TextWidth(HudTheme.RowButtonHi, shown[i]) + 14f);
            }
            int columns = PanelLayout.Columns(Width, widest, labels.Length, ButtonPad);
            int lines = PanelLayout.Lines(labels.Length, columns);
            Rect r = NextRow(lines * (ButtonHeight + ButtonPad));
            int rowIndex = _row - 1;
            _segmentFocus.TryGetValue(rowIndex, out int seg);
            if (KeyStep(out int s))
            {
                seg = Wrap(seg + s, labels.Length);
                _segmentFocus[rowIndex] = seg;
            }

            int result = KeyActivate() ? seg : -1;
            for (int i = 0; i < labels.Length; i++)
            {
                int line = i / columns;
                int onLine = Mathf.Min(columns, labels.Length - line * columns);
                float w = (r.width - ButtonPad * (onLine + 1)) / onLine;
                var box = new Rect(r.x + ButtonPad + (i % columns) * (w + ButtonPad), r.y + ButtonPad * 0.5f + line * (ButtonHeight + ButtonPad), w, ButtonHeight);
                if (GUI.Button(box, GUIContent.none, GUIStyle.none))
                {
                    result = i;
                    _segmentFocus[rowIndex] = i;
                }
                if (Event.current.type == EventType.Repaint)
                {
                    bool hover = box.Contains(Event.current.mousePosition);
                    bool hi = _focused && (seg == i || hover);
                    Face(box, hi);
                    GUI.Label(box, shown[i], hi ? HudTheme.RowButtonHi : HudTheme.RowButton);
                }
            }
            return result;
        }

        // Data for one tile in a Slots row: an icon or text, or a "+" add tile.
        internal struct Slot
        {
            public Texture2D Icon { get; set; }
            public string Text { get; set; }
            public bool IsAdd { get; set; }
        }

        // Square tiles that wrap onto more lines so every one can be reached. Returns the clicked or activated index,
        // or -1.
        public int Slots(string label, IList<Slot> slots, int selected)
        {
            int perLine = PanelLayout.TilesPerLine(ControlWidth, TileSize, TileGap);
            int lines = PanelLayout.Lines(slots.Count, perLine);
            Rect r = LabelRow(label, lines * (TileSize + TileGap) + 4f);
            Rect c = ControlRect(r);
            int rowIndex = _row - 1;
            if (!_segmentFocus.TryGetValue(rowIndex, out int seg))
            {
                seg = Mathf.Max(0, selected);
            }
            if (KeyStep(out int s) && slots.Count > 0)
            {
                seg = Wrap(seg + s, slots.Count);
                _segmentFocus[rowIndex] = seg;
            }
            int result = KeyActivate() ? seg : -1;

            for (int i = 0; i < slots.Count; i++)
            {
                var box = new Rect(c.x + (i % perLine) * (TileSize + TileGap), r.y + 8f + (i / perLine) * (TileSize + TileGap), TileSize, TileSize);
                if (GUI.Button(box, GUIContent.none, GUIStyle.none))
                {
                    result = i;
                    _segmentFocus[rowIndex] = i;
                }
                if (Event.current.type != EventType.Repaint)
                {
                    continue;
                }

                bool hover = box.Contains(Event.current.mousePosition);
                bool isSelected = i == selected;
                bool keyFocus = _focused && seg == i;
                Color frame = isSelected ? HudTheme.P.Highlight : (hover || keyFocus ? HudTheme.P.LineBright : HudTheme.P.Border);
                Slot slot = slots[i];
                HudTheme.Round(box, slot.IsAdd ? HudTheme.P.RowFill : HudTheme.P.ValueBox);
                if (slot.IsAdd)
                {
                    HudTheme.Fill(new Rect(box.center.x - 10f, box.center.y - 1f, 20f, 2f), frame);
                    HudTheme.Fill(new Rect(box.center.x - 1f, box.center.y - 10f, 2f, 20f), frame);
                }
                else if (!string.IsNullOrEmpty(slot.Text))
                {
                    GUI.Label(box, slot.Text, HudTheme.RowButton);
                }
                else if (slot.Icon != null)
                {
                    HudTheme.Tex(new Rect(box.x + 12f, box.y + 12f, box.width - 24f, box.height - 24f), slot.Icon, isSelected ? HudTheme.P.Highlight : HudTheme.P.Label);
                }
                HudTheme.Outline(box, frame);
                if (isSelected)
                {
                    HudTheme.Outline(Expand(box, -1f), frame);
                }
            }
            return result;
        }

        // List entry: name and info text, with small buttons beside them or, when space is short, underneath.
        // Returns the button index or -1.
        public int ListRow(string label, string info, params string[] buttons)
        {
            var shown = new string[buttons.Length];
            var widths = new float[buttons.Length];
            float total = 0f;
            for (int i = 0; i < buttons.Length; i++)
            {
                shown[i] = Shown(buttons[i]);
                widths[i] = Mathf.Max(54f, TextWidth(HudTheme.RowButtonHi, shown[i]) + 16f);
                total += widths[i] + 4f;
            }
            string name = Core.Locale.T(label);
            string detail = string.IsNullOrEmpty(info) ? "" : Core.Locale.Show(info);
            float full = Width - 16f;

            // One line when there is no info and the buttons leave room for the name.
            bool oneLine = detail.Length == 0 && total <= Width * 0.55f;
            // Otherwise name and info sit side by side if they fit, or stack.
            bool sideBySide = !oneLine && detail.Length > 0 && TextWidth(HudTheme.RowText, name) + TextWidth(HudTheme.RowInfo, detail) + 20f <= full;
            float nameWidth = oneLine ? full - total - 8f : (sideBySide ? TextWidth(HudTheme.RowText, name) + 6f : full);
            float nameHeight = TextHeight(HudTheme.RowText, name, nameWidth);
            float detailHeight = oneLine || sideBySide || detail.Length == 0 ? 0f : TextHeight(HudTheme.RowInfo, detail, full);
            float textHeight = nameHeight + detailHeight;
            float height = oneLine ? Mathf.Max(RowHeight, nameHeight + 8f) : textHeight + ButtonHeight + 14f;

            Rect r = NextRow(height);
            int rowIndex = _row - 1;
            _segmentFocus.TryGetValue(rowIndex, out int seg);
            if (KeyStep(out int s))
            {
                seg = Wrap(seg + s, buttons.Length);
                _segmentFocus[rowIndex] = seg;
            }
            int result = KeyActivate() ? seg : -1;

            if (Event.current.type == EventType.Repaint)
            {
                HudTheme.Fill(new Rect(r.x, r.yMax - 1f, r.width, 1f), HudTheme.P.Line);
                if (oneLine)
                {
                    GUI.Label(new Rect(r.x + 8f, r.y, nameWidth, r.height), name, HudTheme.RowText);
                }
                else
                {
                    GUI.Label(new Rect(r.x + 8f, r.y + 4f, nameWidth, nameHeight), name, HudTheme.RowText);
                    if (sideBySide)
                    {
                        GUI.Label(new Rect(r.x + 8f + nameWidth, r.y + 4f, full - nameWidth, nameHeight), detail, HudTheme.RowInfo);
                    }
                    else if (detail.Length > 0)
                    {
                        GUI.Label(new Rect(r.x + 8f, r.y + 4f + nameHeight, full, detailHeight), detail, HudTheme.RowInfo);
                    }
                }
            }

            float bx = r.xMax - 4f - total;
            float by = oneLine ? r.center.y - ButtonHeight * 0.5f : r.yMax - ButtonHeight - 5f;
            for (int i = 0; i < buttons.Length; i++)
            {
                var box = new Rect(bx, by, widths[i], ButtonHeight);
                bx += widths[i] + 4f;
                if (GUI.Button(box, GUIContent.none, GUIStyle.none))
                {
                    result = i;
                }
                if (Event.current.type == EventType.Repaint)
                {
                    bool hi = _focused && (seg == i || box.Contains(Event.current.mousePosition));
                    bool danger = buttons[i] == "Delete" || buttons[i] == "Del" || buttons[i] == "Sure?";
                    Face(box, hi);
                    GUI.Label(box, shown[i], hi ? HudTheme.RowButtonHi : (danger ? HudTheme.RowButtonDanger : HudTheme.RowButton));
                }
            }
            return result;
        }

        public string Text(string label, string value)
        {
            Rect r = LabelRow(label);
            Rect c = ControlRect(r);
            GUI.SetNextControlName(FieldPrefix + label);
            return GUI.TextField(new Rect(c.x, c.y + 5f, c.width, c.height - 10f), value ?? "", HudTheme.Field);
        }

        // Row of number text boxes (e.g. X Y Z) that edit the array in place.
        public void Floats(string label, string keyPrefix, float[] values)
        {
            Rect r = LabelRow(label);
            Rect c = ControlRect(r);
            float pad = 4f;
            float w = (c.width - pad * (values.Length - 1)) / values.Length;
            for (int i = 0; i < values.Length; i++)
            {
                var field = new Rect(c.x + i * (w + pad), c.y + 5f, w, c.height - 10f);
                values[i] = FloatField(field, keyPrefix + i, values[i]);
            }
        }

        // Wipes typed text for fields whose key starts with prefix (all if null), so they re-read the real value.
        public void ClearBuffers(string prefix = null)
        {
            if (prefix == null)
            {
                _buffers.Clear();
                return;
            }
            var remove = new List<string>();
            foreach (string k in _buffers.Keys)
            {
                if (k.StartsWith(prefix, StringComparison.Ordinal))
                {
                    remove.Add(k);
                }
            }
            foreach (string k in remove)
            {
                _buffers.Remove(k);
            }
        }

        // Keeps the typed string in _buffers so partial input like "1." survives; resets it when the value changed from outside.
        // Returns the old value if the text doesn't parse.
        private float FloatField(Rect rect, string key, float value)
        {
            if (_buffers.TryGetValue(key, out string text))
            {
                if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float buffered) && !Mathf.Approximately(buffered, value))
                {
                    text = value.ToString("0.###", CultureInfo.InvariantCulture);
                }
            }
            else
            {
                text = value.ToString("0.###", CultureInfo.InvariantCulture);
            }
            GUI.SetNextControlName(FieldPrefix + key);
            string edited = GUI.TextField(rect, text, HudTheme.Field);
            _buffers[key] = edited;
            return float.TryParse(edited, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ? parsed : value;
        }

        // Three 0-255 sliders for R, G and B. Trio.
        public Color ColorRows(string label, Color color)
        {
            color.r = IntSlider(label + " R", Mathf.RoundToInt(color.r * 255f), 0, 255) / 255f;
            color.g = IntSlider(label + " G", Mathf.RoundToInt(color.g * 255f), 0, 255) / 255f;
            color.b = IntSlider(label + " B", Mathf.RoundToInt(color.b * 255f), 0, 255) / 255f;
            return color;
        }

        // Modulo that stays positive for negative i, no cap.
        private static int Wrap(int i, int n) => ((i % n) + n) % n;

        private static Rect Expand(Rect r, float by) => new Rect(r.x - by, r.y - by, r.width + by * 2f, r.height + by * 2f);
    }
}
