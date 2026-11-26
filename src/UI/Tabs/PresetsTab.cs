// PRESETS tab: reset to defaults (with confirm click) and save/load scene presets. Quick respec.
using System;
using Trailer.Core;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        private string _presetName = "scene1";

        private string _presetMessage;

        private bool _presetCamera = true;

        private bool _presetLights = true;

        // Two-click confirm so you don't throw: index of the reset button waiting for a second click (-1 = none), with
        // a 4 second timeout.
        private int _resetConfirm = -1;

        private float _resetConfirmUntil;

        // Also drawn from the TIME tab. Uses unscaled time so the confirm timeout still runs while the scene is frozen or slowed.
        // Clock never throws.
        private void DrawResetRows()
        {
            if (Time.unscaledTime > _resetConfirmUntil)
            {
                _resetConfirm = -1;
            }
            string[] labels = { "Reset Everything To Default", "Reset + Clear Scene" };
            for (int i = 0; i < labels.Length; i++)
            {
                if (!_kit.Action(labels[i], _resetConfirm == i ? "Sure?" : "Reset"))
                {
                    continue;
                }
                if (_resetConfirm != i)
                {
                    _resetConfirm = i;
                    _resetConfirmUntil = Time.unscaledTime + 4f;
                    continue;
                }
                _resetConfirm = -1;
                _c.ResetToDefaults(clearScene: i == 1);
                // After a reset, wipe the preset/selection fields kept in other tab files so the dropdowns match the defaults.
                _effectPreset = 0;
                _timePreset = 0;
                _weatherPreset = -1;
                _deleteFilter = null;
                _kit.ClearBuffers();
            }
        }

        // Save writes a scene preset file; Load can skip the camera position and the lights via the two toggles.
        // Your call.
        private void DrawPresets()
        {
            _kit.Section("Reset, stays in Trailer");
            DrawResetRows();
            _kit.Note("Resets these to default: lens, shake, effects and filter, depth of field, overlays, text/border/mask, frame and grid, flash, time of day, weather, slow motion and LOD boost. The camera doesn't move, and freeze, paths and bookmarks are kept. Reset + Clear Scene also removes characters, props, studio lights and Trailer-only bots. Click twice to confirm.");
            _kit.Section("Scene presets");
            _presetName = _kit.Text("Preset Name", _presetName);
            if (_kit.Action("Save Scene Preset", "Save"))
            {
                try
                {
                    _presetMessage = "Saved " + System.IO.Path.GetFileName(ScenePresets.Save(_c, _presetName));
                }
                catch (Exception ex)
                {
                    _presetMessage = "Save failed: " + ex.Message;
                }
            }
            _kit.Section("Load");
            _presetCamera = _kit.Toggle("Load Camera Position", _presetCamera);
            _presetLights = _kit.Toggle("Load Lights", _presetLights);
            string[] presets = ScenePresets.List();
            if (presets.Length == 0)
            {
                _kit.Note("No presets yet. Set up a shot and press Save.");
            }
            foreach (string preset in _kit.Packs(_presetPacks, ScenePresets.Directory, presets))
            {
                if (_kit.ListRow(_presetPacks.Show(preset), "", "Load") == 0)
                {
                    _presetMessage = $"'{ContentPacks.Display(preset)}': " + ScenePresets.Load(_c, preset, _presetCamera, _presetLights);
                    _kit.ClearBuffers();
                }
            }
            if (_presetMessage != null)
            {
                _kit.Note(_presetMessage);
            }
            _kit.Note("A preset stores the whole look: effects and filter, depth of field, frame and grid, time and weather (if you changed them), text/border/mask and the flash. "
                      + "It also stores the camera position and studio lights. On the same map, they load where they were. On other maps, lights are placed around the camera. "
                      + "Saved in " + ScenePresets.Directory);
        }
    }
}
