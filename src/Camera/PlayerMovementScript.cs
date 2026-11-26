using System.Collections.Generic;
using UnityEngine;

// Records PMC movement input (not positions) and runs it back so the route can be replayed. Each sample is one frame of
// keyboard and mouse intent: move keys, where the camera looks, lean, stance, sprint and jump.
namespace Trailer.Camera
{
    // Storing inputs keeps replay running on the game's own movement, starting from a saved pose.
    internal sealed class PlayerMovementScript
    {
        internal struct Sample
        {
            public float Time;
            public float MoveX;
            public float MoveY;
            public float TurnX;
            public float TurnY;
            // Absolute look direction in degrees. Recording the aim itself (not mouse deltas) keeps turns pixel perfect on
            // replay.
            public float Yaw;
            public float Pitch;
            public float Lean;
            // Crouch level, 1 is standing tall.
            public float Pose;
            public int Flags;

            // Flags bits. Look says Yaw and Pitch are valid, so old-patch routes saved before they existed
            // still load.
            public const int FlagSprint = 1;
            public const int FlagJump = 2;
            public const int FlagProne = 4;
            public const int FlagLook = 8;

            public bool Has(int flag) => (Flags & flag) != 0;
        }

        // Input is sampled at 30 Hz to keep routes small. Lean.
        private const float SampleInterval = 1f / 30f;
        private const float MinimumDuration = 0.1f;
        private readonly List<Sample> _samples = new List<Sample>();
        private float _recordTime;
        private float _playTime;
        private float _lastSampleTime;
        private Sample _lastInput;
        // A jump pressed between two samples is held until the next sample is written.
        private bool _jumpLatch;
        // Last sample index handed out, so each jump fires once even when playback frames repeat a sample. No
        // spam.
        private int _lastPlayIndex = -1;

        public bool Recording { get; private set; }
        public bool Playing { get; private set; }
        public bool LoopBack { get; set; }
        public Vector3 StartPosition { get; private set; }
        public Quaternion StartRotation { get; private set; }
        public string MapId { get; private set; }
        public int SampleCount => _samples.Count;
        public float Duration => _samples.Count > 0 ? _samples[_samples.Count - 1].Time : 0f;
        public bool CanPlay => !Recording && _samples.Count >= 2 && Duration >= MinimumDuration;
        public float PlayTime => _playTime;
        public IReadOnlyList<Sample> Samples => _samples;

        public void Clear()
        {
            StopPlayback();
            Recording = false;
            _samples.Clear();
            _recordTime = 0f;
            _lastSampleTime = 0f;
            _lastInput = default(Sample);
            _jumpLatch = false;
            MapId = null;
        }

        // Loads saved samples, dropping any whose time doesn't strictly increase.
        public void Load(Vector3 position, Quaternion rotation, string mapId, IEnumerable<Sample> samples)
        {
            Clear();
            StartPosition = position;
            StartRotation = rotation;
            MapId = mapId;
            float last = -1f;
            foreach (Sample s in samples)
            {
                if (s.Time <= last)
                {
                    continue;
                }
                _samples.Add(s);
                last = s.Time;
            }
        }

        public void Begin(Vector3 position, Quaternion rotation, string mapId)
        {
            StopPlayback();
            _samples.Clear();
            _recordTime = 0f;
            _lastSampleTime = 0f;
            _lastInput = default(Sample);
            _jumpLatch = false;
            StartPosition = position;
            StartRotation = rotation;
            MapId = mapId;
            Recording = true;
            _samples.Add(new Sample { Time = 0f });
        }

        // Axes-only overload, kept for the simple tests. It carries no look direction. Aimless.
        public void Record(float dt, float moveX, float moveY, float turnX, float turnY)
        {
            Record(dt, new Sample { MoveX = moveX, MoveY = moveY, TurnX = turnX, TurnY = turnY });
        }

        public void Record(float dt, Sample input)
        {
            if (!Recording)
            {
                return;
            }

            _recordTime += Mathf.Max(0f, dt);
            input.MoveX = Mathf.Clamp(input.MoveX, -1f, 1f);
            input.MoveY = Mathf.Clamp(input.MoveY, -1f, 1f);
            input.Lean = Mathf.Clamp(input.Lean, -1f, 1f);
            if (input.Has(Sample.FlagJump))
            {
                _jumpLatch = true;
            }
            _lastInput = input;
            if (_recordTime - _lastSampleTime >= SampleInterval)
            {
                AddSample(_recordTime, _lastInput);
            }
        }

        // Writes the final input, then a zeroed sample so the character stops at the end. GG.
        public void End()
        {
            if (!Recording)
            {
                return;
            }

            AddSample(_recordTime, _lastInput);
            // The first sample is written before any input exists, so give it the first real aim and stance.
            // Otherwise replay would whiff by swinging from zero to the real aim during the first sample
            // interval.
            if (_samples.Count > 1)
            {
                Sample first = _samples[0];
                Sample second = _samples[1];
                first.Yaw = second.Yaw;
                first.Pitch = second.Pitch;
                first.Pose = second.Pose;
                first.Flags = second.Flags & ~Sample.FlagJump;
                _samples[0] = first;
            }
            // The stop sample keeps the last aim and stance so the body doesn't snap when the route ends.
            Sample stop = _lastInput;
            stop.MoveX = 0f;
            stop.MoveY = 0f;
            stop.TurnX = 0f;
            stop.TurnY = 0f;
            stop.Lean = 0f;
            stop.Flags &= ~(Sample.FlagJump | Sample.FlagSprint);
            AddSample(_recordTime + SampleInterval, stop);
            Recording = false;
        }

        public bool Play()
        {
            if (!CanPlay)
            {
                return false;
            }

            _playTime = 0f;
            _lastPlayIndex = -1;
            Playing = true;
            return true;
        }

        public void StopPlayback()
        {
            Playing = false;
            _playTime = 0f;
            _lastPlayIndex = -1;
        }

        // returnToStart tells the caller the route finished, so it can reset the body to the start pose. Run
        // it back.
        public bool TryGetPlaybackInput(float dt, out Sample sample, out bool returnToStart)
        {
            sample = default(Sample);
            returnToStart = false;
            if (!Playing)
            {
                return false;
            }

            float duration = Duration;
            _playTime += Mathf.Max(0f, dt);
            if (_playTime >= duration)
            {
                returnToStart = true;
                if (LoopBack)
                {
                    _playTime %= duration;
                    _lastPlayIndex = -1;
                }
                else
                {
                    Playing = false;
                    _playTime = duration;
                    return true;
                }
            }

            // Binary search to snipe the sample just after the playback time, then lerp the inputs.
            int lo = 0;
            int hi = _samples.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_samples[mid].Time < _playTime)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            hi = lo;
            if (hi <= 0)
            {
                sample = _samples[0];
                sample.Flags = TakeJumps(0, sample.Flags);
                return true;
            }

            Sample a = _samples[hi - 1];
            Sample b = _samples[hi];
            float span = b.Time - a.Time;
            float t = span > 1e-6f ? Mathf.Clamp01((_playTime - a.Time) / span) : 0f;
            sample = new Sample
            {
                Time = _playTime,
                MoveX = Mathf.Lerp(a.MoveX, b.MoveX, t),
                MoveY = Mathf.Lerp(a.MoveY, b.MoveY, t),
                TurnX = Mathf.Lerp(a.TurnX, b.TurnX, t),
                TurnY = Mathf.Lerp(a.TurnY, b.TurnY, t),
                // Angles wrap at 360, so lerp them the short way round. Ez.
                Yaw = Mathf.LerpAngle(a.Yaw, b.Yaw, t),
                Pitch = Mathf.Lerp(a.Pitch, b.Pitch, t),
                Lean = Mathf.Lerp(a.Lean, b.Lean, t),
                Pose = Mathf.Lerp(a.Pose, b.Pose, t),
                Flags = TakeJumps(hi - 1, a.Flags)
            };
            return true;
        }

        // Keeps sprint, prone and look from the current sample; Jump is set once for any jump sample passed since last call.
        // No double dip.
        private int TakeJumps(int index, int flags)
        {
            bool jump = false;
            for (int i = _lastPlayIndex + 1; i <= index; i++)
            {
                if (_samples[i].Has(Sample.FlagJump))
                {
                    jump = true;
                }
            }
            _lastPlayIndex = Mathf.Max(_lastPlayIndex, index);
            flags &= ~Sample.FlagJump;
            return jump ? flags | Sample.FlagJump : flags;
        }

        // A sample at the same or earlier time subs out the last one to keep times increasing.
        private void AddSample(float time, Sample input)
        {
            input.Time = time;
            if (_jumpLatch)
            {
                input.Flags |= Sample.FlagJump;
                _jumpLatch = false;
            }
            if (_samples.Count > 0 && time <= _samples[_samples.Count - 1].Time)
            {
                _samples[_samples.Count - 1] = input;
            }
            else
            {
                _samples.Add(input);
            }
            _lastSampleTime = time;
        }
    }
}
