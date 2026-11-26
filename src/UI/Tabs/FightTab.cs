using System;
using System.Collections.Generic;
using System.Linq;
using Trailer.Core;
using Trailer.Spawning;
using UnityEngine;

// FIGHT tab: build a timed script of orders for spawned bots (move, sprint, engage...) and start the shot,
// the camera path, PMC route and script, from one button. IGL mode. Part of the partial class TrailerUI.
namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        // Current picks in the "add cue" form: bot index, order index, target index, time and point.
        private int _fightBot;
        private int _fightAction;
        private int _fightTarget;
        private float _fightTime = 2f;
        private Vector3? _fightPoint;
        private string _fightName = "fight1";
        private string _fightMessage;
        // Whether the save/load section is popped open.
        private bool _fightFiles;
        private readonly PackFilter _fightPacks = new PackFilter();

        // Draws the whole tab. IMGUI redraws every frame, so each _kit call both shows a control and returns its new value.
        // 2-for-1.
        private void DrawFight()
        {
            FightDirector fight = _c.Fight;
            FightScript script = fight.Script;
            IReadOnlyList<SpawnedBot> bots = _c.BotSpawns.Spawned;

            _kit.Section("SHOT CONTROL");
            _kit.Note("One button runs the camera path, your recorded PMC route and this fight script together. You can also record an MP4 at the same time.");
            _kit.Value("Ingredients", string.Join(", ", new[]
            {
                _c.Path.CanPlay ? $"Path ({_c.Path.Keys.Count} keys)" : "No path",
                _c.MovementScript.CanPlay ? $"PMC route ({_c.MovementScript.Duration:0.0}s)" : "No PMC route",
                script.Cues.Count > 0 ? $"Fight ({script.Cues.Count} cues)" : "No fight cues"
            }));
            // Remember if a recording was already running before Cut, so the next check only stops one that this shot started.
            // No friendly fire.
            bool busy = _c.Video.Recording || _c.Video.Finishing;
            int shot = _kit.Buttons("Action!", "Action! + MP4", "Cut");
            if (shot == 0) _c.RunShot(false);
            else if (shot == 1) _c.RunShot(true);
            else if (shot == 2)
            {
                _c.CutShot();
                if (_c.Video.Recording && !busy) _c.ToggleVideo();
            }
            if (shot >= 0)
            {
                _kit.ClearBuffers();
            }
            _kit.Note("Cut stops the path, PMC route and fight script. If you are recording, stop the MP4 with " + KeyName(TrailerConfig.VideoRecordKey) + ". The PMC route and fight script need a live raid (" + KeyName(TrailerConfig.UnsnapKey) + ").");

            _kit.Section("FIGHT SCRIPT");
            _kit.Note("Give your spawned bots timed orders. Each cue starts when the script clock reaches its time, and the bot follows that order until its next cue. Bots use their own AI for anything the script doesn't cover.");
            string status = fight.Playing ? $"PLAYING: {fight.Time:0.0}s / {script.Duration:0.0}s" : (script.Cues.Count > 0 ? $"{script.Cues.Count} cues, {script.Duration:0.0}s" : "No cues yet");
            _kit.Value("Script", status);
            if (!string.IsNullOrEmpty(fight.Status))
            {
                _kit.Note(fight.Status);
            }

            if (bots.Count == 0)
            {
                _kit.Note("No spawned bots. Use CHARACTERS > Spawn Bots first. Photo-only characters can't be scripted.");
            }
            else
            {
                string[] labels = Enumerable.Range(0, bots.Count).Select(i => FightDirector.LabelOf(bots, i)).ToArray();
                _fightBot = Mathf.Clamp(_fightBot, 0, labels.Length - 1);
                _fightBot = _kit.Selector("Bot", labels, _fightBot);
                _fightAction = _kit.Selector("Order", FightScript.ActionNames, _fightAction);
                var action = (FightAction)_fightAction;
                _fightTime = _kit.Slider("At Time", _fightTime, 0f, 120f, 0.1f, "0.0", "s");

                // Engage targets: the player plus every other bot (a bot cannot target itself, no self-frag).
                string[] targets = new[] { "My PMC" }.Concat(labels.Where((l, i) => i != _fightBot)).ToArray();
                if (action == FightAction.Engage)
                {
                    _fightTarget = Mathf.Clamp(_fightTarget, 0, targets.Length - 1);
                    _fightTarget = _kit.Selector("Target", targets, _fightTarget);
                }

                // Only the move orders need a world position to rotate to.
                bool needsPoint = action == FightAction.MoveTo || action == FightAction.SprintTo;
                if (needsPoint)
                {
                    _kit.Value("Point", _fightPoint.HasValue ? $"{_fightPoint.Value.x:0.0}, {_fightPoint.Value.y:0.0}, {_fightPoint.Value.z:0.0}" : "Not set");
                    int pt = _kit.Buttons("Point = Camera Aim", "Point = PMC Position");
                    if (pt == 0)
                    {
                        Vector3 aim = default;
                        string aimError = "no camera";
                        if (_c.Camera.Camera != null && BotSpawnService.AimPoint(_c.Camera.Camera.transform, out aim, out aimError))
                        {
                            _fightPoint = aim;
                            _fightMessage = "Point set where the camera is aiming.";
                        }
                        else
                        {
                            _fightMessage = "Can't set point: " + aimError;
                        }
                    }
                    else if (pt == 1 && _c.Player != null)
                    {
                        _fightPoint = _c.Player.Transform.position;
                        _fightMessage = "Point set to your PMC's position.";
                    }
                }

                if (_kit.Action("Add Cue", "Add"))
                {
                    if (needsPoint && !_fightPoint.HasValue)
                    {
                        _fightMessage = "Set a point first.";
                    }
                    else
                    {
                        string targetLabel = action == FightAction.Engage && _fightTarget > 0 ? targets[_fightTarget] : null;
                        Vector3 pv = _fightPoint ?? Vector3.zero;
                        script.Add(new FightCue
                        {
                            Time = _fightTime,
                            Bot = labels[_fightBot],
                            Action = action,
                            Point = needsPoint ? new[] { pv.x, pv.y, pv.z } : null,
                            Target = targetLabel
                        });
                        // Remember which map the script was made on. Map intel.
                        script.Map = GameContext.LocationId;
                        _fightMessage = $"Added {FightCue.Describe(action)} for {labels[_fightBot]} at {_fightTime:0.0}s.";
                    }
                }
            }

            int play = _kit.Buttons(fight.Playing ? "Stop Script" : "Play Script", "Clear All Cues");
            if (play == 0)
            {
                if (fight.Playing) { fight.Stop(); fight.ClearStatus(); }
                else if (!_c.Live) _fightMessage = $"Go live ({KeyName(TrailerConfig.UnsnapKey)}) to play a fight script.";
                else fight.Play(bots);
            }
            else if (play == 1)
            {
                fight.Stop();
                script.Cues.Clear();
            }
            if (play >= 0)
            {
                _kit.ClearBuffers();
            }
            fight.Loop = _kit.Toggle("Loop Script", fight.Loop);

            if (script.Cues.Count > 0)
            {
                _kit.Section("CUES");
                int delete = -1;
                for (int i = 0; i < script.Cues.Count; i++)
                {
                    FightCue c = script.Cues[i];
                    string detail = c.Action == FightAction.Engage && !string.IsNullOrEmpty(c.Target) ? " → " + c.Target : c.NeedsPoint ? $" → {c.Point[0]:0},{c.Point[2]:0}" : "";
                    bool done = fight.Playing && fight.Time >= c.Time;
                    if (_kit.ListRow($"{(done ? "✔ " : "")}{c.Time:0.0}s, {c.Bot}", FightCue.Describe(c.Action) + detail, "Delete") == 0)
                    {
                        delete = i;
                    }
                }
                if (delete >= 0)
                {
                    script.Cues.RemoveAt(delete);
                    _kit.ClearBuffers();
                }
            }

            if (_kit.Action("Save / Load Fight Script", _fightFiles ? "Hide" : "Show"))
            {
                _fightFiles = !_fightFiles;
            }
            if (_fightFiles)
            {
                _kit.Section("SAVE OR LOAD A FIGHT SCRIPT");
                _fightName = _kit.Text("File Name", _fightName);
                if (_kit.Action("Save Script", "Save"))
                {
                    try
                    {
                        _fightMessage = "Saved " + System.IO.Path.GetFileName(script.Save(_fightName));
                    }
                    catch (Exception ex)
                    {
                        _fightMessage = "Save failed: " + ex.Message;
                    }
                }
                foreach (string file in _kit.Packs(_fightPacks, FightScript.Directory, FightScript.List()))
                {
                    if (_kit.ListRow(_fightPacks.Show(file), "", "Load") == 0)
                    {
                        fight.Stop();
                        string error = script.Load(file);
                        _kit.ClearBuffers();
                        _fightMessage = error == null ? "Loaded " + ContentPacks.Display(file) : ContentPacks.Display(file) + ": " + error;
                    }
                }
                _kit.Note("Cues name bots like Scav#2 (the second spawned bot called Scav). Spawn the same bots in the same order before replaying a saved script.");
            }
            if (_fightMessage != null)
            {
                _kit.Note(_fightMessage);
            }
        }
    }
}
