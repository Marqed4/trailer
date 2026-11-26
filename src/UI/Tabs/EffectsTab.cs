// EFFECTS tab: presets, filter and sliders for the game's own post effects, plus saving looks as custom filters.
// Pure drip.
using System;
using System.Linq;
using Trailer.Core;
using Trailer.Rendering;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        private void DrawEffects()
        {
            PhotoEffects fx = _c.Effects;
            if (fx.Params.Count == 0 && !fx.FilterAvailable)
            {
                _kit.Value("Effects", "Unavailable");
                _kit.Note(fx.Discovery);
                return;
            }
            string[] mine = CustomFilters.List();
            // Preset lineup: Custom, then built-in presets, then saved filters (prefixed '* ').
            string[] presets = new[] { "Custom" }.Concat(PhotoEffects.PresetNames).Concat(mine.Select(n => "* " + ContentPacks.Display(n))).ToArray();
            // The list can shrink (a filter got wiped), so keep the stored index in range.
            if (_effectPreset >= presets.Length)
            {
                _effectPreset = 0;
            }
            int preset = _kit.Selector("Preset", presets, _effectPreset);
            if (preset != _effectPreset)
            {
                _effectPreset = preset;
                // Indexes after the built-ins point to saved filters in 'mine'.
                int builtIn = PhotoEffects.PresetNames.Length;
                if (preset > 0 && preset <= builtIn)
                {
                    fx.ApplyPreset(preset - 1);
                }
                else if (preset > builtIn)
                {
                    string error = CustomFilters.Apply(fx, mine[preset - builtIn - 1]);
                    _c.LastMessage = error == null ? $"Filter '{ContentPacks.Display(mine[preset - builtIn - 1])}' applied." : "Couldn't load filter: " + error;
                }
            }
            if (fx.FilterAvailable)
            {
                int current = (int)fx.Filter;
                int picked = _kit.Selector("Filter", PhotoEffects.FilterNames, current);
                if (picked != current)
                {
                    fx.SetFilter((CC_Vintage.Filter)picked);
                    _effectPreset = 0;
                }
            }
            // One slider per effect parameter; the section header drops in when the parameter starts a new section.
            foreach (PhotoEffects.Param p in fx.Params)
            {
                if (p.Section != null)
                {
                    _kit.Section(p.Section);
                }
                float v = fx.Get(p);
                float nv = _kit.Slider(p.Label, v, p.Min, p.Max, p.Step, p.Format);
                if (Mathf.Abs(nv - v) > 0.0001f)
                {
                    fx.Set(p, nv);
                    // Manual edit: drop back to 'Custom' (index 0). Freestyle.
                    _effectPreset = 0;
                }
            }
            if (_kit.Action("Reset Effects", "Reset"))
            {
                fx.ResetAll();
                _effectPreset = 0;
            }

            _kit.Section("My filters, saved looks");
            _filterName = _kit.Text("Filter Name", _filterName);
            if (_kit.Action("Save Look As Filter", "Save"))
            {
                try
                {
                    string saved = CustomFilters.Save(fx, _filterName);
                    _effectPreset = PhotoEffects.PresetNames.Length + 1 + Array.IndexOf(CustomFilters.List(), saved);
                    _c.LastMessage = $"Filter '{saved}' saved.";
                }
                catch (Exception ex)
                {
                    _c.LastMessage = "Couldn't save filter: " + ex.Message;
                }
            }
            foreach (string name in _kit.Packs(_filterPacks, CustomFilters.Directory, mine))
            {
                // Two-click delete: first click arms _deleteFilter, second click on the same row deletes. No
                // accidental throws.
                bool confirming = _deleteFilter == name;
                int clicked = _kit.ListRow("* " + _filterPacks.Show(name), "", "Apply", confirming ? "Sure?" : "Delete");
                if (clicked == 0)
                {
                    string error = CustomFilters.Apply(fx, name);
                    _effectPreset = error == null ? PhotoEffects.PresetNames.Length + 1 + Array.IndexOf(mine, name) : 0;
                    _c.LastMessage = error == null ? $"Filter '{name}' applied." : "Couldn't load filter: " + error;
                    _deleteFilter = null;
                }
                else if (clicked == 1)
                {
                    if (confirming)
                    {
                        CustomFilters.Delete(name);
                        _effectPreset = 0;
                        _deleteFilter = null;
                        _c.LastMessage = $"Filter '{name}' deleted.";
                    }
                    else
                    {
                        _deleteFilter = name;
                    }
                }
            }
            if (mine.Length == 0)
            {
                _kit.Note("Change the sliders (or start from a preset), name the look and press Save. It then shows in the Preset list with a star. Files: " + CustomFilters.Directory);
            }
            _kit.Note("Uses the game's own effects (PostFX grading and filters, vignette, chromatic aberration, grain/bloom, and a temporary color-grading override when available). Your settings come back when Trailer ends.");
        }
    }
}
