using System.Collections.Generic;
using UnityEngine;

// Draws the active path in the world: a goated green curve, spheres at keys, blue facing ticks and orange curve
// handles.
namespace Trailer.Camera
{
    internal sealed class PathVisuals
    {
        // The world objects for one keyframe. They get run back while the number of keys stays the same.
        private sealed class KeyVisual
        {
            public GameObject Sphere;
            public LineRenderer Tick;
            public readonly LineRenderer[] Arm = new LineRenderer[2];
            public readonly GameObject[] Knob = new GameObject[2];
        }

        private GameObject _root;
        private LineRenderer _curve;
        private readonly List<KeyVisual> _keys = new List<KeyVisual>();
        private Material _material;
        private int _builtVersion = -1;
        private CameraPath _builtPath;

        public bool Enabled { get; set; } = true;

        // Skips work unless the path or its Version changed. Objects only get rebuilt when the key count changes;
        // otherwise they're moved in place, because dragging bumps the Version every frame.
        public void Update(CameraPath path, bool visible)
        {
            int version = path.Version;
            bool show = Enabled && visible && path.Keys.Count > 0;
            if (!show)
            {
                if (_root != null)
                {
                    _root.SetActive(false);
                }
                return;
            }

            EnsureRoot();
            _root.SetActive(true);
            if (version == _builtVersion && ReferenceEquals(path, _builtPath))
            {
                return;
            }
            _builtVersion = version;
            _builtPath = path;

            List<Vector3> points = path.Keys.Count >= 2 ? path.Polyline() : new List<Vector3>();
            _curve.positionCount = points.Count;
            _curve.SetPositions(points.ToArray());

            if (_keys.Count != path.Keys.Count)
            {
                Rebuild(path.Keys.Count);
            }
            for (int i = 0; i < path.Keys.Count; i++)
            {
                Place(_keys[i], path, i);
            }
        }

        // Wipes the old objects and cooks fresh ones for a new key count.
        private void Rebuild(int count)
        {
            foreach (KeyVisual old in _keys)
            {
                Object.Destroy(old.Sphere);
                Object.Destroy(old.Tick.gameObject);
                for (int part = 0; part < 2; part++)
                {
                    Object.Destroy(old.Arm[part].gameObject);
                    Object.Destroy(old.Knob[part]);
                }
            }
            _keys.Clear();
            for (int i = 0; i < count; i++)
            {
                var v = new KeyVisual();
                v.Sphere = Marker(PrimitiveType.Sphere, "PathKey_" + i, 0.25f);

                v.Tick = new GameObject("PathDir_" + i).AddComponent<LineRenderer>();
                v.Tick.transform.SetParent(_root.transform, false);
                Configure(v.Tick, new Color(0.2f, 0.35f, 1f), 0.04f);
                v.Tick.positionCount = 2;

                // Curve handles: the bezier control points that bend the green line. Trickshot.
                for (int part = 0; part < 2; part++)
                {
                    v.Arm[part] = new GameObject("PathHandle_" + i + "_" + (part + 1)).AddComponent<LineRenderer>();
                    v.Arm[part].transform.SetParent(_root.transform, false);
                    Configure(v.Arm[part], new Color(1f, 0.6f, 0.1f), 0.03f);
                    v.Arm[part].positionCount = 2;
                    v.Knob[part] = Marker(PrimitiveType.Cube, "PathHandleKnob_" + i + "_" + (part + 1), 0.14f);
                }
                _keys.Add(v);
            }
        }

        // Moves one key's objects to match the path. The first key has no incoming curve and the last has no outgoing one.
        // GG.
        private static void Place(KeyVisual v, CameraPath path, int i)
        {
            PathKeyframe key = path.Keys[i];
            v.Sphere.transform.position = key.Position;
            v.Tick.SetPosition(0, key.Position);
            v.Tick.SetPosition(1, key.Position + key.Rotation * Vector3.forward * 0.6f);
            for (int part = 0; part < 2; part++)
            {
                bool used = part == 0 ? i < path.Keys.Count - 1 : i > 0;
                v.Arm[part].gameObject.SetActive(used);
                v.Knob[part].SetActive(used);
                if (!used)
                {
                    continue;
                }
                Vector3 handle = key.Position + (part == 0 ? path.OutHandle(i) : path.InHandle(i));
                v.Arm[part].SetPosition(0, key.Position);
                v.Arm[part].SetPosition(1, handle);
                v.Knob[part].transform.position = handle;
            }
        }

        // A primitive with its collider removed so it can't block raycasts or the camera.
        private GameObject Marker(PrimitiveType type, string name, float size)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            Object.Destroy(go.GetComponent<Collider>());
            go.name = name;
            go.transform.SetParent(_root.transform, false);
            go.transform.localScale = Vector3.one * size;
            Renderer r = go.GetComponent<Renderer>();
            r.sharedMaterial = _material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }

        public void Destroy()
        {
            if (_root != null)
            {
                Object.Destroy(_root);
            }
            if (_material != null)
            {
                Object.Destroy(_material);
            }
            _root = null;
            _material = null;
            _keys.Clear();
            _builtVersion = -1;
        }

        private void EnsureRoot()
        {
            if (_root != null)
            {
                return;
            }
            _root = new GameObject("Trailer_PathVisuals");
            // A new root means any old marker objects are gone, so forget them. GG.
            _keys.Clear();
            // Pick the first shader that exists, since Sprites/Default may be stripped (nerfed) from the
            // build.
            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Hidden/Internal-Colored") ?? Shader.Find("UI/Default");
            _material = new Material(shader);
            _curve = _root.AddComponent<LineRenderer>();
            Configure(_curve, new Color(0.1f, 1f, 0.1f), 0.06f);
        }

        private void Configure(LineRenderer line, Color color, float width)
        {
            line.sharedMaterial = _material;
            line.startColor = color;
            line.endColor = color;
            line.startWidth = width;
            line.endWidth = width;
            line.useWorldSpace = true;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
        }
    }
}
