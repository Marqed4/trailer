using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using Trailer.Core;
using UnityEngine;

namespace Trailer.Spawning
{
    /// <summary> Plays a <see cref="FightScript"/> against bots spawned by Trailer. Orders get re-applied every frame after
    /// the bot's own brain has run, so a scripted bot sticks to the script until its next cue. Untested in-game: it only
    /// calls public BotOwner/BotMover APIs, wrapped in try/catch so one failing bot can't break the session. </summary>
    internal sealed class FightDirector
    {
        // Standing orders for one bot; cues change these and Maintain keeps them applied.
        private sealed class Order
        {
            public BotOwner Owner;
            public bool HasDestination;
            public Vector3 Destination;
            public bool Sprint;
            public bool Hold;
            public bool HoldFire;
            public float Pose = 1f;
            public bool PoseSet;
            public float NextMove;
        }

        private readonly Dictionary<BotOwner, Order> _orders = new Dictionary<BotOwner, Order>();
        private int _next;
        private float _lastFailLog;

        public FightScript Script { get; } = new FightScript();
        public bool Playing { get; private set; }
        public float Time { get; private set; }
        public bool Loop { get; set; }
        public string Status { get; private set; } = "";

        // Bots get labelled by name plus nth bot with that name, which is how cues refer to them.
        public static string LabelOf(IReadOnlyList<SpawnedBot> bots, int index)
        {
            string name = bots[index].Name ?? "Bot";
            int ordinal = 1;
            for (int i = 0; i < index; i++)
            {
                if ((bots[i].Name ?? "Bot") == name)
                {
                    ordinal++;
                }
            }
            return $"{name}#{ordinal}";
        }

        public static BotOwner Resolve(IReadOnlyList<SpawnedBot> bots, string label)
        {
            if (string.IsNullOrEmpty(label))
            {
                return null;
            }
            for (int i = 0; i < bots.Count; i++)
            {
                if (LabelOf(bots, i) == label)
                {
                    return bots[i].Owner;
                }
            }
            return null;
        }

        public bool Play(IReadOnlyList<SpawnedBot> bots)
        {
            Stop();
            if (Script.Cues.Count == 0)
            {
                Status = "The fight script has no cues.";
                return false;
            }
            if (bots.Count == 0)
            {
                Status = "Spawn the script's bots first.";
                return false;
            }
            string[] missing = Script.Cues.Select(c => c.Bot).Distinct().Where(b => Resolve(bots, b) == null).ToArray();
            if (missing.Length > 0)
            {
                Status = "Missing bots: " + string.Join(", ", missing) + ". Their cues are skipped.";
            }
            else
            {
                Status = "Playing fight script.";
            }
            Time = 0f;
            _next = 0;
            Playing = true;
            return true;
        }

        public void Stop()
        {
            if (!Playing && _orders.Count == 0)
            {
                return;
            }
            Playing = false;
            foreach (Order o in _orders.Values)
            {
                try
                {
                    if (o.Owner != null && !o.Owner.IsDead && o.HoldFire)
                    {
                        o.Owner.ShootData?.SetCanShootByState(true);
                    }
                }
                catch (Exception ex)
                {
                    PhotoLog.WarnOnce("fight-restore", "Could not restore a scripted bot: " + ex.Message);
                }
            }
            _orders.Clear();
        }

        public void ClearStatus() => Status = "";

        public void ResetSession()
        {
            Stop();
            Script.Cues.Clear();
            Script.Map = null;
            Time = 0f;
            Loop = false;
            Status = "";
        }

        // Fires every cue that's due, then keeps all standing orders applied.
        public void Tick(float dt, IReadOnlyList<SpawnedBot> bots, Player pmc)
        {
            if (!Playing)
            {
                return;
            }

            Time += Mathf.Max(0f, dt);
            while (_next < Script.Cues.Count && Script.Cues[_next].Time <= Time)
            {
                Apply(Script.Cues[_next], bots, pmc);
                _next++;
            }

            foreach (Order o in _orders.Values)
            {
                Maintain(o);
            }

            if (_next >= Script.Cues.Count && Time > Script.Duration + 0.5f)
            {
                if (Loop)
                {
                    Time = 0f;
                    _next = 0;
                }
                else
                {
                    // Cues have all fired; leave the last orders running but stop the clock.
                    Playing = false;
                    Status = "Fight script finished.";
                    _orders.Clear();
                }
            }
        }

        private Order OrderFor(BotOwner owner)
        {
            if (!_orders.TryGetValue(owner, out Order order))
            {
                order = new Order { Owner = owner };
                _orders[owner] = order;
            }
            return order;
        }

        private void Apply(FightCue cue, IReadOnlyList<SpawnedBot> bots, Player pmc)
        {
            BotOwner owner = Resolve(bots, cue.Bot);
            if (owner == null || owner.IsDead)
            {
                return;
            }
            try
            {
                Order o = OrderFor(owner);
                switch (cue.Action)
                {
                    case FightAction.MoveTo:
                    case FightAction.SprintTo:
                        o.Hold = false;
                        o.HasDestination = true;
                        o.Destination = cue.Position;
                        o.Sprint = cue.Action == FightAction.SprintTo;
                        o.NextMove = 0f;
                        break;
                    case FightAction.Hold:
                        o.HasDestination = false;
                        o.Hold = true;
                        owner.StopMove();
                        break;
                    case FightAction.Engage:
                        o.HoldFire = false;
                        o.Hold = false;
                        owner.ShootData?.SetCanShootByState(true);
                        IPlayer target = TargetFor(cue, bots, pmc);
                        if (target != null && owner.BotsGroup != null && !owner.BotsGroup.IsEnemy(target))
                        {
                            owner.BotsGroup.AddEnemy(target, EBotEnemyCause.pmcBossKill);
                        }
                        break;
                    case FightAction.CeaseFire:
                        o.HoldFire = true;
                        break;
                    case FightAction.Crouch:
                        o.Pose = 0.4f;
                        o.PoseSet = true;
                        break;
                    case FightAction.Stand:
                        o.Pose = 1f;
                        o.PoseSet = true;
                        break;
                }
            }
            catch (Exception ex)
            {
                Fail(cue, ex);
            }
        }

        private static IPlayer TargetFor(FightCue cue, IReadOnlyList<SpawnedBot> bots, Player pmc)
        {
            if (string.IsNullOrEmpty(cue.Target))
            {
                return (IPlayer)(object)pmc;
            }
            BotOwner other = Resolve(bots, cue.Target);
            return other != null && !other.IsDead ? (IPlayer)(object)other.GetPlayer : null;
        }

        private void Maintain(Order o)
        {
            BotOwner owner = o.Owner;
            if (owner == null || owner.IsDead || owner.GetPlayer == null)
            {
                return;
            }
            try
            {
                if (o.HoldFire)
                {
                    owner.ShootData?.SetCanShootByState(false);
                }
                if (o.PoseSet)
                {
                    owner.SetPose(o.Pose);
                }
                if (o.Hold)
                {
                    owner.StopMove();
                }
                else if (o.HasDestination)
                {
                    float flat = Vector2.Distance(
                        new Vector2(owner.Position.x, owner.Position.z),
                        new Vector2(o.Destination.x, o.Destination.z));
                    if (flat < 0.6f)
                    {
                        o.HasDestination = false;
                        o.Hold = true;
                        owner.StopMove();
                        return;
                    }
                    if (UnityEngine.Time.time >= o.NextMove)
                    {
                        o.NextMove = UnityEngine.Time.time + 0.4f;
                        owner.GoToPoint(o.Destination, false, 0.5f, false, true, false, false, true);
                    }
                    owner.Sprint(o.Sprint, false);
                }
            }
            catch (Exception ex)
            {
                Fail(null, ex);
            }
        }

        private void Fail(FightCue cue, Exception ex)
        {
            if (UnityEngine.Time.unscaledTime - _lastFailLog < 5f)
            {
                return;
            }
            _lastFailLog = UnityEngine.Time.unscaledTime;
            PhotoLog.Warn($"Fight script: {(cue != null ? cue.Action + " for " + cue.Bot : "order")} failed: {ex.Message}");
        }
    }
}
