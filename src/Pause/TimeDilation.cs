using System;
using EFT;
using Trailer.Core;
using UnityEngine;

// Slow motion by scaling Time.timeScale and fixedDeltaTime, with an undo on the RestoreStack. Montage mode.
namespace Trailer.Pause
{
    // timeScale is left alone while the world is frozen so the freeze (0) wins. Freeze diff.
    internal sealed class TimeDilation
    {
        private float _originalFixedDelta = -1f;
        private RestoreHandle _handle;
        // Time scale to put back once the freeze ends, when slow motion was turned off while frozen.
        private float _scaleAfterFreeze = -1f;

        public bool Active => _handle != null && !_handle.Done;
        public float Scale { get; private set; } = 1f;
        public TimeSpan ClockCompensation { get; private set; }

        // First call saves the originals and registers the restore; later calls just change the scale. Ez.
        public void Set(float scale, float baseScale, RestoreStack stack)
        {
            scale = Mathf.Clamp(scale, 0.01f, 1f);
            if (!Active)
            {
                if (Mathf.Approximately(scale, 1f))
                {
                    return;
                }
                float previousScale = baseScale;
                _originalFixedDelta = Time.fixedDeltaTime;
                float originalFixed = _originalFixedDelta;
                _handle = stack.Push("game speed", () =>
                {
                    if (FreezeFlags.WorldTickFrozen)
                    {
                        _scaleAfterFreeze = previousScale;
                    }
                    else
                    {
                        Time.timeScale = previousScale;
                    }
                    Time.fixedDeltaTime = originalFixed;
                    Scale = 1f;
                });
            }

            Scale = scale;
            if (!FreezeFlags.WorldTickFrozen)
            {
                Time.timeScale = scale;
            }
            Time.fixedDeltaTime = _originalFixedDelta * scale;
        }

        // Re-assert the slow-mo scale onto timeScale unless the world is frozen. Stay on it.
        public void Reapply()
        {
            if (FreezeFlags.WorldTickFrozen)
            {
                return;
            }
            if (Active)
            {
                Time.timeScale = Scale;
            }
            else if (_scaleAfterFreeze >= 0f)
            {
                Time.timeScale = _scaleAfterFreeze;
            }
            _scaleAfterFreeze = -1f;
        }

        public void Clear()
        {
            _handle?.Run();
            _handle = null;
            Scale = 1f;
        }

        // Optionally shifts the raid clock by the time lost to slow motion so the raid timer is not nerfed by
        // it.
        public void Tick()
        {
            if (!Active || FreezeFlags.WorldTickFrozen || FreezeFlags.RaidClockHeld || !TrailerConfig.RaidClockFollowsGameSpeed.Value)
            {
                return;
            }
            float lost = Time.unscaledDeltaTime - Time.deltaTime;
            if (lost <= 0f)
            {
                return;
            }
            GameTimer timer = GameContext.Game?.GameTimer;
            if (RaidTimerPause.Shift(timer, TimeSpan.FromSeconds(lost)))
            {
                ClockCompensation += TimeSpan.FromSeconds(lost);
            }
        }
    }
}
