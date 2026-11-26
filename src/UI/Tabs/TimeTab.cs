// TIME tab: freeze/resume the raid, frame stepping, bot freeze, slow motion and session end. Time diff
// controls.
using System.Globalization;
using Trailer.Core;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        private void DrawTime()
        {
            _kit.Value("Scene", _c.Frozen ? "Frozen" : "Live");
            if (_kit.Action(_c.Frozen ? "Resume Raid" : "Freeze Raid", _c.Frozen ? "Unfreeze" : "Freeze"))
            {
                _c.SetFrozen(!_c.Frozen);
            }
            // Holds the raid timer while the raid stays live, even after leaving Trailer. Clutch hold.
            bool holdClock = _kit.Toggle("Hold Raid Clock", _c.RaidClockHeld);
            if (holdClock != _c.RaidClockHeld)
            {
                _c.SetRaidClockHeld(holdClock);
            }
            if (_c.RaidClockHeld)
            {
                _kit.Value("Raid Clock", _c.RaidClockStatus);
            }
            if (_c.Frozen)
            {
                _c.FrameStepCount = _kit.IntSlider("Frame Step Count", _c.FrameStepCount, 1, 120, " frames");
                // Button text shows the bound step key, or plain 'Step' if no key is set. Ez.
                string stepKey = TrailerConfig.FrameStepKey.Value.MainKey == KeyCode.None ? "Step" : KeyName(TrailerConfig.FrameStepKey);
                if (_kit.Action("Step Frames", _c.Stepping ? "Stepping" : stepKey))
                {
                    _c.StepFrames(_c.FrameStepCount);
                }
            }
            // Optional key hint tacked onto the label when a bot-freeze key is bound.
            string botKey = TrailerConfig.BotFreezeKey.Value.MainKey == KeyCode.None ? "" : " (" + KeyName(TrailerConfig.BotFreezeKey) + ")";
            if (_kit.Action("Freeze Bots Only" + botKey, _c.BotFreeze.Active ? $"Release {_c.BotFreeze.Count}" : "Freeze"))
            {
                _c.ToggleBotFreeze();
            }
            TrailerConfig.ProtectFrozenBots.Value = _kit.Toggle("Frozen Bots Can't Be Hurt", TrailerConfig.ProtectFrozenBots.Value);
            // Changing the speed percent re-applies slow motion instantly if it is already on.
            int pct = _kit.IntSlider("Game Speed", TrailerConfig.GameSpeedPercent.Value, 1, 100, "%");
            if (pct != TrailerConfig.GameSpeedPercent.Value)
            {
                TrailerConfig.GameSpeedPercent.Value = pct;
                if (_c.GameSpeedOn)
                {
                    _c.SetGameSpeedEnabled(true);
                }
            }
            bool slow = _kit.Toggle("Slow Motion", _c.GameSpeedOn);
            if (slow != _c.GameSpeedOn)
            {
                _c.SetGameSpeedEnabled(slow);
            }
            TrailerConfig.RaidClockFollowsGameSpeed.Value = _kit.Toggle("Raid Clock Follows Speed", TrailerConfig.RaidClockFollowsGameSpeed.Value);
            _kit.Value("Raid Time Saved", _c.Dilation.ClockCompensation.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            if (!_c.Frozen)
            {
                _c.CameraHasMouse = _kit.Toggle("Mouse Controls Camera", _c.CameraHasMouse);
            }
            // While a PMC route or fight script plays, fly the camera yourself, with extra smoothing.
            // Spectator diff.
            TrailerConfig.ReplayCameraControl.Value = _kit.Toggle("Fly Camera During Replay", TrailerConfig.ReplayCameraControl.Value);
            TrailerConfig.ReplayCameraSmoothing.Value = _kit.Slider("Replay Camera Smoothing", TrailerConfig.ReplayCameraSmoothing.Value, 0f, 0.99f, 0.01f);
            TrailerConfig.BlockPlayerCommandsWithMouse.Value = _kit.Toggle("Block PMC Keys", TrailerConfig.BlockPlayerCommandsWithMouse.Value);
            _kit.Value("Live Damage Protection", TrailerConfig.ProtectPlayerWhileUnsnapped.Value ? "On" : "Off");
            // Squad-shared reset buttons (defined in PresetsTab.cs).
            DrawResetRows();
            if (_kit.Action("Session", "End"))
            {
                _c.RequestExit("UI");
            }
            _kit.Note("Frame step runs players, physics and effects for the chosen number of frames, then freezes again. Bot AI, damage and the raid clock stay frozen. Freeze Bots Only stops every bot (pose, AI, hearing, sight) while you and the raid keep going, in or out of Trailer. Their AI isn't reset, and they don't remember anything that happened while frozen. Slow motion doesn't change audio pitch. Live damage protection is a config setting that applies from the next session.");
        }
    }
}
