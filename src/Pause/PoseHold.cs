using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using Trailer.Core;
using UnityEngine;

// Holds characters in their current pose by rewriting bone transforms right before rendering. Statue diff.
namespace Trailer.Pause
{
    // Runs on Application.onBeforeRender so it gets last hit over whatever animation wrote this frame.
    internal sealed class PoseHold
    {
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly HashSet<int> _ids = new HashSet<int>();
        private bool _hooked;

        public PoseHold(bool pinRoot)
        {
            PinRoot = pinRoot;
        }

        public bool PinRoot { get; }
        public int Count => _entries.Count;

        public void Add(Player player)
        {
            if (player == null || !_ids.Add(player.GetInstanceID()))
            {
                return;
            }
            _entries.Add(new Entry(player, PinRoot));
            if (!_hooked)
            {
                // Hook only while there are entries; Clear unhooks it. No camping.
                Application.onBeforeRender += Apply;
                _hooked = true;
            }
        }

        public void Clear()
        {
            if (_hooked)
            {
                Application.onBeforeRender -= Apply;
                _hooked = false;
            }
            _entries.Clear();
            _ids.Clear();
        }

        // Walks backwards so finished entries can be removed in place. Moonwalk tech.
        private void Apply()
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                bool keep;
                try
                {
                    keep = _entries[i].Hold();
                }
                catch (Exception ex)
                {
                    PhotoLog.WarnOnce("posehold", "Pose hold failed for one character: " + ex.Message);
                    keep = false;
                }
                if (!keep)
                {
                    _entries.RemoveAt(i);
                }
            }
        }

        // Per-character bone snapshot taken on the first Hold call. Locked in.
        private sealed class Entry
        {
            private readonly Player _player;
            private readonly bool _pinRoot;
            private Transform _root;
            private Vector3 _rootPos;
            private Quaternion _rootRot;
            private Transform[] _bones;
            private Vector3[] _pos;
            private Quaternion[] _rot;

            public Entry(Player player, bool pinRoot)
            {
                _player = player;
                _pinRoot = pinRoot;
            }

            public bool Hold()
            {
                if (_player == null || _player.HealthController == null || !_player.HealthController.IsAlive)
                {
                    return false;
                }
                // First call: capture local pose of every bone, plus held items outside the root. Grab all
                // the loot.
                if (_bones == null)
                {
                    _root = _player.Transform?.Original;
                    if (_root == null)
                    {
                        return false;
                    }
                    _rootPos = _root.position;
                    _rootRot = _root.rotation;
                    var all = new List<Transform>(_root.GetComponentsInChildren<Transform>(true).Where(t => t != _root));
                    GameObject hands = null;
                    try
                    {
                        hands = _player.HandsController?.ControllerGameObject;
                    }
                    catch (Exception)
                    {
                    }
                    if (hands != null && !hands.transform.IsChildOf(_root))
                    {
                        all.AddRange(hands.GetComponentsInChildren<Transform>(true));
                    }
                    _bones = all.ToArray();
                    _pos = new Vector3[_bones.Length];
                    _rot = new Quaternion[_bones.Length];
                    for (int i = 0; i < _bones.Length; i++)
                    {
                        _pos[i] = _bones[i].localPosition;
                        _rot[i] = _bones[i].localRotation;
                    }
                    return true;
                }
                // After capture: pin the root (if asked) then restore each bone's saved local pose. Hold that
                // angle.
                if (_pinRoot && _root != null && (_root.position != _rootPos || _root.rotation != _rootRot))
                {
                    _root.SetPositionAndRotation(_rootPos, _rootRot);
                }
                for (int i = 0; i < _bones.Length; i++)
                {
                    Transform t = _bones[i];
                    if (t != null)
                    {
                        t.localPosition = _pos[i];
                        t.localRotation = _rot[i];
                    }
                }
                return true;
            }
        }
    }
}
