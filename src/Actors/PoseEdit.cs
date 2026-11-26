using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Trailer.Core;
using Trailer.Lighting;
using UnityEngine;

// Pose editing state with undo/redo (whiff insurance), plus the on-disk pose file format and library.
namespace Trailer.Actors
{
    // Settings for pinning one limb end to a point. Hold it.
    internal sealed class PinState
    {
        public PinMode Mode;
        public float[] Point;
        public float[] Offset = { 0f, 0f, 0f };
        public float Swivel;
        [JsonIgnore] public bool Repin;
    }

    // The whole kit the editor saves for a pose: bone edits, pins, full base pose and weapon offset.
    internal sealed class PoseState
    {
        public Dictionary<string, float[]> Rot = new Dictionary<string, float[]>();
        public Dictionary<string, float[]> Loc = new Dictionary<string, float[]>();
        public Dictionary<string, PinState> Pins = new Dictionary<string, PinState>();
        public Dictionary<string, float[]> FullPose;
        public float[] FullHips;
        public float[] WeaponPos;
        public float[] WeaponRot;
        public bool RestBase;
        public List<string> Selected = new List<string>();
        public string Active;
    }

    // Editable pose with clutch snapshot based undo and redo (state is stored as JSON strings).
    internal sealed class PoseEdit
    {
        private const int UndoLimit = 200;
        private readonly List<string> _undo = new List<string>();
        private readonly List<string> _redo = new List<string>();
        private float _lastCheckpoint = -10f;
        // Repeat edits from the same drag share one undo step; see Checkpoint.
        private object _lastGesture;

        public PoseState State { get; private set; } = new PoseState();

        public bool Enabled { get; set; } = true;


        public Quaternion Rot(string bone)
        {
            return State.Rot.TryGetValue(bone, out float[] q) && q.Length == 4 ? new Quaternion(q[0], q[1], q[2], q[3]) : Quaternion.identity;
        }

        public Vector3 Loc(string bone)
        {
            return State.Loc.TryGetValue(bone, out float[] v) && v.Length == 3 ? new Vector3(v[0], v[1], v[2]) : Vector3.zero;
        }

        // Tiny or invalid rotations get dropped so unedited bones stay out of the state.
        public void SetRot(string bone, Quaternion q)
        {
            q = PoseMath.Normalized(q);
            if (!PoseMath.Finite(q) || Quaternion.Angle(q, Quaternion.identity) < 1e-4f)
            {
                State.Rot.Remove(bone);
                return;
            }
            State.Rot[bone] = new[] { q.x, q.y, q.z, q.w };
        }

        // Offsets are clamped to 25 so a bad drag can't yeet a bone away.
        public void SetLoc(string bone, Vector3 v)
        {
            if (!PoseMath.Finite(v) || v.sqrMagnitude < 1e-12f)
            {
                State.Loc.Remove(bone);
                return;
            }
            v = Vector3.ClampMagnitude(v, 25f);
            State.Loc[bone] = new[] { v.x, v.y, v.z };
        }

        public bool IsEdited(string bone) => State.Rot.ContainsKey(bone) || State.Loc.ContainsKey(bone);

        // Restores a snapshot and pops it off undo so it doesn't count as its own step.
        public void Revert(string snapshot)
        {
            State = Deserialize(snapshot);
            if (_undo.Count > 0 && _undo[_undo.Count - 1] == snapshot)
            {
                _undo.RemoveAt(_undo.Count - 1);
            }
            _lastGesture = null;
        }

        public string Snapshot() => Serialize(State);

        // Skips the push if the same gesture checkpointed under half a second ago. No spam.
        public void Checkpoint(object gesture = null)
        {
            float now = Time.unscaledTime;
            if (gesture != null && Equals(gesture, _lastGesture) && now - _lastCheckpoint < 0.5f)
            {
                _lastCheckpoint = now;
                return;
            }
            _lastGesture = gesture;
            _lastCheckpoint = now;
            _undo.Add(Serialize(State));
            if (_undo.Count > UndoLimit)
            {
                _undo.RemoveAt(0);
            }
            _redo.Clear();
        }

        public void EndGesture() => _lastGesture = null;

        public bool Undo()
        {
            if (_undo.Count == 0)
            {
                return false;
            }
            _redo.Add(Serialize(State));
            State = Deserialize(_undo[_undo.Count - 1]);
            _undo.RemoveAt(_undo.Count - 1);
            _lastGesture = null;
            return true;
        }

        public bool Redo()
        {
            if (_redo.Count == 0)
            {
                return false;
            }
            _undo.Add(Serialize(State));
            State = Deserialize(_redo[_redo.Count - 1]);
            _redo.RemoveAt(_redo.Count - 1);
            _lastGesture = null;
            return true;
        }

        public Dictionary<string, float[]> BaseFull { get; private set; }

        public float[] BaseHips { get; private set; }

        // Base pose that edits get stacked on top of (from a stance or saved pose).
        public void SetBase(Dictionary<string, float[]> full, float[] hips)
        {
            BaseFull = full;
            BaseHips = hips;
        }

        // Wipes edits but keeps selection and the base pose.
        public void ResetAll()
        {
            var keep = new PoseState { Selected = State.Selected, Active = State.Active, FullPose = BaseFull, FullHips = BaseHips };
            State = keep;
        }

        public PinState Pin(PoseLimb limb, bool create)
        {
            string key = limb.ToString();
            if (!State.Pins.TryGetValue(key, out PinState pin) && create)
            {
                pin = new PinState();
                State.Pins[key] = pin;
            }
            return pin;
        }

        public void Restore(PoseState state) => State = state;

        public static string Serialize(PoseState s) => JsonConvert.SerializeObject(s);

        public static PoseState Deserialize(string json) => JsonConvert.DeserializeObject<PoseState>(json) ?? new PoseState();
    }

    // Saved pose file format; Format and Version let loaders gatekeep other JSON.
    internal sealed class PoseFile
    {
        public string Format = "Trailer.Pose";
        public int Version = 1;
        public string Name;
        public string Skeleton = "EFT";
        public string SavedAt;
        public Dictionary<string, float[]> Bones = new Dictionary<string, float[]>();
        public float[] Hips;
    }

    // Lists, saves, renames and deletes pose files on disk. Full kit.
    internal static class PoseLibrary
    {
        public static string Directory => Path.Combine(TrailerPlugin.DataRoot, "Poses");

        private static string[] _cache;

        // Cached listing; Refresh wipes it after any change.
        public static string[] List()
        {
            if (_cache != null)
            {
                return _cache;
            }
            try
            {
                _cache = System.IO.Directory.Exists(Directory)
                    ? ContentPacks.List(Directory).Where(k => !ContentPacks.IsPack(k) || IsPoseFile(ContentPacks.FileOf(Directory, k))).ToArray()
                    : Array.Empty<string>();
            }
            catch (Exception ex)
            {
                PhotoLog.WarnOnce("poselist", "Pose library could not be listed: " + ex.Message);
                _cache = Array.Empty<string>();
            }
            return _cache;
        }

        // Quick peek at the first 400 characters for the format tag, so other JSON in a pack is ignored.
        private static bool IsPoseFile(string path)
        {
            try
            {
                using (var reader = new StreamReader(path))
                {
                    var head = new char[400];
                    int read = reader.Read(head, 0, head.Length);
                    return new string(head, 0, read).Contains("\"Trailer.Pose\"");
                }
            }
            catch
            {
                return false;
            }
        }

        public static void Refresh()
        {
            _cache = null;
            ContentPacks.Invalidate(Directory);
        }

        public static string NextDefaultName()
        {
            string[] existing = List();
            for (int i = 1; i < 10000; i++)
            {
                string n = "Pose " + i.ToString("000");
                if (!existing.Contains(n, StringComparer.OrdinalIgnoreCase))
                {
                    return n;
                }
            }
            return "Pose";
        }

        // Only letters, digits, space, dash and underscore survive; falls back to the next default name.
        public static string Clean(string name)
        {
            name = new string((name ?? "").Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
            return name.Length == 0 ? NextDefaultName() : LightRigs.Sanitize(name);
        }

        public static void Save(PoseFile file)
        {
            file.SavedAt = DateTime.Now.ToString("o");
            string key = file.Name;
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(ContentPacks.FileOf(Directory, key)));
            file.Name = ContentPacks.NameOf(key);
            File.WriteAllText(ContentPacks.FileOf(Directory, key), JsonConvert.SerializeObject(file, Formatting.Indented));
            Refresh();
        }

        public static PoseFile Load(string name)
        {
            return JsonConvert.DeserializeObject<PoseFile>(File.ReadAllText(ContentPacks.FileOf(Directory, name)));
        }

        // Returns the new key, or null (L) if the source is missing or the target already exists.
        public static string Rename(string from, string to)
        {
            string pack = ContentPacks.PackOf(from);
            string toKey = pack == null ? to : pack + "/" + to;
            string src = ContentPacks.FileOf(Directory, from);
            string dst = ContentPacks.FileOf(Directory, toKey);
            if (!File.Exists(src) || File.Exists(dst))
            {
                return null;
            }
            PoseFile file = Load(from);
            if (file != null)
            {
                file.Name = to;
                File.WriteAllText(dst, JsonConvert.SerializeObject(file, Formatting.Indented));
                File.Delete(src);
            }
            Refresh();
            return toKey;
        }

        public static void Delete(string name)
        {
            File.Delete(ContentPacks.FileOf(Directory, name));
            Refresh();
        }
    }
}
