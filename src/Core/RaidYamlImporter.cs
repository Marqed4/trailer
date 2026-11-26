using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using Trailer.Actors;
using Trailer.Animation;
using Trailer.Camera;
using Trailer.Rendering;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Imports a raid YAML snapshot made by RaidYamlExporter, with path and size checks on the file contents. No
// free entry.

namespace Trailer.Core
{
    // Loads a raid YAML snapshot back into the session; each section is applied separately and whiffs become warnings.
    internal static class RaidYamlImporter
    {
        // Size caps so a huge or hostile yaml cannot eat memory. Nerfed.
        private const long MaxSnapshotBytes = 64L * 1024L * 1024L;
        private const int MaxOverlayBytes = 16 * 1024 * 1024;
        private const int MaxOverlayTotalBytes = 48 * 1024 * 1024;
        private const int MaxWarnings = 24;

        private sealed class OverlayToLoad
        {
            public JObject Data;
            public string Path;
            public byte[] Bytes;
            public Sticker Sticker;
            public bool IsFrame;
        }

        public static string[] ListSnapshots()
        {
            string directory = RaidYamlExporter.OutputDirectory;
            if (!Directory.Exists(directory))
            {
                return Array.Empty<string>();
            }
            try
            {
                return Directory.GetFiles(directory, "*.yaml", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .Select(Path.GetFileName)
                    .ToArray();
            }
            catch (Exception ex)
            {
                PhotoLog.Warn("Raid YAML snapshots could not be listed: " + ex.Message);
                return Array.Empty<string>();
            }
        }

        // Returns a message for the UI. Each section goes through TryImport so one cooked part does not stop the
        // rest.
        public static string Import(TrailerController controller, string fileName)
        {
            if (controller == null || controller.State != TrailerState.Active)
            {
                return "Open Trailer in a raid before loading a raid YAML.";
            }
            if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName
                || !string.Equals(Path.GetExtension(fileName), ".yaml", StringComparison.OrdinalIgnoreCase))
            {
                return "Select a YAML snapshot from the Raid YAML folder.";
            }

            string filePath = Path.Combine(RaidYamlExporter.OutputDirectory, fileName);
            try
            {
                var info = new FileInfo(filePath);
                if (!info.Exists)
                {
                    return "That raid YAML file no longer exists.";
                }
                if (info.Length <= 0 || info.Length > MaxSnapshotBytes)
                {
                    return $"The raid YAML file must be 1 byte to {MaxSnapshotBytes / (1024 * 1024)} MB.";
                }

                JObject snapshot = YamlContentExporter.FromYaml(File.ReadAllText(filePath));
                int schemaVersion = snapshot.Value<int?>("schemaVersion") ?? 0;
                if (schemaVersion != 1)
                {
                    return $"Can't load raid YAML version {schemaVersion}.";
                }

                JObject savedContent = snapshot["savedContent"] as JObject;
                JObject settings = snapshot["settings"] as JObject;
                JObject session = snapshot["trailerSession"] as JObject;
                string savedMap = snapshot["map"]?["id"]?.Value<string>();
                // Camera position, paths and timeline keys are only restored when the snapshot is from the current map.
                // Map diff.
                bool sameMap = !string.IsNullOrEmpty(savedMap)
                    && string.Equals(savedMap, GameContext.LocationId, StringComparison.OrdinalIgnoreCase);
                var warnings = new List<string>();

                int savedFiles = ImportSavedContent(savedContent, warnings);
                int settingsApplied = TryImport("settings", () => ApplySettings(settings, warnings), 0, warnings);
                int pathsLoaded = 0;
                int charactersLoaded = 0;
                int overlayItemsLoaded = 0;
                if (session != null)
                {
                    TryImport("scene", () => ApplyScene(controller, session["scene"] as JObject, warnings), warnings);
                    pathsLoaded = TryImport("camera paths", () => ApplyPaths(controller.Paths, session["paths"] as JArray, sameMap, warnings), 0, warnings);
                    charactersLoaded = TryImport("staged characters", () => ApplyCharacters(controller, session["characters"] as JArray, sameMap, warnings), 0, warnings);
                    TryImport("timeline", () => ApplyTimeline(controller.Timeline, session["timeline"] as JObject, controller.Actors, sameMap, warnings), warnings);
                    overlayItemsLoaded = TryImport("overlays", () => ApplyOverlays(controller.Overlays, session["overlays"] as JObject, warnings), 0, warnings);
                    TryImport("camera state", () => ApplyCamera(controller, session, sameMap, warnings), warnings);
                    JArray overlayInventory = snapshot["overlayAssets"] as JArray;
                    JObject overlayState = session["overlays"] as JObject;
                    int activeOverlayAssets = (overlayState?["frame"] is JObject ? 1 : 0)
                                              + ((overlayState?["stickers"] as JArray)?.OfType<JObject>().Count(item => item["asset"] is JObject) ?? 0);
                    if (overlayInventory != null && overlayInventory.Count > activeOverlayAssets)
                    {
                        AddWarning(warnings, "Only images used by the frame and stickers are included. Copy other overlay library images yourself.");
                    }
                    AddWarning(warnings, "Applied the saved Trailer scene and environment settings. PMC inventory and the raid freeze weren't changed.");
                    if (!sameMap)
                    {
                        AddWarning(warnings, $"Skipped camera positions and paths from another map (snapshot: {savedMap ?? "unknown"}, current: {GameContext.LocationId ?? "unknown"}).");
                    }
                }
                else
                {
                    AddWarning(warnings, "This snapshot has no Trailer session data.");
                }

                ContentPacks.InvalidateAll();
                return $"Loaded '{Path.GetFileNameWithoutExtension(fileName)}': {settingsApplied} settings, {savedFiles} saved files, {pathsLoaded} paths, {charactersLoaded} characters, {overlayItemsLoaded} overlays."
                       + FormatWarnings(warnings);
            }
            catch (Exception ex)
            {
                PhotoLog.Error($"Raid YAML import failed for '{fileName}': {ex}");
                return "Raid YAML import failed: " + ex.Message;
            }
        }

        // Writes the saved json files back into the data folder. Loot returned.
        private static int ImportSavedContent(JObject savedContent, List<string> warnings)
        {
            if (savedContent == null)
            {
                return 0;
            }

            int imported = 0;
            foreach (JProperty entry in savedContent.Properties())
            {
                try
                {
                    if (entry.Value is JObject error && error["readError"] != null)
                    {
                        AddWarning(warnings, $"Skipped unreadable saved file '{entry.Name}'.");
                        continue;
                    }
                    string destination = ResolveDataFile(entry.Name, ".json");
                    string json = entry.Value.ToString(Formatting.Indented);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    File.WriteAllText(destination, json, new UTF8Encoding(false));
                    imported++;
                }
                catch (Exception ex)
                {
                    AddWarning(warnings, $"Could not import saved file '{entry.Name}': {ex.Message}");
                }
            }
            return imported;
        }

        // Anti-cheese: rejects absolute paths, '..' segments and excluded folders, and checks the result stays inside
        // the data root.
        private static string ResolveDataFile(string relativePath, string requiredExtension)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            {
                throw new InvalidDataException("A saved file path is empty or is a full path.");
            }

            string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string[] segments = normalized.Split(Path.DirectorySeparatorChar);
            if (segments.Any(segment => segment.Length == 0 || segment == "." || segment == "..")
                || !string.Equals(Path.GetExtension(normalized), requiredExtension, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("A saved file path is invalid.");
            }
            string topFolder = segments[0];
            if (new[] { "Exports", "Screenshots", "Videos" }.Any(folder => string.Equals(folder, topFolder, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException("Files in the export, screenshot and video folders can't be imported.");
            }

            string root = Path.GetFullPath(TrailerPlugin.DataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(root, normalized));
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("A saved file path leaves the Trailer data folder.");
            }
            return fullPath;
        }

        // Matches entries by section and key, and rolls back a value if it does not round-trip. Get diffed.
        private static int ApplySettings(JObject settings, List<string> warnings)
        {
            if (settings == null)
            {
                AddWarning(warnings, "The snapshot has no settings section.");
                return 0;
            }

            var entries = new Dictionary<string, ConfigEntryBase>(StringComparer.OrdinalIgnoreCase);
            foreach (FieldInfo field in typeof(TrailerConfig).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!typeof(ConfigEntryBase).IsAssignableFrom(field.FieldType))
                {
                    continue;
                }
                ConfigEntryBase entry = field.GetValue(null) as ConfigEntryBase;
                if (entry != null)
                {
                    entries[entry.Definition.Section + "\n" + entry.Definition.Key] = entry;
                }
            }

            int applied = 0;
            foreach (JProperty section in settings.Properties())
            {
                if (!(section.Value is JObject values))
                {
                    AddWarning(warnings, $"Skipped invalid settings section '{section.Name}'.");
                    continue;
                }
                foreach (JProperty value in values.Properties())
                {
                    if (!entries.TryGetValue(section.Name + "\n" + value.Name, out ConfigEntryBase entry)
                        || value.Value.Type != JTokenType.String)
                    {
                        AddWarning(warnings, $"Skipped unsupported setting '{section.Name}/{value.Name}'.");
                        continue;
                    }

                    string previous = entry.GetSerializedValue();
                    string serialized = value.Value.Value<string>();
                    try
                    {
                        entry.SetSerializedValue(serialized);
                        if (!string.Equals(entry.GetSerializedValue(), serialized, StringComparison.OrdinalIgnoreCase))
                        {
                            entry.SetSerializedValue(previous);
                            AddWarning(warnings, $"Setting '{section.Name}/{value.Name}' could not be applied.");
                            continue;
                        }
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        entry.SetSerializedValue(previous);
                        AddWarning(warnings, $"Setting '{section.Name}/{value.Name}' could not be applied: {ex.Message}");
                    }
                }
            }
            return applied;
        }

        private static void ApplyScene(TrailerController controller, JObject token, List<string> warnings)
        {
            if (token == null)
            {
                AddWarning(warnings, "The snapshot has no scene settings.");
                return;
            }

            ScenePresetFile scene = token.ToObject<ScenePresetFile>();
            if (scene == null)
            {
                AddWarning(warnings, "Scene settings could not be read.");
                return;
            }

            scene.Effects = scene.Effects ?? new Dictionary<string, float>();
            scene.Texts = scene.Texts ?? new List<DecorText>();
            controller.TimeOfDay.Revert();
            controller.Weather.Revert();
            controller.Lights.RemoveAll();
            string applied = ScenePresets.Apply(controller, scene, applyCamera: false, applyLights: true);
            if (!string.IsNullOrEmpty(applied))
            {
                AddWarning(warnings, "Scene: " + applied + ".");
            }
        }

        // Swaps out all existing paths, keeping the one that was marked active.
        private static int ApplyPaths(PathSet paths, JArray snapshots, bool sameMap, List<string> warnings)
        {
            if (snapshots == null)
            {
                AddWarning(warnings, "The snapshot has no camera paths.");
                return 0;
            }
            if (!sameMap)
            {
                AddWarning(warnings, "Kept your camera paths because the snapshot is from another map.");
                return 0;
            }

            List<JObject> source = snapshots.Children<JObject>().ToList();
            if (source.Count > 64)
            {
                throw new InvalidDataException("The snapshot has more than 64 camera paths.");
            }
            foreach (JObject item in source)
            {
                PathStorage.RestoreSnapshot(new CameraPath(), item);
            }

            paths.StopAll();
            paths.Select(0);
            while (paths.Paths.Count > 1)
            {
                paths.RemoveActive();
            }
            paths.Active.Clear();

            int active = 0;
            for (int i = 0; i < source.Count; i++)
            {
                CameraPath path = i == 0 ? paths.Active : paths.Add();
                PathStorage.RestoreSnapshot(path, source[i]);
                if (source[i].Value<bool?>("active") == true)
                {
                    active = i;
                }
            }
            paths.Select(active);
            return source.Count;
        }

        // Stops playback first, then relinks actor tracks to the characters that were just spawned. Regroup.
        private static void ApplyTimeline(SceneTimeline timeline, JObject snapshot, ActorManager actors, bool sameMap, List<string> warnings)
        {
            if (timeline == null || snapshot == null)
            {
                AddWarning(warnings, "The snapshot has no animation timeline.");
                return;
            }

            List<CameraKey> cameraKeys = snapshot["cameraKeys"]?.ToObject<List<CameraKey>>() ?? new List<CameraKey>();
            List<ActorTrack> tracks = snapshot["actorTracks"]?.ToObject<List<ActorTrack>>() ?? new List<ActorTrack>();
            timeline.Playing = false;
            timeline.Time = 0f;
            timeline.Duration = Mathf.Max(0.5f, snapshot.Value<float?>("duration") ?? timeline.Duration);
            timeline.Loop = snapshot.Value<bool?>("loop") ?? false;
            timeline.CameraEnabled = snapshot.Value<bool?>("cameraEnabled") ?? true;
            timeline.Fps = Mathf.Clamp(snapshot.Value<int?>("fps") ?? 30, 1, 240);
            if (sameMap)
            {
                timeline.CameraKeys.Clear();
                timeline.CameraKeys.AddRange(cameraKeys);
            }
            else if (cameraKeys.Count > 0)
            {
                AddWarning(warnings, "Timeline camera keys were skipped because the snapshot is from another map.");
            }
            timeline.Tracks.Clear();
            timeline.Tracks.AddRange(tracks);
            timeline.Relink(actors.Actors);
            int missing = timeline.Tracks.Count(track => track.Actor == null);
            if (missing > 0)
            {
                AddWarning(warnings, $"{missing} timeline character track(s) did not match any imported character.");
            }
        }

        // Needs a camera to place characters relative to; spawn position is only reused on the same map. Map
        // knowledge matters.
        private static int ApplyCharacters(TrailerController controller, JArray snapshots, bool sameMap, List<string> warnings)
        {
            if (snapshots == null)
            {
                AddWarning(warnings, "The snapshot has no staged characters.");
                return 0;
            }

            Transform camera = controller.Camera.Camera != null ? controller.Camera.Camera.transform : null;
            if (camera == null)
            {
                AddWarning(warnings, "Staged characters could not be placed because the camera is unavailable.");
                return 0;
            }

            controller.Actors.RemoveAll();
            int loaded = 0;
            int layer = controller.Player != null ? ActorManager.LayerOf(controller.Player) : 0;
            foreach (JObject item in snapshots.Children<JObject>())
            {
                JObject appearance = item["appearanceAndPose"] as JObject;
                if (appearance == null)
                {
                    AddWarning(warnings, $"Character '{item.Value<string>("name") ?? "unknown"}' has no saved appearance.");
                    continue;
                }

                SavedActor saved = appearance.ToObject<SavedActor>();
                if (saved == null || string.IsNullOrWhiteSpace(saved.DescriptorJson))
                {
                    AddWarning(warnings, $"Character '{item.Value<string>("name") ?? "unknown"}' has an invalid appearance.");
                    continue;
                }

                PhotoActor actor = controller.Actors.AddSaved(saved, camera, layer, controller.Restores, out string error);
                if (actor == null)
                {
                    AddWarning(warnings, $"Character '{saved.Name ?? "unknown"}' could not be loaded: {error ?? "actor limit reached"}.");
                    continue;
                }

                if (sameMap)
                {
                    float[] position = item["spawnPosition"]?.ToObject<float[]>();
                    float[] rotation = item["spawnRotation"]?.ToObject<float[]>();
                    if (position != null && position.Length >= 3)
                    {
                        actor.SpawnPosition = new Vector3(position[0], position[1], position[2]);
                    }
                    if (rotation != null && rotation.Length >= 4)
                    {
                        actor.SpawnRotation = new Quaternion(rotation[0], rotation[1], rotation[2], rotation[3]).normalized;
                    }
                    float[] offsets = item["offsets"]?.ToObject<float[]>();
                    if (offsets != null && offsets.Length >= 3)
                    {
                        actor.OffsetRight = offsets[0];
                        actor.OffsetForward = offsets[1];
                        actor.OffsetUp = offsets[2];
                    }
                    actor.Yaw = item.Value<float?>("yaw") ?? actor.Yaw;
                }
                actor.Visible = item.Value<bool?>("visible") ?? true;
                actor.ApplyTransform();
                loaded++;
            }
            return loaded;
        }

        // Writes embedded images to disk first (priority target), then refreshes the library and links frame and
        // stickers to the assets.
        private static int ApplyOverlays(OverlayController overlays, JObject snapshot, List<string> warnings)
        {
            if (snapshot == null)
            {
                AddWarning(warnings, "The snapshot has no overlay settings.");
                return 0;
            }

            var assets = new List<OverlayToLoad>();
            int totalBytes = 0;
            AddOverlayAsset(snapshot["frame"] as JObject, true, null, ref totalBytes, assets, warnings);
            JArray stickers = snapshot["stickers"] as JArray;
            if (stickers != null)
            {
                foreach (JObject item in stickers.Children<JObject>())
                {
                    JObject asset = item["asset"] as JObject;
                    var sticker = new Sticker
                    {
                        Position = ReadVector2(item["position"], new Vector2(0.5f, 0.5f)),
                        Scale = Mathf.Clamp(item.Value<float?>("scale") ?? 0.2f, 0.01f, 2f),
                        Rotation = item.Value<float?>("rotation") ?? 0f,
                        Opacity = Mathf.Clamp01(item.Value<float?>("opacity") ?? 1f)
                    };
                    AddOverlayAsset(asset, false, sticker, ref totalBytes, assets, warnings);
                }
            }

            foreach (OverlayToLoad asset in assets)
            {
                if (asset.Bytes == null)
                {
                    continue;
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(asset.Path));
                    File.WriteAllBytes(asset.Path, asset.Bytes);
                }
                catch (Exception ex)
                {
                    asset.Path = null;
                    AddWarning(warnings, "An overlay image could not be saved: " + ex.Message);
                }
            }

            OverlayLibrary.Refresh();
            overlays.Clear();
            overlays.FrameOpacity = Mathf.Clamp01(snapshot.Value<float?>("frameOpacity") ?? 1f);
            int loaded = 0;
            foreach (OverlayToLoad asset in assets)
            {
                OverlayAsset resolved = FindOverlay(asset);
                if (resolved == null)
                {
                    AddWarning(warnings, "An overlay image could not be found after import.");
                    continue;
                }
                if (asset.IsFrame)
                {
                    overlays.Frame = resolved;
                }
                else
                {
                    asset.Sticker.Asset = resolved;
                    overlays.Stickers.Add(asset.Sticker);
                }
                loaded++;
            }
            overlays.Selected = overlays.Stickers.Count - 1;
            return loaded;
        }

        // Checks the base64 size, decodes it and sniffs the real image type instead of trusting the file name.
        // No fakers.
        private static void AddOverlayAsset(JObject token, bool isFrame, Sticker sticker, ref int totalBytes, List<OverlayToLoad> assets, List<string> warnings)
        {
            if (token == null)
            {
                return;
            }
            if (token["readError"] != null)
            {
                AddWarning(warnings, $"Overlay '{token.Value<string>("name") ?? "unknown"}' was not saved in the snapshot.");
                return;
            }

            string sourcePath = token.Value<string>("path");
            string name = token.Value<string>("name") ?? Path.GetFileNameWithoutExtension(sourcePath ?? "overlay");
            string category = token.Value<string>("category") ?? "General";
            string destination = SafeOverlayPath(sourcePath, category, name);
            byte[] bytes = null;
            string encoded = token.Value<string>("imageBase64");
            if (!string.IsNullOrEmpty(encoded))
            {
                if (encoded.Length > ((MaxOverlayBytes + 2) / 3) * 4)
                {
                    AddWarning(warnings, $"Overlay '{name}' is over the import size limit.");
                    return;
                }
                try
                {
                    bytes = Convert.FromBase64String(encoded);
                    if (bytes.Length == 0 || bytes.Length > MaxOverlayBytes || totalBytes + bytes.Length > MaxOverlayTotalBytes)
                    {
                        AddWarning(warnings, $"Overlay '{name}' is over the import size limit.");
                        return;
                    }
                    string imageExtension = DetectImageExtension(bytes);
                    if (imageExtension == null)
                    {
                        AddWarning(warnings, $"Overlay '{name}' is not a PNG or JPEG image.");
                        return;
                    }
                    if (!string.Equals(Path.GetExtension(destination), imageExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        destination = Path.ChangeExtension(destination, imageExtension);
                    }
                    totalBytes += bytes.Length;
                }
                catch (FormatException)
                {
                    AddWarning(warnings, $"Overlay '{name}' has invalid image data.");
                    return;
                }
            }
            else if (destination == null || !File.Exists(destination))
            {
                destination = null;
            }

            assets.Add(new OverlayToLoad
            {
                Data = token,
                Path = destination,
                Bytes = bytes,
                Sticker = sticker,
                IsFrame = isFrame
            });
        }

        // Reuses the original path only if it is inside the overlay folder (stay in bounds), otherwise saves under
        // Imported/<category>.
        private static string SafeOverlayPath(string sourcePath, string category, string name)
        {
            string overlayRoot = Path.GetFullPath(OverlayLibrary.Directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                + Path.DirectorySeparatorChar;
            if (!string.IsNullOrWhiteSpace(sourcePath) && !Path.IsPathRooted(sourcePath))
            {
                try
                {
                    string candidate = ResolveDataFilePath(sourcePath);
                    if (candidate.StartsWith(overlayRoot, StringComparison.OrdinalIgnoreCase)
                        && new[] { ".png", ".jpg", ".jpeg" }.Contains(Path.GetExtension(candidate), StringComparer.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
                catch (Exception ex)
                {
                    PhotoLog.Warn("Raid YAML overlay path could not be resolved safely: " + ex.Message);
                }
            }

            string extension = Path.GetExtension(sourcePath ?? "").ToLowerInvariant();
            if (extension != ".jpg" && extension != ".jpeg" && extension != ".png")
            {
                extension = ".png";
            }
            string categoryPath = string.Join(Path.DirectorySeparatorChar.ToString(),
                (category ?? "General").Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).Select(SafeFileSegment));
            string directory = Path.Combine(OverlayLibrary.Directory, "Imported", categoryPath);
            return Path.Combine(directory, SafeFileSegment(name) + extension);
        }

        private static string ResolveDataFilePath(string relativePath)
        {
            if (Path.IsPathRooted(relativePath))
            {
                throw new InvalidDataException("Overlay paths can't be full paths.");
            }
            string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string[] segments = normalized.Split(Path.DirectorySeparatorChar);
            if (segments.Any(segment => segment.Length == 0 || segment == "." || segment == ".."))
            {
                throw new InvalidDataException("Overlay path is invalid.");
            }
            string root = Path.GetFullPath(TrailerPlugin.DataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(root, normalized));
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Overlay path leaves the Trailer data folder.");
            }
            return fullPath;
        }

        private static string SafeFileSegment(string value)
        {
            string clean = new string((value ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c) && c != '/' && c != '\\').ToArray()).Trim();
            if (string.IsNullOrEmpty(clean) || clean == "." || clean == "..")
            {
                clean = "Imported";
            }
            return clean.Length > 60 ? clean.Substring(0, 60) : clean;
        }

        // Peeks at the PNG or JPEG magic bytes.
        private static string DetectImageExtension(byte[] bytes)
        {
            if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
                && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            {
                return ".png";
            }
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            {
                return ".jpg";
            }
            return null;
        }

        private static OverlayAsset FindOverlay(OverlayToLoad item)
        {
            if (item.Path != null)
            {
                string full = Path.GetFullPath(item.Path);
                OverlayAsset pathMatch = OverlayLibrary.Assets.FirstOrDefault(asset =>
                    string.Equals(Path.GetFullPath(asset.Path), full, StringComparison.OrdinalIgnoreCase));
                if (pathMatch != null)
                {
                    return pathMatch;
                }
            }

            string category = item.Data.Value<string>("category");
            string name = item.Data.Value<string>("name");
            return OverlayLibrary.Assets.FirstOrDefault(asset =>
                string.Equals(asset.Category, category, StringComparison.OrdinalIgnoreCase)
                && string.Equals(asset.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        private static void ApplyCamera(TrailerController controller, JObject session, bool sameMap, List<string> warnings)
        {
            string modeName = session.Value<string>("cameraMode");
            if (Enum.TryParse(modeName, true, out CameraMode mode))
            {
                controller.Camera.Mode = mode;
            }

            if (session["cameraHasMouse"]?.Type == JTokenType.Boolean)
            {
                controller.CameraHasMouse = session.Value<bool>("cameraHasMouse");
            }

            JObject pose = session["cameraPose"] as JObject;
            if (pose == null)
            {
                return;
            }
            if (!sameMap)
            {
                AddWarning(warnings, "Camera position was skipped because the snapshot is from another map.");
                return;
            }

            float[] position = pose["position"]?.ToObject<float[]>();
            if (position == null || position.Length < 3)
            {
                AddWarning(warnings, "The snapshot camera position is invalid.");
                return;
            }
            controller.Camera.SetPose(new CameraPose
            {
                Position = new Vector3(position[0], position[1], position[2]),
                Yaw = pose.Value<float?>("yaw") ?? 0f,
                Pitch = pose.Value<float?>("pitch") ?? 0f,
                Roll = pose.Value<float?>("roll") ?? 0f,
                Fov = pose.Value<float?>("fov") ?? 60f
            });
        }

        private static Vector2 ReadVector2(JToken token, Vector2 fallback)
        {
            float[] values = token?.ToObject<float[]>();
            return values != null && values.Length >= 2 ? new Vector2(values[0], values[1]) : fallback;
        }

        // Capped so the result message stays readable. No chat walls.
        private static void AddWarning(List<string> warnings, string warning)
        {
            if (warnings.Count < MaxWarnings - 1)
            {
                warnings.Add(warning);
            }
            else if (warnings.Count == MaxWarnings - 1)
            {
                warnings.Add("More warnings not shown.");
            }
        }

        // Runs one import step and turns a whiff (exception) into a warning.
        private static void TryImport(string section, Action import, List<string> warnings)
        {
            try
            {
                import();
            }
            catch (Exception ex)
            {
                PhotoLog.Error($"Raid YAML {section} import failed: {ex}");
                AddWarning(warnings, $"{section} import failed: {ex.Message}");
            }
        }

        private static T TryImport<T>(string section, Func<T> import, T fallback, List<string> warnings)
        {
            try
            {
                return import();
            }
            catch (Exception ex)
            {
                PhotoLog.Error($"Raid YAML {section} import failed: {ex}");
                AddWarning(warnings, $"{section} import failed: {ex.Message}");
                return fallback;
            }
        }

        private static string FormatWarnings(List<string> warnings)
        {
            if (warnings.Count == 0)
            {
                return "";
            }
            string details = string.Join(" ", warnings);
            return $" Warnings ({warnings.Count}): {details}";
        }
    }
}
