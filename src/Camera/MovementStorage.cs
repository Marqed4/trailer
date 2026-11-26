using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Trailer.Core;
using UnityEngine;

// Reads and writes recorded PMC movement routes as JSON files for PlayerMovementScript. Comms secured.
namespace Trailer.Camera
{
    /// <summary>Stashes recorded PMC movement routes as JSON under &lt;SPT&gt;/Trailer/Routes.</summary>
    internal static class MovementStorage
    {
        // On-disk shape of a route, samples are packed as float arrays to keep the file small. Version 1 samples
        // were [time, moveX, moveY, turnX, turnY]; version 2 adds [yaw, pitch, lean, pose, flags]. Patch notes.
        private sealed class RouteFile
        {
            public string Format = "Trailer.Route";
            public int Version = 2;
            public string Map;
            public float[] Start;
            public float[] Rotation;
            public bool LoopBack;
            public List<float[]> Samples = new List<float[]>();
        }

        public static string Directory => Path.Combine(TrailerPlugin.DataRoot, "Routes");

        public static string[] List()
        {
            return System.IO.Directory.Exists(Directory) ? ContentPacks.List(Directory) : Array.Empty<string>();
        }

        public static string Save(PlayerMovementScript script, string name)
        {
            if (script == null || script.SampleCount < 2)
            {
                throw new InvalidOperationException("There is no recorded route to save.");
            }
            var file = new RouteFile
            {
                Map = script.MapId,
                Start = new[] { script.StartPosition.x, script.StartPosition.y, script.StartPosition.z },
                Rotation = new[] { script.StartRotation.x, script.StartRotation.y, script.StartRotation.z, script.StartRotation.w },
                LoopBack = script.LoopBack,
                Samples = script.Samples.Select(s => new[] { s.Time, s.MoveX, s.MoveY, s.TurnX, s.TurnY, s.Yaw, s.Pitch, s.Lean, s.Pose, (float)s.Flags }).ToList()
            };
            // Yeet characters that aren't allowed in file names.
            name = string.IsNullOrWhiteSpace(name) ? "route1" : name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            string full = ContentPacks.SaveFile(Directory, null, name);
            File.WriteAllText(full, JsonConvert.SerializeObject(file, Formatting.Indented));
            ContentPacks.Invalidate(Directory);
            return full;
        }

        /// <summary>Returns null on success (gg), otherwise a message for the user.</summary>
        public static string Load(string key, PlayerMovementScript script)
        {
            try
            {
                RouteFile file = JsonConvert.DeserializeObject<RouteFile>(File.ReadAllText(ContentPacks.FileOf(Directory, key)));
                // Hard reject files that are the wrong format or missing the fields we index below.
                if (file == null || file.Format != "Trailer.Route" || file.Start == null || file.Start.Length < 3 || file.Rotation == null || file.Rotation.Length < 4 || file.Samples == null)
                {
                    return "not a Trailer route file";
                }
                IEnumerable<PlayerMovementScript.Sample> samples = file.Samples
                    .Where(s => s != null && s.Length >= 5)
                    .Select(s => s.Length >= 10
                        ? new PlayerMovementScript.Sample { Time = s[0], MoveX = s[1], MoveY = s[2], TurnX = s[3], TurnY = s[4], Yaw = s[5], Pitch = s[6], Lean = s[7], Pose = s[8], Flags = (int)s[9] }
                        : new PlayerMovementScript.Sample { Time = s[0], MoveX = s[1], MoveY = s[2], TurnX = s[3], TurnY = s[4], Pose = 1f });
                script.Load(
                    new Vector3(file.Start[0], file.Start[1], file.Start[2]),
                    new Quaternion(file.Rotation[0], file.Rotation[1], file.Rotation[2], file.Rotation[3]).normalized,
                    file.Map,
                    samples);
                script.LoopBack = file.LoopBack;
                if (script.SampleCount < 2)
                {
                    return "the route has no usable samples";
                }
                PhotoLog.Info($"Loaded PMC route '{key}' ({script.Duration:0.0}s, {script.SampleCount} samples).");
                // A map mismatch still loads but warns the user. GG.
                return !string.IsNullOrEmpty(file.Map) && file.Map != GameContext.LocationId
                    ? $"loaded, but it was recorded on {file.Map} (current map {GameContext.LocationId})"
                    : null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }
}
