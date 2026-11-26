// Text for each tab's How-To row, looked up by tab icon name. Key names are read from config when asked.
// Fresh intel.
using System;
using System.Collections.Generic;
using Trailer.Core;

namespace Trailer.UI
{
    internal static class TabHelp
    {
        private static string K(BepInEx.Configuration.ConfigEntry<BepInEx.Configuration.KeyboardShortcut> e) => TrailerUI.KeyName(e);

        // Values are functions so the key names show the user's current bindings, never stale intel.
        private static readonly Dictionary<string, Func<string>> Texts = new Dictionary<string, Func<string>>
        {
            ["camera"] = () =>
                "1. Fly with WASD. F/R goes down/up. Hold the right mouse button to look around. The mouse wheel changes field of view.\n"
                + "2. Camera Type: Free flies anywhere, Orbit circles a character, Tripod stays still, First Person sees through someone's eyes.\n"
                + "3. Movement Radius keeps the camera near your PMC. Collision keeps it out of walls.\n"
                + "4. Bookmarks: click an empty slot to save the camera spot. Click it again to jump back (Alt+1-9).",
            ["motion"] = () =>
                "1. In a live raid, " + K(TrailerConfig.CameraMouseKey) + " switches mouse and movement control between the camera and your PMC.\n"
                + "2. " + K(TrailerConfig.AttachKey) + " attaches the camera to what it sees. " + K(TrailerConfig.DetachKey) + " detaches it.\n"
                + "3. Attach Type chooses whether the camera looks at a target or follows its position. Handheld Shake adds a natural wobble.",
            ["paths"] = () =>
                "1. Fly to a shot and press " + K(TrailerConfig.CreateKeyframe) + " to add a keyframe. Repeat for each camera position.\n"
                + "2. Select a keyframe to jump to it. Edit changes its position, direction and zoom.\n"
                + "3. Play Path + Control PMC runs the path live while you move your PMC. " + K(TrailerConfig.CameraMouseKey) + " switches mouse and movement back to the camera.\n"
                + "4. Record Path + MP4 starts the path and video together. Record MP4 alone records a shot you fly by hand.\n"
                + "5. " + K(TrailerConfig.DetachKey) + " detaches the camera. " + K(TrailerConfig.ChangeGameSpeedKey) + " toggles slow motion.\n"
                + "6. Freeze the raid and aim at walkable ground to teleport your PMC from the MONTAGE tab.",
            ["time"] = () =>
                "1. " + K(TrailerConfig.ToggleKey) + " freezes the raid. " + K(TrailerConfig.UnsnapKey) + " starts Trailer with the raid still running.\n"
                + "2. Step Frames lets the world run a few frames, then freezes again (good for mid-action shots).\n"
                + "3. Freeze Bots Only stops every bot while you keep playing. Slow Motion slows the whole raid.\n"
                + "4. Session > End leaves Trailer and undoes every change.",
            ["dof"] = () =>
                "1. Turn on Depth of Field and choose a Focus Mode: Manual, Screen Center, your PMC, or the attached target.\n"
                + "2. Turn on Show Focus Plane while adjusting to see what is sharp.\n"
                + "3. Render DoF Photo (frozen scene) uses many frames to blur like a real lens.",
            ["effects"] = () =>
                "1. Pick a Preset look, then adjust any slider below it.\n"
                + "2. Filter adds a colour filter on top. Reset Effects restores the game's look.\n"
                + "3. Save Look As Filter keeps your look under My Filters for later.",
            ["lights"] = () =>
                "1. Choose a Light Type and press Create Light. The light appears at the camera.\n"
                + "2. Select a light to change colour, range, angle and shadows, or Move To Camera to place it again.\n"
                + "3. Camera Flash lights only the photo. Save Rig keeps a light setup to reuse around any character.",
            ["environment"] = () =>
                "1. Time Preset changes the time of day. Keep Time After Exit keeps it when you leave.\n"
                + "2. Weather Override sets rain, fog, clouds and wind (maps with dynamic weather only).",
            ["characters"] = () =>
                "1. Press + in Characters to add your PMC or a copy of anyone nearby. Copies keep their pose and weapon.\n"
                + "2. Pick a pose under Library, or Pose Bone By Bone (" + K(TrailerConfig.PoseEditorKey) + ") for full control.\n"
                + "3. Look At makes the head follow the camera, another character or a point.\n"
                + "4. Spawn Bots adds real bots. Add Any Bot (photo only) adds a character with no AI that you can pose.\n"
                + "5. Pose > Category > Trailer lists the poses you saved.",
            ["fight"] = () =>
                "1. Spawn bots first (CHARACTERS > Spawn Bots). Photo-only characters can't take orders.\n"
                + "2. Pick a bot, an order and a time, then Add Cue. Walk/Sprint To Point uses where the camera aims or your PMC's position.\n"
                + "3. Play Script runs the cues in a live raid. Record your own movement in MONTAGE > Record Route.\n"
                + "4. Action! starts the camera path, PMC route and fight script together. Action! + MP4 also records it. Cut stops everything.\n"
                + "5. Save scripts and routes to reuse them. Bots are named like Scav#2, so spawn them in the same order next time.",
            ["outfit"] = () =>
                "1. Select a character and open the Wardrobe.\n"
                + "2. Use CLOTHES, GEAR and WEAPONS to change its look. Modded items appear automatically.\n"
                + "3. SAVE OUTFIT saves the edited look. SAVE RAID PMC saves your live PMC's current raid gear for later videos.\n"
                + "4. Wearing a saved outfit changes only the photo character, not your inventory. Reset Clothes and Reset Gear restore its original look.",
            ["overlays"] = () =>
                "1. Frame and Stickers use PNG files from the Overlay Folder (each subfolder is a category).\n"
                + "2. Text, Border and Mask are made in Trailer and drawn inside the photo frame.\n"
                + "3. Everything here appears in the saved photo exactly as previewed.",
            ["frame"] = () =>
                "1. Grid and Horizon Line help you line up shots. They never appear in video.\n"
                + "2. Frame picks an aspect ratio for planning your shot.\n"
                + "3. Interface: panel side, Tabs, Keybinds, language and the Beginner Guide.\n"
                + "4. Auto-Export Raid YAML creates and updates a full map snapshot under Trailer/Exports/YAML/Raids.\n"
                + "5. Export Saved Content as YAML converts saved JSON files without changing the originals.",
            ["presets"] = () =>
                "1. Save Scene Preset stores the whole look: effects, lens, frame, time, weather, text and lights.\n"
                + "2. Load a preset to get it back. The camera and lights load in place on the same map.\n"
                + "3. Reset puts everything back to default without leaving Trailer.",
            ["addons"] = () =>
                "1. Open the Add-on Creator and make a pack on the left, with your name as the author.\n"
                + "2. Pick a kind of content at the top, tick your own items and press Move or Copy to add them to the pack.\n"
                + "3. Tick one item to rename it. Share the pack by zipping its folders.",
            ["capture"] = () =>
                "1. Take Screenshot (" + K(TrailerConfig.ScreenshotKey) + ") saves a PNG with the UI hidden.\n"
                + "2. Photo Resolution goes up to 16K. Transparent Background keeps only the characters.\n"
                + "3. Record Video (" + K(TrailerConfig.VideoRecordKey) + ") needs FFmpeg. Combine it with a camera path or hand-flown shot to make a montage.\n"
                + "4. Gallery (" + K(TrailerConfig.GalleryKey) + ") shows your photos and videos: view, compare two, delete, or open the folder.",
            ["debug"] = () =>
                "1. If something breaks, set Log level to Verbose, repeat the problem and press Copy Report.\n"
                + "2. Send the report together with BepInEx/LogOutput.log."
        };

        public static bool Has(string icon) => icon != null && Texts.ContainsKey(icon);

        // Help text plus a keybind reminder, or the error message if building it throws. GG either way.
        public static string Get(string icon)
        {
            if (!Has(icon))
            {
                return null;
            }
            try
            {
                return Texts[icon]() + "\nChange any key in FRAME > Interface > Keybinds.";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }
}
