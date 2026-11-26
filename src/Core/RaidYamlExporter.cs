using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BepInEx.Configuration;
using Trailer.Actors;
using Trailer.Animation;
using Trailer.Camera;
using Trailer.Lighting;
using Trailer.Rendering;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Auto raid snapshot: captures settings, saved content and session state into a YAML file.

namespace Trailer.Core
{
    // Writes a live YAML snapshot of the session during a raid so it can be clutched back later with the
    // importer.
    internal static class RaidYamlExporter
    {
        // Peek for changes once a second, and only write after the state has been quiet for the debounce time.
        private const float PollInterval = 1f;
        private const float DebounceSeconds = 0.8f;

        private static bool _active;
        private static string _mapId;
        private static string _mapName;
        private static string _raidId;
        // Session part of the last snapshot taken while Trailer was open, reused after it closes. Saved
        // intel.
        private static JObject _lastSession;
        private static string _outputPath;
        private static string _savedContentFingerprint;
        private static string _snapshotFingerprint;
        private static JObject _savedContent = new JObject();
        private static JObject _pendingSnapshot;
        // Caches base64 of overlay images, keyed by path, so unchanged files are not re-read every poll.
        // Efficient king.
        private static readonly System.Collections.Generic.Dictionary<string, OverlayImageCache> OverlayImages =
            new System.Collections.Generic.Dictionary<string, OverlayImageCache>(StringComparer.OrdinalIgnoreCase);
        private static string[] _warnings = Array.Empty<string>();
        private static float _lastPollAt = -10f;
        private static float _pendingSince;
        private static float _nextRetryAt;

        private sealed class OverlayImageCache
        {
            public long Length;
            public long ModifiedTicks;
            public string Base64;
        }

        public static string OutputDirectory => Path.Combine(YamlContentExporter.OutputDirectory, "Raids");

        // File name of this session's automatic snapshot, or null when auto export is off. No export, no
        // name.
        public static string CurrentFile => _active && _outputPath != null ? Path.GetFileName(_outputPath) : null;

        // Writes a one-off snapshot of the current state, named "Saved_<local date and time>_<map>[_<label>].yaml".
        // The automatic export never overwrites it, it's safe. Returns the file name.
        public static string SaveCopy(TrailerController controller, string label)
        {
            if (!_active)
            {
                _mapId = GameContext.LocationId ?? "unknown";
                _mapName = GameContext.MapDisplayName ?? _mapId;
            }
            RefreshSavedContent(force: true);
            JObject state = CaptureState(controller);
            state["savedContent"] = (JObject)_savedContent.DeepClone();
            state["exportWarnings"] = new JArray(_warnings);
            state["capturedAtUtc"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            string name = "Saved_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture)
                          + "_" + SafeName(_mapId)
                          + (string.IsNullOrWhiteSpace(label) ? "" : "_" + SafeName(label.Trim()))
                          + ".yaml";
            Directory.CreateDirectory(OutputDirectory);
            File.WriteAllText(Path.Combine(OutputDirectory, name), YamlContentExporter.ToYaml(state.ToString(Formatting.None)), new UTF8Encoding(false));
            PhotoLog.Info("Saved raid snapshot " + name);
            return name;
        }

        // Renames a snapshot in the Raids folder. The live auto-export file is locked in: it can't be renamed while it is
        // still being written. Returns the new file name.
        public static string Rename(string fileName, string newName)
        {
            if (string.IsNullOrWhiteSpace(newName))
            {
                throw new InvalidOperationException("Type a new name first.");
            }
            if (string.Equals(fileName, CurrentFile, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Can't rename the live file. Use SAVE to keep a named copy.");
            }
            string trimmed = newName.Trim();
            if (trimmed.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 5);
            }
            string target = SafeName(trimmed) + ".yaml";
            string from = Path.Combine(OutputDirectory, Path.GetFileName(fileName));
            string to = Path.Combine(OutputDirectory, target);
            if (File.Exists(to))
            {
                throw new InvalidOperationException(target + " already exists.");
            }
            File.Move(from, to);
            return target;
        }

        public static bool IsActiveFor(string mapId)
        {
            return _active && string.Equals(_mapId, mapId, StringComparison.OrdinalIgnoreCase);
        }

        // Fresh round: starts a new snapshot file for this raid (named by time and map) and resets all state.
        public static void BeginRaid()
        {
            if (!TrailerConfig.AutoExportRaidYaml.Value)
            {
                return;
            }

            if (_active)
            {
                Finish(TrailerController.Instance);
            }

            _mapId = GameContext.LocationId ?? "unknown";
            _mapName = GameContext.MapDisplayName ?? _mapId;
            _raidId = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", System.Globalization.CultureInfo.InvariantCulture)
                      + "-" + SafeName(_mapId);
            _outputPath = Path.Combine(OutputDirectory, _raidId + ".yaml");
            _snapshotFingerprint = null;
            _savedContentFingerprint = null;
            _lastSession = null;
            _savedContent = new JObject();
            _warnings = Array.Empty<string>();
            _pendingSnapshot = null;
            OverlayImages.Clear();
            _lastPollAt = Time.unscaledTime - PollInterval;
            _nextRetryAt = 0f;
            _active = true;

            try
            {
                RefreshSavedContent(force: true);
                if (CaptureAndWrite(null))
                {
                    PhotoLog.Info($"Started automatic YAML raid export for {_mapName}: {_outputPath}");
                }
            }
            catch (Exception ex)
            {
                _nextRetryAt = Time.unscaledTime + 5f;
                PhotoLog.Error("Automatic YAML raid export could not start: " + ex);
            }
        }

        // Called every frame; does the cheap checks and only writes when something changed. Eco mode.
        public static void Tick(TrailerController controller)
        {
            if (!_active)
            {
                return;
            }
            if (!TrailerConfig.AutoExportRaidYaml.Value)
            {
                Finish(controller);
                return;
            }
            if (Time.unscaledTime < _nextRetryAt)
            {
                return;
            }
            if (Time.unscaledTime - _lastPollAt < PollInterval)
            {
                return;
            }

            _lastPollAt = Time.unscaledTime;
            try
            {
                RefreshSavedContent(force: false);
                QueueSnapshot(controller);
                if (_pendingSnapshot != null && Time.unscaledTime - _pendingSince >= DebounceSeconds)
                {
                    WritePending();
                }
            }
            catch (Exception ex)
            {
                _nextRetryAt = Time.unscaledTime + 5f;
                PhotoLog.Error("Automatic YAML raid snapshot failed: " + ex);
            }
        }

        // Forces a final snapshot, ignoring the fingerprint check. Full send.
        public static void Flush(TrailerController controller)
        {
            if (!_active)
            {
                return;
            }
            try
            {
                RefreshSavedContent(force: false);
                QueueSnapshot(controller, force: true);
                WritePending();
            }
            catch (Exception ex)
            {
                _nextRetryAt = Time.unscaledTime + 5f;
                PhotoLog.Error("Final YAML raid snapshot failed: " + ex);
            }
        }

        public static void Finish(TrailerController controller)
        {
            Flush(controller);
            _active = false;
            _pendingSnapshot = null;
        }

        private static bool CaptureAndWrite(TrailerController controller)
        {
            QueueSnapshot(controller, force: true);
            return WritePending();
        }

        // Fingerprint compare skips snapshots when nothing changed since the last one. No reposts.
        private static void QueueSnapshot(TrailerController controller, bool force = false)
        {
            JObject state = CaptureState(controller);
            string fingerprint = Fingerprint(state.ToString(Formatting.None) + _savedContentFingerprint);
            if (!force && string.Equals(fingerprint, _snapshotFingerprint, StringComparison.Ordinal))
            {
                return;
            }
            _snapshotFingerprint = fingerprint;
            state["savedContent"] = (JObject)_savedContent.DeepClone();
            state["exportWarnings"] = new JArray(_warnings);
            _pendingSnapshot = state;
            _pendingSince = Time.unscaledTime;
        }

        // On a whiff the snapshot stays queued and a retry is delayed by 5 seconds.
        private static bool WritePending()
        {
            if (_pendingSnapshot == null)
            {
                return true;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_outputPath));
                var output = (JObject)_pendingSnapshot.DeepClone();
                output["capturedAtUtc"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
                File.WriteAllText(_outputPath, YamlContentExporter.ToYaml(output.ToString(Formatting.None)), new UTF8Encoding(false));
                _pendingSnapshot = null;
                _nextRetryAt = 0f;
                return true;
            }
            catch (Exception ex)
            {
                PhotoLog.Error("Raid YAML snapshot write failed: " + ex);
                _pendingSince = Time.unscaledTime;
                _nextRetryAt = Time.unscaledTime + 5f;
                return false;
            }
        }

        private static void RefreshSavedContent(bool force)
        {
            string fingerprint = SavedContentFingerprint();
            if (!force && string.Equals(fingerprint, _savedContentFingerprint, StringComparison.Ordinal))
            {
                return;
            }

            _savedContentFingerprint = fingerprint;
            _savedContent = ReadSavedContent();
            YamlContentExportResult result = YamlContentExporter.ExportSavedContent();
            _warnings = result.Errors.ToArray();
            if (_warnings.Length > 0)
            {
                PhotoLog.Warn($"Automatic YAML content export completed with {_warnings.Length} error(s).");
            }
        }

        // Built from path, size and write time so we do not have to read file contents to detect edits. Big
        // brain.
        private static string SavedContentFingerprint()
        {
            Directory.CreateDirectory(TrailerPlugin.DataRoot);
            var source = new StringBuilder();
            foreach (string file in SourceJsonFiles())
            {
                var info = new FileInfo(file);
                source.Append(RelativeToDataRoot(file)).Append('|')
                    .Append(info.Length).Append('|')
                    .Append(info.LastWriteTimeUtc.Ticks).Append('\n');
            }
            return Fingerprint(source.ToString());
        }

        private static JObject ReadSavedContent()
        {
            var content = new JObject();
            foreach (string file in SourceJsonFiles())
            {
                string relative = RelativeToDataRoot(file);
                try
                {
                    content[relative] = JToken.Parse(File.ReadAllText(file));
                }
                catch (Exception ex)
                {
                    PhotoLog.Error($"Raid YAML could not read saved content '{relative}': {ex.Message}");
                    content[relative] = new JObject
                    {
                        ["readError"] = ex.Message
                    };
                }
            }
            return content;
        }

        private static string[] SourceJsonFiles()
        {
            if (!Directory.Exists(TrailerPlugin.DataRoot))
            {
                return Array.Empty<string>();
            }

            return Directory.GetFiles(TrailerPlugin.DataRoot, "*.json", SearchOption.AllDirectories)
                .Where(file => !IsExcluded(relative: RelativeToDataRoot(file)))
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        // Screenshots, videos and exports get skipped, they are chunky and not content.
        private static bool IsExcluded(string relative)
        {
            string topFolder = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            return new[] { "Screenshots", "Videos", "Exports" }
                .Any(folder => string.Equals(folder, topFolder, StringComparison.OrdinalIgnoreCase));
        }

        private static JObject CaptureState(TrailerController controller)
        {
            var snapshot = new JObject
            {
                ["schemaVersion"] = 1,
                ["raidId"] = _raidId,
                ["map"] = new JObject
                {
                    ["id"] = _mapId,
                    ["name"] = _mapName
                },
                ["settings"] = CaptureSettings(),
                ["overlayAssets"] = CaptureOverlayAssets()
            };

            // With no session open, keep the last session data instead of writing null. Leaving Trailer used to
            // grief by overwriting the file a second later and dropping the paths, scene and characters from it.
            if (controller == null || controller.State != TrailerState.Active)
            {
                snapshot["trailerSession"] = _lastSession != null ? _lastSession.DeepClone() : null;
                return snapshot;
            }

            CameraPose cameraPose = controller.Camera.CurrentPose;
            snapshot["trailerSession"] = new JObject
            {
                ["frozen"] = controller.Frozen,
                ["cameraHasMouse"] = controller.CameraHasMouse,
                ["cameraMode"] = controller.Camera.Mode.ToString(),
                ["cameraPose"] = new JObject
                {
                    ["position"] = JArray.FromObject(LightRigs.V(cameraPose.Position)),
                    ["yaw"] = cameraPose.Yaw,
                    ["pitch"] = cameraPose.Pitch,
                    ["roll"] = cameraPose.Roll,
                    ["fov"] = cameraPose.Fov
                },
                ["paths"] = CapturePaths(controller.Paths),
                ["timeline"] = CaptureTimeline(controller.Timeline),
                ["scene"] = CaptureScene(controller),
                ["overlays"] = CaptureOverlays(controller.Overlays),
                ["characters"] = CaptureCharacters(controller.Actors)
            };
            _lastSession = (JObject)snapshot["trailerSession"].DeepClone();
            return snapshot;
        }

        // Walks the public static config entry fields by reflection, squadded up by config section.
        private static JObject CaptureSettings()
        {
            var result = new JObject();
            foreach (FieldInfo field in typeof(TrailerConfig).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!typeof(ConfigEntryBase).IsAssignableFrom(field.FieldType))
                {
                    continue;
                }
                ConfigEntryBase entry = field.GetValue(null) as ConfigEntryBase;
                if (entry == null)
                {
                    continue;
                }

                try
                {
                    string section = entry.Definition.Section;
                    JObject values = result[section] as JObject;
                    if (values == null)
                    {
                        values = new JObject();
                        result[section] = values;
                    }
                    values[entry.Definition.Key] = entry.GetSerializedValue();
                }
                catch (Exception ex)
                {
                    PhotoLog.Warn($"Raid YAML could not read setting '{field.Name}': {ex.Message}");
                }
            }
            return result;
        }

        private static JArray CapturePaths(PathSet paths)
        {
            var result = new JArray();
            for (int i = 0; i < paths.Paths.Count; i++)
            {
                CameraPath path = paths.Paths[i];
                JObject item = JObject.FromObject(PathStorage.CapturePath(path));
                item["map"] = _mapId;
                item["name"] = path.Name;
                item["active"] = i == paths.ActiveIndex;
                result.Add(item);
            }
            return result;
        }

        private static JObject CaptureTimeline(SceneTimeline timeline)
        {
            if (timeline == null)
            {
                return null;
            }

            return new JObject
            {
                ["duration"] = timeline.Duration,
                ["loop"] = timeline.Loop,
                ["cameraEnabled"] = timeline.CameraEnabled,
                ["fps"] = timeline.Fps,
                ["cameraKeys"] = JArray.FromObject(timeline.CameraKeys),
                ["actorTracks"] = new JArray(timeline.Tracks.Select(track => new JObject
                {
                    ["actorName"] = track.ActorName,
                    ["keys"] = JArray.FromObject(track.Keys)
                }))
            };
        }

        // Recycles the preset capture, minus the camera pose.
        private static JObject CaptureScene(TrailerController controller)
        {
            ScenePresetFile scene = ScenePresets.Capture(controller, includeCameraPose: false);
            scene.SavedOnMap = _mapId;
            scene.SavedAt = null;
            return JObject.FromObject(scene);
        }

        private static JObject CaptureOverlays(OverlayController overlays)
        {
            var result = new JObject
            {
                ["frame"] = CaptureOverlayAsset(overlays.Frame),
                ["frameOpacity"] = overlays.FrameOpacity,
                ["stickers"] = new JArray()
            };

            var stickers = (JArray)result["stickers"];
            foreach (Sticker sticker in overlays.Stickers)
            {
                stickers.Add(new JObject
                {
                    ["asset"] = CaptureOverlayAsset(sticker.Asset),
                    ["position"] = new JArray(sticker.Position.x, sticker.Position.y),
                    ["scale"] = sticker.Scale,
                    ["rotation"] = sticker.Rotation,
                    ["opacity"] = sticker.Opacity
                });
            }
            return result;
        }

        // Embeds the image as base64 so the snapshot is self contained. Solo carry.
        private static JObject CaptureOverlayAsset(OverlayAsset asset)
        {
            if (asset == null || string.IsNullOrEmpty(asset.Path))
            {
                return null;
            }

            var result = new JObject
            {
                ["category"] = asset.Category,
                ["name"] = asset.Name,
                ["path"] = RelativeToDataRoot(asset.Path)
            };
            try
            {
                var info = new FileInfo(asset.Path);
                if (!OverlayImages.TryGetValue(asset.Path, out OverlayImageCache cached)
                    || cached.Length != info.Length || cached.ModifiedTicks != info.LastWriteTimeUtc.Ticks)
                {
                    cached = new OverlayImageCache
                    {
                        Length = info.Length,
                        ModifiedTicks = info.LastWriteTimeUtc.Ticks,
                        Base64 = Convert.ToBase64String(File.ReadAllBytes(asset.Path))
                    };
                    OverlayImages[asset.Path] = cached;
                }
                result["imageBase64"] = cached.Base64;
            }
            catch (Exception ex)
            {
                result["readError"] = ex.Message;
                PhotoLog.Warn($"Raid YAML could not include overlay '{asset.Path}': {ex.Message}");
            }
            return result;
        }

        private static JArray CaptureOverlayAssets()
        {
            var result = new JArray();
            string root = OverlayLibrary.Directory;
            if (!Directory.Exists(root))
            {
                return result;
            }

            foreach (string file in Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                         .Where(file => new[] { ".png", ".jpg", ".jpeg" }.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)
                                        && !IsExcluded(relative: RelativeToDataRoot(file)))
                         .OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(file);
                result.Add(new JObject
                {
                    ["path"] = RelativeToDataRoot(file),
                    ["bytes"] = info.Length,
                    ["lastModifiedUtc"] = info.LastWriteTimeUtc.ToString("o", System.Globalization.CultureInfo.InvariantCulture)
                });
            }
            return result;
        }

        private static JArray CaptureCharacters(ActorManager actors)
        {
            var result = new JArray();
            foreach (PhotoActor actor in actors.Actors)
            {
                var item = new JObject
                {
                    ["name"] = actor.Name,
                    ["info"] = actor.Info,
                    ["isPmcCopy"] = actor.IsPmc,
                    ["status"] = actor.Status.ToString(),
                    ["visible"] = actor.Visible,
                    ["spawnPosition"] = new JArray(actor.SpawnPosition.x, actor.SpawnPosition.y, actor.SpawnPosition.z),
                    ["spawnRotation"] = new JArray(actor.SpawnRotation.x, actor.SpawnRotation.y, actor.SpawnRotation.z, actor.SpawnRotation.w),
                    ["offsets"] = new JArray(actor.OffsetRight, actor.OffsetForward, actor.OffsetUp),
                    ["yaw"] = actor.Yaw,
                    ["weaponVisible"] = actor.WeaponVisible
                };
                try
                {
                    SavedActor saved = SavedActors.Capture(actor);
                    if (saved != null)
                    {
                        saved.SavedOnMap = _mapId;
                        saved.SavedAt = null;
                        item["appearanceAndPose"] = JObject.FromObject(saved);
                    }
                }
                catch (Exception ex)
                {
                    item["captureError"] = ex.Message;
                    PhotoLog.Warn($"Raid YAML could not capture character '{actor.Name}': {ex.Message}");
                }
                result.Add(item);
            }
            return result;
        }

        // Gives forward-slash paths relative to the data folder so snapshots still clutch on another machine.
        private static string RelativeToDataRoot(string path)
        {
            string root = Path.GetFullPath(TrailerPlugin.DataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(path);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(root.Length).Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/')
                : full;
        }

        private static string SafeName(string value)
        {
            return new string((value ?? "unknown").Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
        }

        private static string Fingerprint(string value)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? ""));
                return BitConverter.ToString(hash).Replace("-", "");
            }
        }
    }
}
