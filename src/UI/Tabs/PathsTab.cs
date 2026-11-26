using System.Globalization;
using System.Linq;
using Trailer.Camera;
using Trailer.Core;
using UnityEngine;

// MONTAGE tab (camera paths): keyframe list and editors, PMC route record/replay, camera takes, save/load,
// plus the on-screen mouse editing of path points and bezier handles. Clip farm HQ. Part of the partial class
// TrailerUI.
namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        // _pathHandles turns on dragging points in the game view; the other bools pop sections open or closed.
        private bool _pathHandles = true;
        private bool _showPathOptions;
        private bool _showKeyframeTools;
        private bool _showCameraTake;
        private bool _showPathLibrary;

        // Curve controls for one keyframe: smoothness slider, or manual bezier handles (optionally separate in/out).
        // Smooth like a clean flick.
        private void DrawKeyCurve(CameraPath path, int i)
        {
            PathKeyframe k = path.Keys[i];
            bool manual = _kit.Toggle("  Manual Handles", k.ManualTangent);
            if (manual != k.ManualTangent)
            {
                if (manual)
                {
                    path.MakeManual(i);
                }
                else
                {
                    k.ManualTangent = false;
                    path.MarkDirty();
                }
            }
            if (!k.ManualTangent)
            {
                float tension = _kit.Slider("  Curve Smoothness", k.Tension, 0f, 3f, 0.05f, "0.00");
                if (!Mathf.Approximately(tension, k.Tension))
                {
                    k.Tension = tension;
                    path.MarkDirty();
                }
                return;
            }
            bool broken = _kit.Toggle("  Separate In/Out Handles", k.BrokenTangent);
            if (broken != k.BrokenTangent)
            {
                k.InTangent = path.InHandle(i);
                k.BrokenTangent = broken;
                path.MarkDirty();
            }
            float length = k.OutTangent.magnitude;
            float newLength = _kit.Slider("  Handle Length", length, 0f, 50f, 0.1f, "0.0", " m");
            if (Mathf.Abs(newLength - length) > 0.001f)
            {
                Vector3 dir = length > 1e-4f ? k.OutTangent / length : _c.Camera.Rotation * Vector3.forward;
                k.OutTangent = dir * newLength;
                path.MarkDirty();
            }
            if (_kit.Action("  Aim Handle With Camera", "Aim"))
            {
                k.OutTangent = (_c.Camera.Rotation * Vector3.forward) * Mathf.Max(length, 1f);
                path.MarkDirty();
            }
        }

        // Per-keyframe speed, ease and hold times. Only shows up when the path uses per-point timing.
        private void DrawKeyTiming(CameraPath path, int i)
        {
            if (!path.PerPointTiming)
            {
                return;
            }
            PathKeyframe k = path.Keys[i];
            bool last = i == path.Keys.Count - 1;
            if (!last)
            {
                k.Speed = _kit.LogSlider("  Speed From Here", k.Speed, 0.05f, 10f, "0.00", "x");
                k.Accel = _kit.Slider("  Speed Up Leaving", k.Accel, 0f, 10f, 0.1f, "0.0", " s");
            }
            if (i > 0)
            {
                k.Decel = _kit.Slider("  Slow Down Arriving", k.Decel, 0f, 10f, 0.1f, "0.0", " s");
            }
            k.Hold = _kit.Slider(i == 0 ? "  Start Delay" : (last ? "  End Delay" : "  Wait Here"), k.Hold, 0f, 60f, 0.1f, "0.0", " s");
        }

        // Drag state for on-screen editing: key index (-1 none), 0 = the point or 1/2 = out/in handle, and where the drag began.
        // Tracked.
        private int _dragKey = -1;

        private int _dragPart;

        private Vector3 _dragStart;

        // Draws and handles the on-screen path points and handles every IMGUI pass. Sits out unless handles are on and the
        // MONTAGE tab is open.
        public void DrawPathEditor()
        {
            CameraPath path = _c.Path;
            UnityEngine.Camera cam = _c.Camera.Camera;
            if (!_pathHandles || cam == null || Spawner.Open || PoseEditor.Open || _c.Playback || _tab >= Tabs.Count || Tabs[_tab].Title != "MONTAGE" || path.Keys.Count == 0)
            {
                _dragKey = -1;
                return;
            }
            Event e = Event.current;
            HudTheme.Ensure();
            int selected = path.SelectedNode;
            Color pointColor = HudTheme.P.Highlight;
            Color handleColor = new Color(0.35f, 0.9f, 1f, 0.95f);

            // Repaint: draw a dot and a label for each keyframe, plus handle lines for the selected one.
            // Callouts up.
            if (e.type == EventType.Repaint)
            {
                for (int i = 0; i < path.Keys.Count; i++)
                {
                    if (!ToGui(cam, path.Keys[i].Position, out Vector2 p))
                    {
                        continue;
                    }
                    bool isSelected = i == selected;
                    float s = isSelected ? 8f : 6f;
                    var dot = new Rect(p.x - s, p.y - s, s * 2f, s * 2f);
                    HudTheme.Fill(dot, isSelected ? pointColor : new Color(pointColor.r, pointColor.g, pointColor.b, 0.85f));
                    HudTheme.Border(dot, Color.black);
                    string text = (i == 0 ? "START " : (i == path.Keys.Count - 1 ? "END " : "")) + "KEYFRAME " + (i + 1).ToString(CultureInfo.InvariantCulture) + (path.FollowKey == i ? ", FOLLOWS CAMERA" : "");
                    GUIStyle style = isSelected ? HudTheme.BoxTextHi : HudTheme.ValueSelected;
                    float w = style.CalcSize(new GUIContent(text)).x + 12f;
                    var tag = new Rect(p.x + 10f, p.y - 30f, w, 22f);
                    HudTheme.Fill(tag, isSelected ? pointColor : new Color(0f, 0f, 0f, 0.75f));
                    HudTheme.Border(tag, isSelected ? Color.white : pointColor);
                    GUI.Label(tag, text, style);
                }
                // Every keyframe shows its curve handles, so you can grab the bend without selecting the point first.
                // The first point has no incoming curve and the last has no outgoing one.
                for (int i = 0; i < path.Keys.Count; i++)
                {
                    Vector3 at = path.Keys[i].Position;
                    bool isSelected = i == selected;
                    Color c = isSelected ? handleColor : new Color(handleColor.r, handleColor.g, handleColor.b, 0.55f);
                    float half = isSelected ? 6f : 4f;
                    for (int part = 1; part <= 2; part++)
                    {
                        if ((part == 1 && i == path.Keys.Count - 1) || (part == 2 && i == 0))
                        {
                            continue;
                        }
                        if (ToGui(cam, at, out Vector2 a) && ToGui(cam, HandlePoint(path, i, part), out Vector2 h))
                        {
                            DrawLine(a, h, c);
                            HudTheme.Fill(new Rect(h.x - half, h.y - half, half * 2f, half * 2f), c);
                            HudTheme.Border(new Rect(h.x - half, h.y - half, half * 2f, half * 2f), Color.black);
                        }
                    }
                }
            }

            Vector2 mouse = e.mousePosition;
            // Click snipes the nearest point or handle within 14 px. Clicks on the Trailer panel itself are
            // ignored.
            if (e.type == EventType.MouseDown && e.button == 0 && !_uiScreenRect.Contains(mouse))
            {
                int hitKey = -1;
                int hitPart = 0;
                float best = 14f;
                for (int i = 0; i < path.Keys.Count; i++)
                {
                    for (int part = 1; part <= 2; part++)
                    {
                        if ((part == 1 && i == path.Keys.Count - 1) || (part == 2 && i == 0))
                        {
                            continue;
                        }
                        if (ToGui(cam, HandlePoint(path, i, part), out Vector2 h) && Vector2.Distance(h, mouse) < best)
                        {
                            best = Vector2.Distance(h, mouse);
                            hitKey = i;
                            hitPart = part;
                        }
                    }
                }
                for (int i = 0; i < path.Keys.Count; i++)
                {
                    if (ToGui(cam, path.Keys[i].Position, out Vector2 p) && Vector2.Distance(p, mouse) < best)
                    {
                        best = Vector2.Distance(p, mouse);
                        hitKey = i;
                        hitPart = 0;
                    }
                }
                if (hitKey >= 0)
                {
                    path.FollowKey = -1;
                    _dragKey = hitKey;
                    _dragPart = hitPart;
                    _dragStart = hitPart == 0 ? path.Keys[hitKey].Position : HandlePoint(path, hitKey, hitPart);
                    path.SelectedNode = hitKey;
                    if (hitPart != 0)
                    {
                        path.MakeManual(hitKey);
                        if (e.alt && !path.Keys[hitKey].BrokenTangent)
                        {
                            path.Keys[hitKey].InTangent = path.InHandle(hitKey);
                            path.Keys[hitKey].BrokenTangent = true;
                        }
                    }
                    _kit.ClearBuffers($"k{hitKey}");
                    e.Use();
                }
            }
            // Dragging moves the grabbed point or handle along a ray-plane hit. e.Use() eats the event so the game does not see
            // it. Total stealth.
            else if (e.type == EventType.MouseDrag && _dragKey >= 0 && _dragKey < path.Keys.Count)
            {
                if (DragTarget(cam, mouse, e.shift, out Vector3 target))
                {
                    PathKeyframe k = path.Keys[_dragKey];
                    if (_dragPart == 0)
                    {
                        k.Position = target;
                    }
                    else if (_dragPart == 1)
                    {
                        k.OutTangent = target - k.Position;
                    }
                    else if (k.BrokenTangent)
                    {
                        k.InTangent = target - k.Position;
                    }
                    else
                    {
                        k.OutTangent = k.Position - target;
                    }
                    path.MarkDirty();
                    _kit.ClearBuffers($"k{_dragKey}");
                }
                e.Use();
            }
            else if (e.rawType == EventType.MouseUp && e.button == 0 && _dragKey >= 0)
            {
                _dragKey = -1;
                e.Use();
            }
        }

        // World position of a handle: the keyframe position plus its out (part 1) or in tangent. Lock it in.
        private static Vector3 HandlePoint(CameraPath path, int key, int part)
        {
            return path.Keys[key].Position + (part == 1 ? path.OutHandle(key) : path.InHandle(key));
        }

        // Turns the mouse position into a world point. Normal drag stays on a horizontal plane; Shift drag moves only up and
        // down. Vertical tech.
        private bool DragTarget(UnityEngine.Camera cam, Vector2 mouse, bool vertical, out Vector3 target)
        {
            target = _dragStart;
            Ray ray = ScreenSpace.ScreenRay(cam, new Vector2(mouse.x, Screen.height - mouse.y));
            Vector3 normal = vertical ? Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up) : Vector3.up;
            if (normal.sqrMagnitude < 1e-4f)
            {
                normal = Vector3.forward;
            }
            var plane = new Plane(normal.normalized, _dragStart);
            if (!plane.Raycast(ray, out float distance) || distance > 2000f)
            {
                return false;
            }
            Vector3 hit = ray.GetPoint(distance);
            target = vertical ? new Vector3(_dragStart.x, hit.y, _dragStart.z) : new Vector3(hit.x, _dragStart.y, hit.z);
            return true;
        }

        // World point to IMGUI coordinates; false if it is not visible. No wallhacks.
        private static bool ToGui(UnityEngine.Camera cam, Vector3 world, out Vector2 gui)
        {
            return ScreenSpace.WorldToGui(cam, world, out gui);
        }

        // IMGUI has no line call, so the galaxy-brain play is to rotate GUI.matrix around a and draw a thin
        // rect, then restore the matrix.
        private static void DrawLine(Vector2 a, Vector2 b, Color color)
        {
            Vector2 d = b - a;
            float length = d.magnitude;
            if (length < 1f)
            {
                return;
            }
            Matrix4x4 saved = GUI.matrix;
            float angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            GUIUtility.RotateAroundPivot(angle, a);
            HudTheme.Fill(new Rect(a.x, a.y - 1f, length, 2f), color);
            GUI.matrix = saved;
        }

        // Draws the whole tab top to bottom: control, PMC route, path build, keyframes, take, options, save/load.
        // Full clear.
        private void DrawPaths()
        {
            PathSet set = _c.Paths;
            _kit.Section("MAKE A MONTAGE");
            _kit.Note($"Move the camera to each shot and press {KeyName(TrailerConfig.CreateKeyframe)}. Select or edit keyframes below, then preview or record the path.");
            _kit.Value("Movement Control", _c.Frozen ? "Frozen: Camera" : (_c.CameraHasMouse ? "Live: Camera" : "Live: PMC"));
            if (_c.Live)
            {
                if (_kit.Action("Switch Control", _c.CameraHasMouse ? "Use PMC" : "Use Camera"))
                {
                    _c.CameraHasMouse = !_c.CameraHasMouse;
                    _c.LastMessage = _c.CameraHasMouse ? "Mouse and movement control the camera." : "Mouse and movement control your PMC.";
                }
            }
            _kit.Note($"Live: {KeyName(TrailerConfig.UnsnapKey)}, Camera / PMC: {KeyName(TrailerConfig.CameraMouseKey)}, Detach: {KeyName(TrailerConfig.DetachKey)}, Slow motion: {KeyName(TrailerConfig.ChangeGameSpeedKey)}.");
            _kit.Section("MOVE PMC");
            if (_c.Frozen)
            {
                _kit.Note("Aim the center of the screen at ground you can walk on. Teleport only works while the raid is frozen.");
                if (_kit.Action("Teleport PMC to Aim Point", "Move"))
                {
                    _c.TeleportPlayerToAimPoint();
                }
            }
            else
            {
                _kit.Value("Teleport PMC", $"Freeze the raid with {KeyName(TrailerConfig.ToggleKey)} to enable.");
            }

            PlayerMovementScript movement = _c.MovementScript;
            _kit.Section("RECORD PMC MOVEMENT");
            _kit.Note("Record movement and turning, then replay them with EFT's movement system. Combat actions aren't recorded. A replay starts at the recorded start point and returns there when it ends. Terrain and collisions can change the route. The route is kept until this Trailer session ends.");
            _kit.Value("Movement Route", movement.Recording
                ? $"RECORDING: {movement.Duration:0.0}s"
                : (movement.SampleCount > 0 ? $"{movement.Duration:0.0}s, {movement.SampleCount} samples" : "No route recorded"));
            int movementAction = _kit.Buttons(
                movement.Recording ? "Stop Recording" : "Record Route",
                movement.Playing ? "Stop Playback" : "Play Route");
            if (movementAction == 0)
            {
                if (movement.Recording) _c.EndPlayerMovementRecording();
                else _c.BeginPlayerMovementRecording();
            }
            else if (movementAction == 1)
            {
                if (movement.Playing) _c.StopPlayerMovementPlayback();
                else _c.PlayPlayerMovement();
            }
            movement.LoopBack = _kit.Toggle("Loop Back to Start", movement.LoopBack);
            if (movementAction >= 0)
            {
                _kit.ClearBuffers();
            }
            _kit.Note($"Optional shortcuts: {KeyName(TrailerConfig.RecordPlayerMovement)} record/stop, {KeyName(TrailerConfig.PlayPlayerMovement)} play/stop. A route can play at the same time as a camera path. The FIGHT tab starts the route, a camera path and bot orders together.");
            if (_kit.Action("Save / Load PMC Route", _routeFiles ? "Hide" : "Show"))
            {
                _routeFiles = !_routeFiles;
            }
            if (_routeFiles)
            {
                _routeName = _kit.Text("Route File Name", _routeName);
                if (_kit.Action("Save Route", "Save"))
                {
                    try
                    {
                        _routeMessage = "Saved " + System.IO.Path.GetFileName(MovementStorage.Save(movement, _routeName));
                    }
                    catch (System.Exception ex)
                    {
                        _routeMessage = "Save failed: " + ex.Message;
                    }
                }
                foreach (string file in _kit.Packs(_routePacks, MovementStorage.Directory, MovementStorage.List()))
                {
                    if (_kit.ListRow(_routePacks.Show(file), "", "Load") == 0)
                    {
                        movement.StopPlayback();
                        string error = MovementStorage.Load(file, movement);
                        _kit.ClearBuffers();
                        _routeMessage = error == null ? "Loaded " + ContentPacks.Display(file) : ContentPacks.Display(file) + ": " + error;
                    }
                }
                if (_routeMessage != null)
                {
                    _kit.Note(_routeMessage);
                }
            }

            _kit.Section("1. BUILD AND PREVIEW YOUR PATH");
            string[] names = set.Paths.Select(p => $"{p.Name} ({p.Keys.Count})").ToArray();
            int pick = _kit.Selector("Active Path", names, set.ActiveIndex);
            if (pick != set.ActiveIndex)
            {
                set.Select(pick);
                _kit.ClearBuffers();
                _editKey = -1;
            }
            int ps = _kit.Buttons("New Path", "Copy Path", set.Paths.Count > 1 ? "Delete Path" : "Clear Path");
            if (ps == 0)
            {
                set.Add();
            }
            else if (ps == 1)
            {
                set.Duplicate();
            }
            else if (ps == 2)
            {
                set.RemoveActive();
            }
            if (ps >= 0)
            {
                _kit.ClearBuffers();
                _editKey = -1;
            }

            CameraPath path = _c.Path;
            // The middle button swaps between Play and Pause depending on the path state.
            int b = _kit.Buttons("Add Keyframe", path.Playing && !path.Paused ? "Pause" : "Play Path", "Stop");
            if (b == 0)
            {
                _c.AddKeyframe();
            }
            else if (b == 1)
            {
                if (path.Playing)
                {
                    path.Paused = !path.Paused;
                }
                else
                {
                    _c.PlayPath();
                }
            }
            else if (b == 2)
            {
                path.Stop();
            }
            if (path.CanPlay)
            {
                if (_kit.Action("Play Path + Control PMC", "Go Live & Play"))
                {
                    _c.StartDollyCam();
                }
                _kit.Note($"Plays this path live while you control your PMC. The dressed PMC copy keeps following your movement and animation after the path ends, until you leave Trailer. Press {KeyName(TrailerConfig.CameraMouseKey)} to switch control back to the camera.");
            }

            if (path.PerPointTiming)
            {
                _kit.Value("Path Duration", $"{path.Duration:0.0} s (per-point timing)");
            }
            else
            {
                path.Duration = _kit.LogSlider("Play Time", path.Duration, CameraPath.MinDuration, CameraPath.MaxDuration, "0.0", " s");
            }
            path.Loop = _kit.Toggle("Loop Path", path.Loop);
            _kit.Value("Path", $"{path.Keys.Count} keyframes, {path.Length:0.0} m" + (path.Playing ? $", {path.Time:0.0}/{path.Duration:0.0} s" : ""));

            _kit.Section("2. SELECT OR EDIT A KEYFRAME");
            _kit.Note("Select jumps the camera to a keyframe. Edit opens its controls right below it. Delete removes that keyframe.");
            if (path.Keys.Count == 0)
            {
                _kit.Note($"No keyframes yet. Fly the camera to your first shot and press {KeyName(TrailerConfig.CreateKeyframe)}.");
            }
            for (int i = 0; i < path.Keys.Count; i++)
            {
                PathKeyframe k = path.Keys[i];
                string kind = i == 0 ? "start" : (i == path.Keys.Count - 1 ? "end" : "");
                string label = i == path.SelectedNode ? $"Selected: keyframe {i + 1}" : $"Keyframe {i + 1} {kind}";
                int action = _kit.ListRow(label, $"{k.Position.x:0.0}, {k.Position.y:0.0}, {k.Position.z:0.0}, {k.Fov:0}°", "Select", "Edit", "Delete");
                if (action == 0)
                {
                    _c.SelectKeyframe(i);
                    _editKey = -1;
                }
                else if (action == 1)
                {
                    _c.SelectKeyframe(i);
                    _editKey = _editKey == i ? -1 : i;
                }
                else if (action == 2)
                {
                    path.RemoveAt(i);
                    _kit.ClearBuffers();
                    _editKey = -1;
                    break;
                }
                if (_editKey == i)
                {
                    DrawKeyframeEditor(path, i);
                }
            }

            bool hasSelection = path.SelectedNode >= 0 && path.SelectedNode < path.Keys.Count;
            if (hasSelection && _kit.Action("More Keyframe Actions", _showKeyframeTools ? "Hide" : "Show"))
            {
                _showKeyframeTools = !_showKeyframeTools;
            }
            if (hasSelection && _showKeyframeTools)
            {
                int nav = _kit.Buttons("First", "Previous", "Next", "Last");
                if (nav == 0) _c.SelectKeyframe(0);
                else if (nav == 1) _c.SelectKeyframe(path.SelectedNode - 1);
                else if (nav == 2) _c.SelectKeyframe(path.SelectedNode + 1);
                else if (nav == 3) _c.SelectKeyframe(path.Keys.Count - 1);

                int edit = _kit.Buttons("Insert Before", "Insert After", "Replace Selected");
                if (edit == 0 || edit == 1)
                {
                    _c.InsertKeyframe(before: edit == 0);
                    _kit.ClearBuffers();
                    _editKey = -1;
                }
                else if (edit == 2)
                {
                    _c.ReplaceKeyframe();
                    _kit.ClearBuffers();
                }
                _kit.Note($"Shortcuts: {KeyName(TrailerConfig.PathPrevNode)} / {KeyName(TrailerConfig.PathNextNode)} previous / next; {KeyName(TrailerConfig.PathInsertBefore)} / {KeyName(TrailerConfig.PathInsertAfter)} insert; {KeyName(TrailerConfig.PathReplaceNode)} replace."
                          + (set.Paths.Count > 1 && TrailerConfig.PathCutKeys.Value ? " While playing, Alt+1-9 cuts between paths." : ""));
            }

            CameraRecording rec = _c.Recording;
            if (_kit.Action("Record / Replay Camera Take (Optional)", _showCameraTake ? "Hide" : "Show"))
            {
                _showCameraTake = !_showCameraTake;
            }
            if (_showCameraTake)
            {
                _kit.Section("CAMERA TAKE");
                _kit.Note("Save a hand-flown camera move to replay or reuse later. For a finished MP4, use the recorder above.");
                _kit.Value("Camera Take", $"{rec.Duration:0.0} s, {rec.Samples.Count} samples" + (rec.Recording ? ", RECORDING" : "") + (rec.Playing ? $", {rec.PlayTime:0.0} s" : ""));
                int r = _kit.Buttons(rec.Recording ? "Recording" : "Record Camera", "Continue Take", "Stop Recording");
                if (r == 0)
                {
                    _c.BeginRecording(false);
                }
                else if (r == 1)
                {
                    _c.BeginRecording(true);
                }
                else if (r == 2)
                {
                    _c.EndRecording();
                }
                int pl = _kit.Buttons(rec.Playing && !rec.Paused ? "Pause Take" : "Play Take", "Stop Playback");
                if (pl == 0)
                {
                    if (rec.Playing)
                    {
                        rec.Paused = !rec.Paused;
                    }
                    else
                    {
                        _c.PlayRecording();
                    }
                }
                else if (pl == 1)
                {
                    rec.StopPlayback();
                }
                rec.Loop = _kit.Toggle("Loop Camera Take", rec.Loop);
                _kit.Note($"Shortcuts: {KeyName(TrailerConfig.BeginRecording)} record / stop, {KeyName(TrailerConfig.ContinueRecording)} continue, {KeyName(TrailerConfig.PlayRecording)} play.");
            }

            DrawVideoRecording();

            if (_kit.Action("Fine-Tune Path (Optional)", _showPathOptions ? "Hide" : "Show"))
            {
                _showPathOptions = !_showPathOptions;
            }
            if (_showPathOptions)
            {
                _kit.Section("PATH TIMING AND CURVE");
                path.PerPointTiming = _kit.Selector("Timing", new[] { "Whole Path Duration", "Per Point Speed" }, path.PerPointTiming ? 1 : 0) == 1;
                if (path.PerPointTiming)
                {
                    path.BaseSpeed = _kit.LogSlider("Base Speed", path.BaseSpeed, 0.05f, 50f, "0.00", " m/s");
                    _kit.Value("Path Duration", $"{path.Duration:0.0} s (from the points)");
                }
                else
                {
                    path.ConstantSpeed = _kit.Toggle("Constant Speed", path.ConstantSpeed);
                    path.EaseIn = _kit.Toggle("Ease In", path.EaseIn);
                    path.EaseOut = _kit.Toggle("Ease Out", path.EaseOut);
                }
                path.UseCountdown = _kit.Toggle("3 s Countdown", path.UseCountdown);
                TrailerConfig.PathUsesRealTime.Value = _kit.Toggle("Play In Real Time", TrailerConfig.PathUsesRealTime.Value);

                if (_kit.Action("Animation Timeline (Advanced)", Timeline.Open ? "Close" : "Open"))
                {
                    Timeline.Toggle();
                }

                _kit.Section("ON-SCREEN PATH EDITING");
                _pathHandles = _kit.Toggle("Edit Points On Screen", _pathHandles);
                _c.PathVisuals.Enabled = _kit.Toggle("Show Path In World", _c.PathVisuals.Enabled);
                if (_pathHandles && path.Keys.Count > 0)
                {
                    _kit.Note("Drag a numbered point to move it. Shift+drag moves it up or down. Drag a point's square handles to bend the curve.");
                }

                _kit.Section("HANDHELD CAMERA SHAKE");
                DrawShake(_c.Camera.Shake.Path);
            }

            if (_kit.Action("Save / Load Path (Optional)", _showPathLibrary ? "Hide" : "Show"))
            {
                _showPathLibrary = !_showPathLibrary;
            }
            if (_showPathLibrary)
            {
                _kit.Section("SAVE OR LOAD A PATH / CAMERA TAKE");
                _fileName = _kit.Text("File Name", _fileName);
                int s = _kit.Buttons("Save Path", "Save Camera Take");
                try
                {
                    if (s == 0)
                    {
                        _fileMessage = "Saved " + System.IO.Path.GetFileName(PathStorage.SavePath(path, _fileName));
                    }
                    else if (s == 1)
                    {
                        _fileMessage = "Saved " + System.IO.Path.GetFileName(PathStorage.SaveRecording(rec, _fileName));
                    }
                }
                catch (System.Exception ex)
                {
                    _fileMessage = "Save failed: " + ex.Message;
                }
                foreach (string file in _kit.Packs(_pathPacks, PathStorage.Directory, PathStorage.List()))
                {
                    if (_kit.ListRow(_pathPacks.Show(file), "", "Load") == 0)
                    {
                        string error = PathStorage.Load(file, path, rec);
                        _kit.ClearBuffers();
                        _editKey = -1;
                        _fileMessage = error == null ? "Loaded " + ContentPacks.Display(file) : ContentPacks.Display(file) + ": " + error;
                    }
                }
                if (_fileMessage != null)
                {
                    _kit.Note(_fileMessage);
                }
            }
        }

        // Edit panel under one keyframe: follow camera, position, rotation, zoom, then curve and timing. Full
        // kit.
        private void DrawKeyframeEditor(CameraPath path, int i)
        {
            PathKeyframe k = path.Keys[i];
            bool following = path.FollowKey == i;
            if (_kit.Action("Follow Camera", following ? "Stop Following" : "Move With Camera"))
            {
                path.FollowKey = following ? -1 : i;
                if (!following)
                {
                    _c.SelectKeyframe(i);
                    path.FollowKey = i;
                    _c.LastMessage = $"Keyframe {i + 1} follows the camera. Fly it into place, then press Stop Following.";
                }
                _kit.ClearBuffers($"k{i}");
            }
            if (path.FollowKey == i)
            {
                _kit.Note("This keyframe moves with the camera until you press Stop Following.");
            }
            else
            {
                float[] pos = { k.Position.x, k.Position.y, k.Position.z };
                _kit.Floats("Position X Y Z", $"k{i}p", pos);
                var newPos = new Vector3(pos[0], pos[1], pos[2]);
                if (newPos != k.Position)
                {
                    k.Position = newPos;
                    path.MarkDirty();
                }
                // Rotation is tuned as yaw/pitch/roll sliders and converted back to a quaternion when changed.
                Vector3 e = k.Rotation.eulerAngles;
                float yaw = Mathf.DeltaAngle(0f, e.y);
                float pitch = PhotoCameraController.NormalizePitch(e.x);
                float roll = PhotoCameraController.NormalizePitch(e.z);
                float nYaw = _kit.Slider("Turn Left / Right", yaw, -180f, 180f, 1f, "0", "°");
                float nPitch = _kit.Slider("Look Up / Down", pitch, -89f, 89f, 1f, "0", "°");
                float nRoll = _kit.Slider("Tilt", roll, -180f, 180f, 1f, "0", "°");
                if (Mathf.Abs(nYaw - yaw) > 0.01f || Mathf.Abs(nPitch - pitch) > 0.01f || Mathf.Abs(nRoll - roll) > 0.01f)
                {
                    k.Rotation = Quaternion.Euler(nPitch, nYaw, nRoll);
                    path.MarkDirty();
                }
                float fov = _kit.Slider("Zoom (Field Of View)", k.Fov, PhotoCameraController.MinFov, PhotoCameraController.MaxFov, 1f, "0", "°");
                if (!Mathf.Approximately(fov, k.Fov))
                {
                    k.Fov = fov;
                    path.MarkDirty();
                }
                int keyAction = _kit.Buttons("Copy Current Camera", "Go To Keyframe");
                if (keyAction == 0)
                {
                    k.Position = _c.Camera.Position;
                    k.Rotation = _c.Camera.Rotation;
                    k.Fov = _c.Camera.Fov;
                    _kit.ClearBuffers($"k{i}");
                    path.MarkDirty();
                }
                else if (keyAction == 1)
                {
                    _c.SelectKeyframe(i);
                }
            }
            DrawKeyCurve(path, i);
            DrawKeyTiming(path, i);
        }

    }
}
