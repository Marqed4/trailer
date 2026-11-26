using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Trailer.Core;
using UnityEngine;

// Cue model for scripted bot fights (timed orders per bot) plus JSON save and load of those scripts.
namespace Trailer.Spawning
{
    internal enum FightAction
    {
        MoveTo,
        SprintTo,
        Hold,
        Engage,
        CeaseFire,
        Crouch,
        Stand
    }

    /// <summary>One timed order for one spawned bot.</summary>
    internal sealed class FightCue
    {
        public float Time;
        /// <summary>Bot label such as "Scav#2" (nth spawned bot with that name).</summary>
        public string Bot;
        public FightAction Action;
        /// <summary>World point to move to for MoveTo/SprintTo.</summary>
        public float[] Point;
        /// <summary>Engage target: empty = your PMC, else another bot label.</summary>
        public string Target;

        [JsonIgnore]
        public Vector3 Position => Point != null && Point.Length >= 3 ? new Vector3(Point[0], Point[1], Point[2]) : Vector3.zero;

        public static string Describe(FightAction a)
        {
            switch (a)
            {
                case FightAction.MoveTo: return "Walk To Point";
                case FightAction.SprintTo: return "Sprint To Point";
                case FightAction.Hold: return "Hold Position";
                case FightAction.Engage: return "Engage Target";
                case FightAction.CeaseFire: return "Hold Fire";
                case FightAction.Crouch: return "Crouch";
                default: return "Stand Up";
            }
        }

        public bool NeedsPoint => Action == FightAction.MoveTo || Action == FightAction.SprintTo;
    }

    /// <summary>A scripted fight: timed orders for spawned bots, saved as JSON under &lt;SPT&gt;/Trailer/Fights.</summary>
    internal sealed class FightScript
    {
        private sealed class FightFile
        {
            public string Format = "Trailer.Fight";
            public int Version = 1;
            public string Map;
            public float Duration;
            public List<FightCue> Cues = new List<FightCue>();
        }

        public static string Directory => Path.Combine(TrailerPlugin.DataRoot, "Fights");

        public static readonly string[] ActionNames = Enum.GetValues(typeof(FightAction)).Cast<FightAction>().Select(FightCue.Describe).ToArray();

        public List<FightCue> Cues { get; } = new List<FightCue>();
        public string Map { get; set; }
        public float Duration => Cues.Count == 0 ? 0f : Cues.Max(c => c.Time);

        public void Add(FightCue cue)
        {
            Cues.Add(cue);
            Sort();
        }

        public void Sort()
        {
            List<FightCue> sorted = Cues.OrderBy(c => c.Time).ToList();
            Cues.Clear();
            Cues.AddRange(sorted);
        }

        // Lists saved scripts through ContentPacks so pack files show up too.
        public static string[] List()
        {
            return System.IO.Directory.Exists(Directory) ? ContentPacks.List(Directory) : Array.Empty<string>();
        }

        public string Save(string name)
        {
            name = string.IsNullOrWhiteSpace(name) ? "fight1" : name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            var file = new FightFile { Map = GameContext.LocationId, Duration = Duration, Cues = Cues.ToList() };
            string full = ContentPacks.SaveFile(Directory, null, name);
            File.WriteAllText(full, JsonConvert.SerializeObject(file, Formatting.Indented, new Newtonsoft.Json.Converters.StringEnumConverter()));
            ContentPacks.Invalidate(Directory);
            return full;
        }

        /// <summary>Returns null on success, otherwise a message for the user.</summary>
        public string Load(string key)
        {
            try
            {
                FightFile file = JsonConvert.DeserializeObject<FightFile>(File.ReadAllText(ContentPacks.FileOf(Directory, key)), new Newtonsoft.Json.Converters.StringEnumConverter());
                if (file == null || file.Format != "Trailer.Fight" || file.Cues == null)
                {
                    return "not a Trailer fight script";
                }
                Cues.Clear();
                // Drop cues that would break playback: no bot label, negative time or a move without a point.
                Cues.AddRange(file.Cues.Where(c => c != null && !string.IsNullOrEmpty(c.Bot) && c.Time >= 0f && (!c.NeedsPoint || (c.Point != null && c.Point.Length >= 3))));
                Sort();
                Map = file.Map;
                PhotoLog.Info($"Loaded fight script '{key}' with {Cues.Count} cues.");
                return !string.IsNullOrEmpty(file.Map) && file.Map != GameContext.LocationId
                    ? $"loaded, but it was made on {file.Map} (current map {GameContext.LocationId}). Points may not match"
                    : null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }
}
