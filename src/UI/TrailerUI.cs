// Main Trailer panel: title bar, tab list, scrolling row area and status bar, drawn with IMGUI. Each tab's
// rows live in Tabs/*.cs (partial class); this file carries the shared layout, scrolling and input.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using Trailer.Core;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        // One tab: title, icon name (also its id) and the method that draws its rows.
        private sealed class TabDef
        {
            public string Title;
            public string Icon;
            public Action Draw;
        }

        // Layout sizes, all in virtual units (the 1080p-based space set up by GUI.matrix in Draw).
        private const float Margin = 26f;
        private const float TitleHeight = 36f;
        // Widths the pose editor (with its side gaps) and the timeline are designed for. Smaller room scales them down.
        private const float PoseEditorSpace = 460f;
        private const float TimelineDesignWidth = 1150f;
        // Fade-in and white flash durations, clocked with unscaled time.
        private const float AnimSeconds = 0.16f;
        private const float FlashSeconds = 0.3f;
        private const float ScrollbarWidth = 12f;
        private const float ScrollbarGap = 6f;
        // Wheel notch moves the panel by 1.5 rows.
        private const float WheelStep = (HudKit.RowHeight + HudKit.RowGap) * 1.5f;
        private static readonly int ScrollbarHint = "TrailerPanelScrollbar".GetHashCode();

        // _c is the controller (camera, path, recording, etc), _kit draws the row widgets.
        private readonly TrailerController _c;
        private readonly HudKit _kit = new HudKit();
        private readonly List<TabDef> _allTabs = new List<TabDef>();
        private float _rowsWidth = 400f;
        private int _tab;
        private Vector2 _scroll;
        // Scroll state: _measured is content height from the last repaint, _viewH is the visible height,
        // _scrollTarget >= 0 means a smooth wheel scroll is in progress (-1 = none).
        private float _measured = 300f;
        private float _viewH = 300f;
        private float _scrollTarget = -1f;
        private float _scrollGrab;
        // unscaledTime stamp of the last white flash.
        private float _flashAt = -10f;
        // Panel bounds in real screen pixels, used by PointerOverUi.
        private Rect _uiScreenRect;
        // _shownAt is the unscaledTime stamp when the UI appeared; _lastDrawFrame tells if the UI was drawn recently.
        private float _shownAt;
        private int _lastDrawFrame = -10;
        private int _editKey = -1;

        // State for the CHARACTERS tab pose picker.
        private int _poseCategory;
        private int _poseLibrary;
        private int _bodyGroup;
        private bool _bodyPartial;
        private string _poseSearch = "";
        private string _poseError;

        // Defaults shown in the LIGHTS tab when creating a light.
        private string _lightName = "Key light";
        private int _lightType = 1;
        private float _lightIntensity = 2f;
        private float _lightRange = 10f;
        private float _lightSpot = 45f;
        private Color _lightColor = new Color(1f, 0.95f, 0.85f);
        private bool _lightShadows;

        // File name boxes, messages and pack filters used by the MONTAGE tab save/load rows.
        private string _fileName = "path1";
        private string _routeName = "route1";
        private string _routeMessage;
        private bool _routeFiles;
        private readonly Core.PackFilter _routePacks = new Core.PackFilter();
        private string _fileMessage;

        // Builds the pop-up windows and registers the tabs in display order.
        public TrailerUI(TrailerController controller)
        {
            _c = controller;
            Spawner = new SpawnerWindow(controller, controller.BotSpawns);
            PoseEditor = new PoseEditorWindow(controller);
            Timeline = new TimelineWindow(controller);
            Addons = new AddonCreatorWindow();
            Gallery = new GalleryWindow();
            Register("CAMERA", "camera", DrawCamera);
            Register("MOTION", "motion", DrawMotion);
            Register("TIME", "time", DrawTime);
            Register("MONTAGE", "paths", DrawPaths);
            Register("DEPTH OF FIELD", "dof", DrawDof);
            Register("EFFECTS", "effects", DrawEffects);
            Register("LIGHTS", "lights", DrawLights);
            Register("ENVIRONMENT", "environment", DrawEnvironment);
            Register("CHARACTERS", "characters", DrawCharacters);
            Register("FIGHT", "fight", DrawFight);
            Register("OUTFIT & GEAR", "outfit", DrawOutfit);
            Register("OVERLAYS", "overlays", DrawOverlays);
            Register("FRAME", "frame", DrawFrame);
            Register("PRESETS", "presets", DrawPresets);
            Register("ADD-ONS", "addons", DrawAddons);
            Register("CAPTURE", "capture", DrawCapture);
            Register("DEBUG", "debug", DrawDebug);
        }

        // Adds a tab, or slots it in at a given position.
        private void Register(string title, string icon, Action draw, int insertBefore = -1)
        {
            var def = new TabDef { Title = title, Icon = icon, Draw = draw };
            if (insertBefore >= 0 && insertBefore < _allTabs.Count)
            {
                _allTabs.Insert(insertBefore, def);
            }
            else
            {
                _allTabs.Add(def);
            }
        }

        // True if the mouse is over any Trailer UI (so clicks shouldn't reach the camera or game). Returns
        // false if the UI hasn't been drawn in the last 2 frames.
        public bool PointerOverUi
        {
            get
            {
                if (Time.frameCount - _lastDrawFrame > 2)
                {
                    return false;
                }
                Vector3 m = Input.mousePosition;
                return Spawner.PointerOver || Addons.PointerOver || Gallery.PointerOver || PoseEditor.PointerOver || Timeline.PointerOver || (!Spawner.Open && !Addons.Open && !Gallery.Open && !PoseEditor.Open && _uiScreenRect.Contains(new Vector2(m.x, Screen.height - m.y)));
            }
        }

        // Turns the configured keyboard shortcuts into tab switches and menu moves for HudKit to use.
        public void HandleKeys()
        {
            if (TrailerConfig.UiCategoryNext.Value.IsDown() || TrailerConfig.NextCategory.Value.IsDown()) SwitchTab(1);
            if (TrailerConfig.UiCategoryPrev.Value.IsDown() || TrailerConfig.PrevCategory.Value.IsDown()) SwitchTab(-1);
            int move = (Down(TrailerConfig.UiOptionDown, TrailerConfig.MenuDown) ? 1 : 0) - (Down(TrailerConfig.UiOptionUp, TrailerConfig.MenuUp) ? 1 : 0);
            int step = (Down(TrailerConfig.UiValueRight, TrailerConfig.MenuRight) ? 1 : 0) - (Down(TrailerConfig.UiValueLeft, TrailerConfig.MenuLeft) ? 1 : 0);
            bool activate = Down(TrailerConfig.UiActivate, TrailerConfig.MenuSelect) || Input.GetKeyDown(KeyCode.KeypadEnter);
            if (move != 0 || step != 0 || activate)
            {
                _kit.Queue(move, step, activate);
            }
        }

        // True if either of the two bound shortcuts was pressed this frame.
        private static bool Down(ConfigEntry<KeyboardShortcut> a, ConfigEntry<KeyboardShortcut> b) => a.Value.IsDown() || b.Value.IsDown();

        // Moves to the next or previous tab, wrapping around at both ends.
        private void SwitchTab(int delta)
        {
            int n = Tabs.Count;
            SelectTab(((_tab + delta) % n + n) % n);
        }

        private void SelectTab(int index)
        {
            _tab = index;
            _scroll = Vector2.zero;
            _scrollTarget = -1f;
            _kit.ResetFocus();
            _editKey = -1;
            InputContext.LeaveField();
        }

        // Starts the white screen flash that Draw fades out.
        public void Flash()
        {
            _flashAt = Time.unscaledTime;
        }

        // Tab, Enter or Escape while typing bails out of the text field, and so does any mouse click.
        private static void HandleFieldFocus()
        {
            Event e = Event.current;
            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Tab || e.character == '\t')
                {
                    InputContext.LeaveField();
                    e.Use();
                }
                else if (InputContext.Typing && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Escape))
                {
                    InputContext.LeaveField();
                    e.Use();
                }
            }
            else if (e.type == EventType.MouseDown)
            {
                InputContext.LeaveField();
            }
        }

        // Called every frame (IMGUI redraws nonstop). Scales everything with GUI.matrix, then draws either one pop-up
        // window or the panel (or pose editor) plus timeline. GUI state gets restored in finally.
        public void Draw()
        {
            HudTheme.Ensure();
            HandleFieldFocus();
            if (Time.frameCount - _lastDrawFrame > 2)
            {
                _shownAt = Time.unscaledTime;
            }
            _lastDrawFrame = Time.frameCount;

            // Layout is written for 1080p height; vw and vh are the screen size in those virtual units.
            float scale = Screen.height / 1080f * TrailerConfig.UiScale.Value;
            float vw = Screen.width / scale;
            float vh = Screen.height / scale;

            Matrix4x4 savedMatrix = GUI.matrix;
            Color savedColor = GUI.color;
            try
            {
                SetScale(scale);
                float sinceFlash = Time.unscaledTime - _flashAt;
                // Painting only happens on the Repaint event, other events (mouse, keys) skip it.
                if (sinceFlash < FlashSeconds && Event.current.type == EventType.Repaint)
                {
                    HudTheme.Fill(new Rect(0f, 0f, vw, vh), new Color(1f, 1f, 1f, 0.45f * (1f - sinceFlash / FlashSeconds)));
                }
                float ease = 1f - Mathf.Pow(1f - Mathf.Clamp01((Time.unscaledTime - _shownAt) / AnimSeconds), 3f);
                GUI.color = new Color(1f, 1f, 1f, ease);

                if (_c.Path.Countdown > 0f && Event.current.type == EventType.Repaint)
                {
                    var big = new GUIStyle(HudTheme.HudBrand) { fontSize = 140, alignment = TextAnchor.MiddleCenter };
                    GUI.Label(new Rect(0f, vh * 0.5f - 100f, vw, 200f), Mathf.CeilToInt(_c.Path.Countdown).ToString(CultureInfo.InvariantCulture), big);
                }

                // Only one pop-up window shows at a time, otherwise the normal panel.
                if (Spawner.Open)
                {
                    Spawner.Draw(vw, vh);
                }
                else if (Addons.Open)
                {
                    Addons.Draw(vw, vh);
                }
                else if (Gallery.Open)
                {
                    Gallery.Draw(vw, vh);
                }
                else
                {
                    DrawWorkspace(scale, vw, vh, (1f - ease) * 30f);
                }
            }
            finally
            {
                GUI.matrix = savedMatrix;
                GUI.color = savedColor;
                InputContext.RecordFieldFocus();
            }
        }

        private static void SetScale(float scale)
        {
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        }

        // The parts that sit over the game while composing a shot. Each one is scaled down when the screen is too small,
        // so the game stays visible.
        private void DrawWorkspace(float scale, float vw, float vh, float slide)
        {
            float left = 20f;
            float rightEdge = vw - 20f;
            if (PoseEditor.Open)
            {
                float pose = PanelLayout.Fit(vw * PanelLayout.MaxScreenFraction, PoseEditorSpace);
                SetScale(scale * pose);
                PoseEditor.Draw(vw / pose, vh / pose);
                left = PoseEditorSpace * pose + 20f;
            }
            else
            {
                bool right = TrailerConfig.PanelSide.Value == UiSide.Right;
                PanelLayout.Panel(vw, out float width, out float fit);
                SetScale(scale * fit);
                DrawPanel(vw / fit, vh / fit, width, right, scale * fit, slide);
                float taken = (width + Margin) * fit + 16f;
                if (right)
                {
                    rightEdge = vw - taken;
                }
                else
                {
                    left = taken;
                }
            }
            float timeline = PanelLayout.Fit(rightEdge - left, TimelineDesignWidth);
            SetScale(scale * timeline);
            Timeline.Draw(vw / timeline, vh / timeline, left / timeline, rightEdge / timeline);
        }

        // One window: title bar, tab list down the left, scrolling rows, last message and a status bar. Records the hit
        // area for PointerOverUi.
        private void DrawPanel(float vw, float vh, float width, bool right, float screenScale, float slide)
        {
            List<TabDef> tabs = Tabs;
            TabDef active = tabs[_tab];
            float contentWidth = width - PanelLayout.RailWidth - 18f - ScrollbarWidth - ScrollbarGap;

            string status = StatusText(active);
            float statusHeight = HudTheme.Status.CalcHeight(new GUIContent(status), width - 24f) + 14f;
            string message = _c.LastMessage ?? "";
            float messageHeight = message.Length > 0 ? HudTheme.Message.CalcHeight(new GUIContent(message), contentWidth) + 8f : 0f;

            bool compact = _c.Playback || _c.Camera.IsBeingPiloted;
            float height = PanelLayout.PanelHeight(vh, compact, TrailerConfig.PanelRows.Value, HudKit.RowHeight + HudKit.RowGap,
                TitleHeight + statusHeight + messageHeight, tabs.Count);
            float x = right ? vw - Margin - width + slide : Margin - slide;
            // Anchored to the bottom, so shrinking while flying opens up the top of the screen.
            var window = new Rect(x, vh - PanelLayout.EdgeMargin - height, width, height);
            _uiScreenRect = new Rect(window.x * screenScale, window.y * screenScale, window.width * screenScale, window.height * screenScale);

            HudTheme.Round(window, HudTheme.P.PanelBack, 5f);
            var titleBar = new Rect(window.x + 1f, window.y + 1f, window.width - 2f, TitleHeight);
            DrawTitleBar(titleBar, active);

            var statusBar = new Rect(titleBar.x, window.yMax - statusHeight, titleBar.width, statusHeight - 1f);
            var rail = new Rect(titleBar.x, titleBar.yMax, PanelLayout.RailWidth, statusBar.y - titleBar.yMax);
            DrawRail(rail, tabs);

            var area = new Rect(rail.xMax + 10f, rail.y + 6f, contentWidth, Mathf.Max(HudKit.RowHeight, rail.height - 12f - messageHeight));
            DrawRows(area, window, active);

            if (Event.current.type == EventType.Repaint)
            {
                if (message.Length > 0)
                {
                    GUI.Label(new Rect(area.x, statusBar.y - messageHeight, area.width, messageHeight), message, HudTheme.Message);
                }
                HudTheme.Fill(statusBar, HudTheme.P.TabFillActive);
                HudTheme.Fill(new Rect(statusBar.x, statusBar.y, statusBar.width, 1f), HudTheme.P.Line);
                GUI.Label(new Rect(statusBar.x + 11f, statusBar.y, statusBar.width - 22f, statusBar.height), status, HudTheme.Status);
                HudTheme.Outline(window, HudTheme.P.Border, 5f);
            }
        }

        // Tab name in the middle, SAVE for a raid snapshot and a close button that hides the menu.
        private void DrawTitleBar(Rect bar, TabDef active)
        {
            if (Event.current.type == EventType.Repaint)
            {
                HudTheme.Fill(bar, HudTheme.P.TabFillActive);
                HudTheme.Fill(new Rect(bar.x, bar.yMax - 1f, bar.width, 1f), HudTheme.P.Line);
                string title = PanelLayout.Tidy(Core.Locale.T(active.Title)) + " - Trailer";
                GUI.Label(new Rect(bar.x + 96f, bar.y, bar.width - 192f, bar.height), title, HudTheme.Heading);
            }
            // SAVE writes a snapshot of the current setup that the automatic export never overwrites.
            if (SpawnerWindow.Button(new Rect(bar.x + 6f, bar.y + 5f, 70f, bar.height - 10f), "Save", false))
            {
                try
                {
                    _c.LastMessage = "Saved " + RaidYamlExporter.SaveCopy(_c, "") + " (FRAME > Load Raid Snapshot).";
                }
                catch (Exception ex)
                {
                    Core.PhotoLog.Error("Raid snapshot save failed: " + ex);
                    _c.LastMessage = "Save failed: " + ex.Message;
                }
            }
            if (SpawnerWindow.Button(new Rect(bar.xMax - 32f, bar.y + 5f, 26f, bar.height - 10f), "X", false))
            {
                _c.UiVisible = false;
                InputContext.LeaveField();
                Core.PhotoLog.Info("UI hidden from the title bar. Show it again with " + TrailerConfig.UiToggleKey.Value + ".");
            }
        }

        // Tab list down the left side of the panel. Rows shrink when many tabs are shown.
        private void DrawRail(Rect rail, List<TabDef> tabs)
        {
            if (Event.current.type == EventType.Repaint)
            {
                HudTheme.Fill(rail, HudTheme.P.RailBack);
                HudTheme.Fill(new Rect(rail.xMax - 1f, rail.y, 1f, rail.height), HudTheme.P.Line);
            }
            float itemHeight = Mathf.Min(PanelLayout.MaxRailItem, (rail.height - 12f) / Mathf.Max(1, tabs.Count));
            for (int i = 0; i < tabs.Count; i++)
            {
                var r = new Rect(rail.x, rail.y + 6f + i * itemHeight, rail.width - 1f, itemHeight);
                bool active = _tab == i;
                if (GUI.Button(r, GUIContent.none, GUIStyle.none) && !active)
                {
                    SelectTab(i);
                }
                if (Event.current.type != EventType.Repaint)
                {
                    continue;
                }
                if (active)
                {
                    HudTheme.Fill(r, HudTheme.P.Highlight);
                }
                else if (r.Contains(Event.current.mousePosition))
                {
                    HudTheme.Fill(r, HudTheme.P.RowFillSelected);
                }
                GUI.Label(new Rect(r.x + 12f, r.y, r.width - 16f, r.height), PanelLayout.Tidy(Core.Locale.T(tabs[i].Title)), active ? HudTheme.RailTextActive : HudTheme.RailText);
            }
        }

        // The current tab's rows in a scroll area.
        private void DrawRows(Rect area, Rect window, TabDef active)
        {
            _rowsWidth = area.width;
            _viewH = area.height;
            float maxScroll = Mathf.Max(0f, _measured - area.height);
            var track = new Rect(area.xMax + ScrollbarGap, area.y, ScrollbarWidth, area.height);

            Event e = Event.current;
            // Eat the wheel event over the panel so it doesn't scroll anything else.
            if (e.type == EventType.ScrollWheel && window.Contains(e.mousePosition))
            {
                e.Use();
            }
            if (e.type == EventType.Repaint && _scrollTarget >= 0f)
            {
                _scroll.y = Mathf.Lerp(_scroll.y, _scrollTarget, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 16f));
                if (Mathf.Abs(_scroll.y - _scrollTarget) < 0.5f)
                {
                    _scroll.y = _scrollTarget;
                    _scrollTarget = -1f;
                }
            }
            _scroll.y = Mathf.Clamp(_scroll.y, 0f, maxScroll);

            // Rows are laid out with GUILayout inside a scroll view with hidden scrollbars (a custom one is drawn below).
            GUILayout.BeginArea(area);
            _scroll = GUILayout.BeginScrollView(_scroll, GUIStyle.none, GUIStyle.none);
            GUILayout.BeginVertical(GUILayout.Width(_rowsWidth - 4f));
            _kit.Width = _rowsWidth - 4f;
            _kit.BeginContent();
            DrawHowTo(active);
            active.Draw();
            _kit.EndContent();
            GUILayout.EndVertical();
            if (Event.current.type == EventType.Repaint)
            {
                // Content height is only known after layout, so it gets stored for the next frame.
                _measured = Mathf.Max(HudKit.RowHeight, GUILayoutUtility.GetLastRect().height);
                if (_kit.ScrollToFocus)
                {
                    Rect f = _kit.FocusRect;
                    if (f.yMin < _scroll.y) _scroll.y = f.yMin;
                    if (f.yMax > _scroll.y + area.height) _scroll.y = f.yMax - area.height;
                    _scrollTarget = -1f;
                    _kit.ScrollToFocus = false;
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            DrawScrollbar(track, area.height);
        }

        public SpawnerWindow Spawner { get; }

        public PoseEditorWindow PoseEditor { get; }

        public TimelineWindow Timeline { get; }

        public AddonCreatorWindow Addons { get; }

        public GalleryWindow Gallery { get; }

        // Mouse wheel priority: open pop-up window first, then timeline, pose editor, else the main panel.
        public void Scroll(float notches)
        {
            if (Spawner.Open)
            {
                Spawner.Scroll(notches);
                return;
            }
            if (Addons.Open)
            {
                Addons.Scroll(notches);
                return;
            }
            if (Gallery.Open)
            {
                Gallery.Scroll(notches);
                return;
            }
            if (Timeline.PointerOver)
            {
                Timeline.Scroll(notches);
                return;
            }
            if (PoseEditor.Open)
            {
                PoseEditor.Scroll(notches);
                return;
            }
            float max = Mathf.Max(0f, _measured - _viewH);
            if (Mathf.Abs(notches) < 0.01f || max <= 1f)
            {
                return;
            }
            float from = _scrollTarget >= 0f ? _scrollTarget : _scroll.y;
            _scrollTarget = Mathf.Clamp(from - notches * WheelStep, 0f, max);
        }

        // Hand-made scrollbar: a control id plus hotControl lets the thumb be dragged outside its rect.
        private void DrawScrollbar(Rect track, float viewH)
        {
            Event e = Event.current;
            int id = GUIUtility.GetControlID(ScrollbarHint, FocusType.Passive);
            float max = Mathf.Max(0f, _measured - viewH);
            if (max <= 1f)
            {
                if (GUIUtility.hotControl == id)
                {
                    GUIUtility.hotControl = 0;
                }
                return;
            }

            float thumbH = Mathf.Clamp(track.height * viewH / _measured, 36f, track.height);
            float travel = Mathf.Max(1f, track.height - thumbH);
            float thumbY = track.y + travel * Mathf.Clamp01(_scroll.y / max);
            var thumb = new Rect(track.x, thumbY, track.width, thumbH);

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && track.Contains(e.mousePosition))
                    {
                        if (!thumb.Contains(e.mousePosition))
                        {
                            thumbY = Mathf.Clamp(e.mousePosition.y - thumbH * 0.5f, track.y, track.yMax - thumbH);
                            _scroll.y = (thumbY - track.y) / travel * max;
                        }
                        _scrollTarget = -1f;
                        _scrollGrab = e.mousePosition.y - thumbY;
                        GUIUtility.hotControl = id;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        float y = Mathf.Clamp(e.mousePosition.y - _scrollGrab, track.y, track.yMax - thumbH);
                        _scroll.y = (y - track.y) / travel * max;
                        _scrollTarget = -1f;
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
                    bool dragging = GUIUtility.hotControl == id;
                    bool hover = track.Contains(e.mousePosition);
                    float cx = Mathf.Round(track.center.x);
                    HudTheme.Fill(new Rect(cx - 1f, track.y, 2f, track.height), HudTheme.P.Line);
                    HudTheme.Fill(new Rect(track.x, track.y, track.width, 2f), HudTheme.P.LineBright);
                    HudTheme.Fill(new Rect(track.x, track.yMax - 2f, track.width, 2f), HudTheme.P.LineBright);
                    float w = dragging || hover ? track.width : 6f;
                    Color c = dragging ? HudTheme.P.Highlight : (hover ? HudTheme.P.Value : HudTheme.P.LineBright);
                    HudTheme.Fill(new Rect(cx - w * 0.5f, thumb.y + 3f, w, thumb.height - 6f), c);
                    break;
            }
        }

        // Status bar text: the camera session mode, then the main keys unless key hints are turned off.
        private string StatusText(TabDef active)
        {
            string mode = _c.Frozen ? "Frozen" : (_c.Dilation.Active ? $"Live {_c.Dilation.Scale * 100f:0}%" : "Live");
            if (_c.Recording.Recording)
            {
                mode += ", recording";
            }
            else if (_c.Path.Playing || _c.Recording.Playing)
            {
                mode += ", playing";
            }
            var parts = new List<string> { Core.Locale.Show(mode) };
            if (TrailerConfig.ShowKeyHints.Value)
            {
                parts.Add(Hint(KeyName(TrailerConfig.UiCategoryPrev) + " / " + KeyName(TrailerConfig.UiCategoryNext), "Select Category"));
                if (active.Icon == "paths")
                {
                    parts.Add(Hint(KeyName(TrailerConfig.CreateKeyframe), "Add Keyframe"));
                }
                if (!_c.Frozen)
                {
                    parts.Add(Hint(KeyName(TrailerConfig.ToggleKey), "Freeze"));
                    parts.Add(Hint(KeyName(TrailerConfig.ChangeGameSpeedKey), "Slow Motion"));
                }
                else if (_c.StartedLive)
                {
                    parts.Add(Hint(KeyName(TrailerConfig.ToggleKey), "Unfreeze"));
                }
                parts.Add(Hint(KeyName(TrailerConfig.UiHide), "Show/Hide UI"));
                parts.Add(Hint(KeyName(TrailerConfig.UiExit), "Exit Trailer"));
            }
            return string.Join("   |   ", parts);
        }

        // Non-breaking spaces keep a key and its action on the same line when the bar wraps.
        private static string Hint(string key, string action) => (key + " " + Core.Locale.T(action)).Replace(' ', ' ');

        // State for EFFECTS, OVERLAYS and the pack filters of the save/load lists.
        private int _effectPreset;
        private string _filterName = "My Filter";
        private string _deleteFilter;

        private readonly Core.PackFilter _filterPacks = new Core.PackFilter();

        private readonly Core.PackFilter _rigPacks = new Core.PackFilter();

        private readonly Core.PackFilter _pathPacks = new Core.PackFilter();

        private readonly Core.PackFilter _presetPacks = new Core.PackFilter();
        private int _overlayCategory;
        private int _overlayPick;

        // Readable text for a keybind config entry, e.g. Ctrl+K, or - if unbound.
        public static string KeyName(ConfigEntry<KeyboardShortcut> entry)
        {
            KeyboardShortcut s = entry.Value;
            if (s.MainKey == KeyCode.None)
            {
                return "-";
            }
            return string.Join("+", s.Modifiers.Select(Pretty).Concat(new[] { Pretty(s.MainKey) }));
        }

        // Short names for a few keys, otherwise strips the Keypad/Alpha prefix.
        private static string Pretty(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.BackQuote: return "`";
                case KeyCode.Minus: return "-";
                case KeyCode.Equals: return "=";
                case KeyCode.Plus: return "+";
                case KeyCode.Less: return "<";
                case KeyCode.Greater: return ">";
                case KeyCode.Slash: return "/";
                case KeyCode.Backslash: return "\\";
                case KeyCode.LeftBracket: return "[";
                case KeyCode.RightBracket: return "]";
                case KeyCode.KeypadPlus: return "Num+";
                case KeyCode.UpArrow: return "Up";
                case KeyCode.DownArrow: return "Down";
                case KeyCode.LeftArrow: return "Left";
                case KeyCode.RightArrow: return "Right";
                case KeyCode.LeftControl: return "Ctrl";
                case KeyCode.LeftShift: return "Shift";
                case KeyCode.LeftAlt: return "Alt";
                case KeyCode.Backspace: return "Bksp";
                case KeyCode.PageUp: return "PgUp";
                case KeyCode.PageDown: return "PgDn";
                case KeyCode.Insert: return "Ins";
                case KeyCode.Delete: return "Del";
            }
            string name = key.ToString();
            if (name.StartsWith("Keypad", StringComparison.Ordinal))
            {
                return "Num" + name.Substring(6);
            }
            if (name.StartsWith("Alpha", StringComparison.Ordinal))
            {
                return name.Substring(5);
            }
            return name;
        }
    }
}
