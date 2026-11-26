// FRAME tab: grid/frame guides, interface look, YAML export/import and language settings. HUD diff.
using System;
using System.Collections.Generic;
using Trailer.Core;
using Trailer.Rendering;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        // Cached raid YAML snapshot list re-read from disk at most every 2 seconds. Cooldown.

        private float? _pendingUiScale;

        private string[] _raidYamlFiles = new string[0];
        private float _raidYamlListedAt = -10f;
        private int _raidYamlIndex;
        private string _raidYamlNewName = "";

        // Running order: grid and frame guides first, then interface settings, YAML export/import, then the
        // language section.
        private void DrawFrame()
        {
            TrailerConfig.Guides.Value = _kit.Enum("Grid", TrailerConfig.Guides.Value, CompositionOverlay.GuideNames);
            TrailerConfig.GuideOpacity.Value = _kit.Slider("Grid Opacity", TrailerConfig.GuideOpacity.Value, 0.05f, 1f, 0.05f);
            TrailerConfig.HorizonLine.Value = _kit.Toggle("Horizon Line", TrailerConfig.HorizonLine.Value);
            TrailerConfig.GuidesWhenUiHidden.Value = _kit.Toggle("Grid When UI Hidden", TrailerConfig.GuidesWhenUiHidden.Value);
            TrailerConfig.FrameAspectRatio.Value = _kit.Enum("Frame", TrailerConfig.FrameAspectRatio.Value, CompositionOverlay.AspectNames);
            TrailerConfig.LetterboxOpacity.Value = _kit.Slider("Letterbox Opacity", TrailerConfig.LetterboxOpacity.Value, 0.2f, 1f, 0.05f);

            _kit.Section("Interface");
            TrailerConfig.PanelSide.Value = _kit.Enum("Panel Side", TrailerConfig.PanelSide.Value, new[] { "Right", "Left" });
            // While dragging, the new scale is held back and applied on release. Rescaling live moves the slider
            // under the mouse, which makes it race away like a movement demon.
            float shownScale = _pendingUiScale ?? TrailerConfig.UiScale.Value;
            float pickedScale = _kit.Slider("UI Scale", shownScale, 0.3f, 1.8f, 0.05f);
            if (!Mathf.Approximately(pickedScale, shownScale))
            {
                _pendingUiScale = pickedScale;
            }
            if (_pendingUiScale.HasValue && !Input.GetMouseButton(0))
            {
                TrailerConfig.UiScale.Value = _pendingUiScale.Value;
                _pendingUiScale = null;
            }
            TrailerConfig.PanelRows.Value = _kit.IntSlider("Compact Height", TrailerConfig.PanelRows.Value, 6, 24, " rows");
            TrailerConfig.ShowKeyHints.Value = _kit.Toggle("Key Hints", TrailerConfig.ShowKeyHints.Value);
            _kit.Note("The frame only helps you line up shots. It isn't added to your video.");
            DrawInterfaceExtras();
            _kit.Section("Saved Content Export");
            TrailerConfig.AutoExportRaidYaml.Value = _kit.Toggle("Auto-Export Raid YAML", TrailerConfig.AutoExportRaidYaml.Value);
            if (_kit.Action("Export Saved Content as YAML", "Export"))
            {
                try
                {
                    YamlContentExportResult result = YamlContentExporter.ExportSavedContent();
                    _c.LastMessage = result.Errors.Count == 0
                        ? $"Exported {result.Exported} saved files to {result.OutputDirectory}."
                        : $"Exported {result.Exported} files, but {result.Errors.Count} failed. See the log for details.";
                }
                catch (Exception ex)
                {
                    PhotoLog.Error("YAML content export failed: " + ex);
                    _c.LastMessage = "YAML export failed: " + ex.Message;
                }
            }
            _kit.Note(TrailerConfig.AutoExportRaidYaml.Value
                ? "Each raid gets a full YAML snapshot. It updates after changes to settings, saved content, paths, scene, overlays or photo characters. Output: " + RaidYamlExporter.OutputDirectory
                : "Automatic raid snapshots are off. Output folder: " + RaidYamlExporter.OutputDirectory);
            _kit.Section("Load Raid Snapshot");
            if (Time.unscaledTime - _raidYamlListedAt > 2f)
            {
                _raidYamlFiles = RaidYamlImporter.ListSnapshots();
                _raidYamlListedAt = Time.unscaledTime;
                _raidYamlIndex = Mathf.Clamp(_raidYamlIndex, 0, Mathf.Max(0, _raidYamlFiles.Length - 1));
            }
            if (_raidYamlFiles.Length == 0)
            {
                _kit.Note("No raid YAML snapshots found. Copy a snapshot into " + RaidYamlExporter.OutputDirectory);
            }
            else
            {
                _raidYamlIndex = _kit.Selector("Raid YAML", _raidYamlFiles, _raidYamlIndex);
                // Comms to the user: which file belongs to the raid they are in right now.
                string current = RaidYamlExporter.CurrentFile;
                _kit.Value("This Raid's File", current ?? "auto export off");
                if (current != null && string.Equals(_raidYamlFiles[_raidYamlIndex], current, StringComparison.OrdinalIgnoreCase))
                {
                    _kit.Note("The selected file is this raid's live snapshot.");
                }
                if (_kit.Action("Load Snapshot", "Load"))
                {
                    _c.LastMessage = RaidYamlImporter.Import(_c, _raidYamlFiles[_raidYamlIndex]);
                }
                _raidYamlNewName = _kit.Text("New Name", _raidYamlNewName);
                if (_kit.Action("Rename Selected", "Rename"))
                {
                    try
                    {
                        string renamed = RaidYamlExporter.Rename(_raidYamlFiles[_raidYamlIndex], _raidYamlNewName);
                        _c.LastMessage = "Renamed to " + renamed + ".";
                        _raidYamlNewName = "";
                        _raidYamlListedAt = -10f;
                    }
                    catch (Exception ex)
                    {
                        _c.LastMessage = "Rename failed: " + ex.Message;
                    }
                }
                _kit.Note("Loading replaces Trailer's saved content and scene setup. Scene, time and weather overrides are applied. Your PMC inventory and raid freeze don't change. On another map, map-specific positions are skipped.");
            }
            _kit.Note("Export Saved Content copies saved JSON files as YAML in the same folders. The originals don't change. Screenshots and videos are left out. Output: " + YamlContentExporter.OutputDirectory);
            DrawLanguage();
        }

        // Language picker built from Locale.Available(); the built-in language is always first pick.
        private void DrawLanguage()
        {
            _kit.Section("Language");
            IReadOnlyList<(string id, string name, string path)> langs = Core.Locale.Available();
            var ids = new List<string> { Core.Locale.BuiltIn };
            var names = new List<string> { Core.Locale.BuiltIn };
            foreach ((string id, string name, string path) l in langs)
            {
                ids.Add(l.id);
                names.Add(l.name);
            }
            int current = Mathf.Max(0, ids.FindIndex(i => string.Equals(i, TrailerConfig.Language.Value, StringComparison.OrdinalIgnoreCase)));
            int picked = _kit.Selector("Language", names.ToArray(), current);
            if (picked != current)
            {
                TrailerConfig.Language.Value = ids[picked];
            }
            int b = _kit.Buttons("Rescan Folder", "Write Template");
            if (b == 0)
            {
                Core.Locale.Refresh();
                Core.Locale.Load(TrailerConfig.Language.Value);
            }
            else if (b == 1)
            {
                try
                {
                    _c.LastMessage = "Template written: " + Core.Locale.WriteTemplate();
                }
                catch (Exception ex)
                {
                    _c.LastMessage = "Couldn't write template: " + ex.Message;
                }
            }
            if (Core.Locale.LastError != null)
            {
                _kit.Note("Couldn't load language: " + Core.Locale.LastError);
            }
            _kit.Value("Strings", $"{Core.Locale.Count} translated, {Core.Locale.Seen} seen");
            _kit.Note("For translators: open every tab and window so Trailer sees its text, then press Write Template. Copy " + Core.Locale.TemplateName + ".json to a name like de.json in " + Core.Locale.UserDirectory + " (or ship it in BepInEx/plugins/Trailer/Locales), fill in the values and Rescan. Full guide: trailer.wiki/Translating");
        }
    }
}
