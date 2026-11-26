using System.Collections.Generic;
using Trailer.Camera;
using EFT;
using EFT.InputSystem;
using UnityEngine;

namespace Trailer.Actors
{
    // Turns keyboard and mouse input into actions for the PMC and for bots. Reads PMC input into a Sample and applies
    // a Sample back as input. Bots have no keyboard, so for them a frame becomes bot orders. Kept apart from
    // TrailerController so recording, replay and the bot side all use the same frame shape (PlayerMovementScript.Sample).
    internal sealed class ActorInputController
    {
        // Sprint, prone and similar toggles are commands, so repeat sending is limited to once per this many seconds.
        private const float CommandCooldown = 0.35f;
        private float _nextSprintCommand;
        private float _nextPoseCommand;
        private float _nextBotMove;

        // Reads what the player is doing right now: move keys, aim, lean, stance, sprint, and a jump press this frame.
        public PlayerMovementScript.Sample CapturePmc(Player player, float[] axes, List<ECommand> commands)
        {
            var s = new PlayerMovementScript.Sample
            {
                MoveX = Axis(axes, EAxis.MoveX),
                MoveY = Axis(axes, EAxis.MoveY),
                TurnX = Axis(axes, EAxis.TurnX),
                TurnY = Axis(axes, EAxis.TurnY),
                Lean = Axis(axes, EAxis.LeanX),
                Pose = 1f
            };
            var mc = player != null ? player.MovementContext : null;
            if (mc != null)
            {
                Vector2 look = mc.Rotation;
                s.Yaw = look.x;
                s.Pitch = look.y;
                s.Pose = mc.PoseLevel;
                s.Flags |= PlayerMovementScript.Sample.FlagLook;
                if (mc.IsSprintEnabled)
                {
                    s.Flags |= PlayerMovementScript.Sample.FlagSprint;
                }
                if (mc.IsInPronePose)
                {
                    s.Flags |= PlayerMovementScript.Sample.FlagProne;
                }
            }
            if (commands != null && commands.Contains(ECommand.Jump))
            {
                s.Flags |= PlayerMovementScript.Sample.FlagJump;
            }
            return s;
        }

        // Replaces the player's own input with a recorded frame. Live commands are dropped so the route is not changed.
        public void ApplyPmc(Player player, PlayerMovementScript.Sample s, float[] axes, List<ECommand> commands)
        {
            SetAxis(axes, EAxis.MoveX, s.MoveX);
            SetAxis(axes, EAxis.MoveY, s.MoveY);
            SetAxis(axes, EAxis.LeanX, s.Lean);
            commands?.Clear();
            var mc = player != null ? player.MovementContext : null;
            if (mc == null || !s.Has(PlayerMovementScript.Sample.FlagLook))
            {
                // Older routes recorded before the aim was saved only have mouse deltas.
                SetAxis(axes, EAxis.TurnX, s.TurnX);
                SetAxis(axes, EAxis.TurnY, s.TurnY);
                return;
            }

            // Aim is set directly and mouse deltas are zeroed, so the turn can't drift or get scaled wrong.
            SetAxis(axes, EAxis.TurnX, 0f);
            SetAxis(axes, EAxis.TurnY, 0f);
            SetAxis(axes, EAxis.LookX, 0f);
            SetAxis(axes, EAxis.LookY, 0f);
            mc.Rotation = new Vector2(s.Yaw, s.Pitch);

            if (commands == null)
            {
                return;
            }
            float now = UnityEngine.Time.unscaledTime;
            bool wantSprint = s.Has(PlayerMovementScript.Sample.FlagSprint);
            if (wantSprint != mc.IsSprintEnabled && now >= _nextSprintCommand)
            {
                _nextSprintCommand = now + CommandCooldown;
                commands.Add(wantSprint ? ECommand.ToggleSprinting : ECommand.EndSprinting);
            }
            bool wantProne = s.Has(PlayerMovementScript.Sample.FlagProne);
            if (wantProne != mc.IsInPronePose && now >= _nextPoseCommand)
            {
                _nextPoseCommand = now + CommandCooldown;
                commands.Add(ECommand.ToggleProne);
            }
            else if (!wantProne && !mc.IsInPronePose && Mathf.Abs(mc.PoseLevel - s.Pose) > 0.05f)
            {
                mc.SetPoseLevel(s.Pose);
            }
            if (s.Has(PlayerMovementScript.Sample.FlagJump))
            {
                commands.Add(ECommand.Jump);
            }
        }

        // Bots have no keyboard or mouse. A frame becomes a short walk toward where the keys point, relative to the aim.
        // Only BotOwner calls that FightDirector already makes are used. Facing is left to the bot AI.
        public void ApplyBot(BotOwner bot, PlayerMovementScript.Sample s)
        {
            if (bot == null || bot.IsDead || bot.GetPlayer == null)
            {
                return;
            }
            Vector3 keys = new Vector3(s.MoveX, 0f, s.MoveY);
            if (keys.sqrMagnitude < 0.01f)
            {
                bot.StopMove();
                return;
            }
            bot.SetPose(Mathf.Clamp01(s.Pose));
            bot.Sprint(s.Has(PlayerMovementScript.Sample.FlagSprint), false);
            if (UnityEngine.Time.time < _nextBotMove)
            {
                return;
            }
            _nextBotMove = UnityEngine.Time.time + 0.4f;
            Vector3 world = Quaternion.Euler(0f, s.Yaw, 0f) * keys.normalized;
            bot.GoToPoint(bot.Position + world * 3f, false, 0.5f, false, true, false, false, true);
        }

        private static float Axis(float[] axes, EAxis axis)
        {
            int i = (int)axis;
            return axes != null && i >= 0 && i < axes.Length ? axes[i] : 0f;
        }

        private static void SetAxis(float[] axes, EAxis axis, float value)
        {
            int i = (int)axis;
            if (axes != null && i >= 0 && i < axes.Length)
            {
                axes[i] = value;
            }
        }
    }
}
