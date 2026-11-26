using System;
using System.Collections.Generic;
using EFT;
using Trailer.Core;
using UnityEngine;

// Hides weapons held by the PMC and bots (and the PMC copy weapon) so photos can flex empty hands.
namespace Trailer.Actors
{
    // Remembers each renderer's old forceRenderingOff so it goes back exactly as it was.
    internal sealed class WeaponHider
    {
        private readonly HashSet<Renderer> _hidden = new HashSet<Renderer>();
        private RestoreHandle _handle;
        private float _nextSweep;
        private bool _lastHidePmc;
        private bool _lastHidePmcWhileCamera;
        private bool _lastHideBots;

        public bool HidePmc { get; set; }
        public bool HidePmcWhileCamera { get; set; }
        public bool HideBots { get; set; }
        public Func<GameObject> PmcCopyWeapon { get; set; }

        // Sweeps twice a second (not every frame) because walking all player renderers is a costly play.
        public void Tick(Player mainPlayer, RestoreStack stack)
        {
            if (HidePmc != _lastHidePmc || HidePmcWhileCamera != _lastHidePmcWhileCamera || HideBots != _lastHideBots)
            {
                _nextSweep = 0f;
                _lastHidePmc = HidePmc;
                _lastHidePmcWhileCamera = HidePmcWhileCamera;
                _lastHideBots = HideBots;
            }

            bool hidePmc = HidePmc || HidePmcWhileCamera;
            if (!hidePmc && !HideBots)
            {
                if (_hidden.Count > 0)
                {
                    RestoreAll();
                // Registers a restore callback so weapons come back if the photo mode gets torn down.
                // Insurance.
                }
                return;
            }
            if (_handle == null || _handle.Done)
            {
                _handle = stack.Push("hide weapons in hands", RestoreAll);
            }
            if (Time.unscaledTime < _nextSweep)
            {
                return;
            }
            _nextSweep = Time.unscaledTime + 0.5f;
            // Calls which renderers should be hidden now, and un-hides ones that no longer qualify.
            Sweep(mainPlayer, hidePmc);
        }

        private void Sweep(Player mainPlayer, bool hidePmc)
        {
            var want = new HashSet<Renderer>();
            GameWorld world = GameContext.World;
            if (world != null)
            {
                foreach (Player p in world.AllAlivePlayersList)
                {
                    if (p == null)
                    {
                        continue;
                    }
                    bool isPmc = p == mainPlayer || p.IsYourPlayer;
                    if (isPmc ? !hidePmc : !HideBots)
                    {
                        continue;
                    }
                    GameObject held = null;
                    try
                    {
                        held = p.HandsController?.ControllerGameObject;
                    }
                    catch (Exception ex)
                    {
                        PhotoLog.WarnOnce("hideweapon", "Weapon hider: hands controller not readable: " + ex.Message);
                    }
                    if (held == null)
                    {
                        continue;
                    }
                    foreach (Renderer r in held.GetComponentsInChildren<Renderer>(true))
                    {
                        want.Add(r);
                    }
                }
            }
            if (HidePmc)
            {
                GameObject copy = null;
                try
                {
                    copy = PmcCopyWeapon?.Invoke();
                }
                catch (Exception ex)
                {
                    PhotoLog.WarnOnce("hideweapon-copy", "Weapon hider: PMC copy weapon not readable: " + ex.Message);
                }
                if (copy != null)
                {
                    foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true))
                    {
                        want.Add(r);
                    }
                }
            }
            var back = new List<Renderer>();
            foreach (Renderer r in _hidden)
            {
                if (r == null || !want.Contains(r))
                {
                    back.Add(r);
                }
            }
            foreach (Renderer r in back)
            {
                RenderHide.Renderers.Release(r);
                _hidden.Remove(r);
            }
            foreach (Renderer r in want)
            {
                if (_hidden.Add(r))
                {
                    RenderHide.Renderers.Hide(r);
                }
            }
        }

        public void RestoreAll()
        {
            foreach (Renderer r in _hidden)
            {
                RenderHide.Renderers.Release(r);
            }
            _hidden.Clear();
            _handle?.Dismiss();
            _handle = null;
            _nextSweep = 0f;
        }

        public void ResetSession()
        {
            _hidden.Clear();
            // Every hide was released when the session stack unwound, so anything left is stale.
            RenderHide.Renderers.Clear();
            _handle = null;
            HidePmc = false;
            HidePmcWhileCamera = false;
            HideBots = false;
            _lastHidePmc = false;
            _lastHidePmcWhileCamera = false;
            _lastHideBots = false;
            _nextSweep = 0f;
        }
    }
}
