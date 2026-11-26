// ADD-ONS tab: pops open the Add-on Creator window and lists the packs found on disk.
using Trailer.Core;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        // Cached pack list, refreshed at most every 2 seconds (unscaled time) so the folder scan is not sweating every
        // frame.
        private string[] _addonPacks;

        private float _addonPacksAt = -10f;

        // Called every IMGUI pass; the pack rescan below is on a cooldown, throttled by _addonPacksAt.
        private void DrawAddons()
        {
            _kit.Section("Add-on Creator");
            if (_kit.Action("Add-on Creator", "Open"))
            {
                Addons.Show();
            }
            _kit.Note("Build your own add-on pack from things you saved: poses, filters, presets, light rigs, paths, timeline scenes, characters and bot kits. Tick items to move or copy them into a pack, rename them, and set the pack's author and version.");

            if (_addonPacks == null || Time.unscaledTime - _addonPacksAt > 2f)
            {
                _addonPacks = AddonCreator.AllPacks();
                _addonPacksAt = Time.unscaledTime;
            }
            _kit.Section("Installed packs");
            if (_addonPacks.Length == 0)
            {
                _kit.Value("Packs", "None yet");
            }
            foreach (string pack in _addonPacks)
            {
                PackInfo info = AddonCreator.Info(pack);
                string by = string.IsNullOrWhiteSpace(info.Author) ? "" : " - by " + info.Author.Trim();
                _kit.Value(pack, $"{AddonCreator.Count(pack)} items{by}");
            }
            _kit.Note("A pack is a folder inside each content folder, for example Trailer/Poses/Your Pack. To share a pack, zip those folders and keep the same layout. Every list in Trailer has a Pack filter to show one pack at a time.");
        }
    }
}
