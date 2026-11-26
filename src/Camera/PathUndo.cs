using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Undo and redo for edits to the camera path (Alt+Z and Alt+Shift+Z). Clutch.
namespace Trailer.Camera
{
    // Watches the path's Version number. When it changes, the state from just before the change goes on the undo stack.
    // A burst of changes (dragging a point, moving a slider) counts as one action, one combo: it ends after a short
    // pause.
    internal sealed class PathUndo
    {
        private const int Limit = 100;
        private const float SettleSeconds = 0.4f;

        private readonly List<JObject> _undo = new List<JObject>();
        private readonly List<JObject> _redo = new List<JObject>();
        // Path state at the last pause, so it's the "before" picture of the next action.
        private JObject _stable;
        // The path under watch. A different path (the active one was switched) starts a fresh history.
        private CameraPath _path;
        private int _seenVersion = -1;
        private bool _changing;
        private float _lastChange;

        public int UndoCount => _undo.Count;
        public int RedoCount => _redo.Count;

        // Call every frame with the live path. No AFK.
        public void Tick(CameraPath path, float now)
        {
            if (!ReferenceEquals(path, _path))
            {
                Reset();
                _path = path;
            }
            if (_stable == null)
            {
                _stable = Snap(path);
                _seenVersion = path.Version;
                return;
            }
            if (path.Version != _seenVersion)
            {
                _seenVersion = path.Version;
                if (!_changing)
                {
                    _undo.Add(_stable);
                    if (_undo.Count > Limit)
                    {
                        _undo.RemoveAt(0);
                    }
                    _redo.Clear();
                    _changing = true;
                }
                _lastChange = now;
            }
            else if (_changing && now - _lastChange > SettleSeconds)
            {
                _stable = Snap(path);
                _changing = false;
            }
        }

        public bool Undo(CameraPath path)
        {
            if (!ReferenceEquals(path, _path) || _undo.Count == 0)
            {
                return false;
            }
            Swap(path, _undo, _redo);
            return true;
        }

        public bool Redo(CameraPath path)
        {
            if (!ReferenceEquals(path, _path) || _redo.Count == 0)
            {
                return false;
            }
            Swap(path, _redo, _undo);
            return true;
        }

        // Full memory wipe, for example when a session ends.
        public void Reset()
        {
            _undo.Clear();
            _redo.Clear();
            _stable = null;
            _changing = false;
            _seenVersion = -1;
        }

        // Moves the current state onto "to", clutches back the newest state from "from", and rebases the
        // watcher.
        private void Swap(CameraPath path, List<JObject> from, List<JObject> to)
        {
            to.Add(Snap(path));
            JObject target = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            string name = path.Name;
            int selected = path.SelectedNode;
            PathStorage.RestoreSnapshot(path, target);
            path.Name = name;
            path.SelectedNode = Mathf.Clamp(selected, -1, path.Keys.Count - 1);
            path.MarkDirty();
            _stable = Snap(path);
            _seenVersion = path.Version;
            _changing = false;
        }

        private static JObject Snap(CameraPath path)
        {
            return JObject.FromObject(PathStorage.CapturePath(path));
        }
    }
}
