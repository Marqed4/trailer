using System;
using Trailer.Actors;
using Trailer.Camera;
using Trailer.UI;
using UnityEngine;

// Minimal self-checking harness for pure logic (no game needed), gg ez: dotnet run --project tests/LogicTests
internal static class Program
{
    private static int _failed;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (!ok) _failed++;
    }

    private static int Main()
    {
        var s = new PlayerMovementScript();
        Check(!s.CanPlay, "empty script cannot play");

        s.Begin(new Vector3(1, 2, 3), Quaternion.identity, "bigmap");
        for (int i = 0; i < 90; i++) s.Record(1f / 60f, 0f, 1f, 0f, 0f); // 1.5 s forward, ez
        s.End();
        Check(s.CanPlay, "recorded script can play");
        Check(s.Duration > 1.4f && s.Duration < 1.7f, "duration is about 1.5s: " + s.Duration);
        Check(s.SampleCount > 30 && s.SampleCount < 60, "samples are throttled to ~30Hz: " + s.SampleCount);

        Check(s.Play(), "Play starts");
        s.TryGetPlaybackInput(0.5f, out var a, out bool ret);
        Check(Math.Abs(a.MoveY - 1f) < 1e-3f && !ret, "mid playback reproduces forward input");
        s.TryGetPlaybackInput(2f, out var b, out ret);
        Check(ret && !s.Playing, "playback ends and requests return to start");

        s.LoopBack = true;
        s.Play();
        s.TryGetPlaybackInput(s.Duration + 0.1f, out _, out ret);
        Check(ret && s.Playing, "loop wraps and keeps playing");

        var copy = new PlayerMovementScript();
        copy.Load(s.StartPosition, s.StartRotation, s.MapId, s.Samples);
        Check(copy.SampleCount == s.SampleCount && copy.MapId == "bigmap" && copy.CanPlay, "Load round-trips samples");
        copy.Clear();
        Check(!copy.CanPlay && copy.SampleCount == 0, "Clear empties the script");

        // Aim, stance and jump are recorded as frames, and a jump fires once even when playback repeats a sample.
        // No double jumps.
        var r = new PlayerMovementScript();
        r.Begin(Vector3.zero, Quaternion.identity, "m");
        for (int i = 0; i < 60; i++)
        {
            var f = new PlayerMovementScript.Sample { MoveY = 1f, Yaw = 350f + i * 0.5f, Pitch = -10f, Pose = 1f, Flags = PlayerMovementScript.Sample.FlagLook | PlayerMovementScript.Sample.FlagSprint };
            if (i == 20) f.Flags |= PlayerMovementScript.Sample.FlagJump;
            r.Record(1f / 60f, f);
        }
        r.End();
        r.Play();
        int jumps = 0;
        PlayerMovementScript.Sample last = default;
        for (int i = 0; i < 120 && r.Playing; i++)
        {
            if (!r.TryGetPlaybackInput(1f / 120f, out last, out _)) break;
            if (last.Has(PlayerMovementScript.Sample.FlagJump)) jumps++;
        }
        Check(jumps == 1, "jump replays exactly once: " + jumps);
        Check(r.Duration > 0.9f && last.Has(PlayerMovementScript.Sample.FlagLook), "aim flag survives playback");
        r.StopPlayback();
        r.Play();
        r.TryGetPlaybackInput(0.5f, out var mid, out _);
        // Yaw runs 350 to 380 across the 1 s recording, so the half way aim is about 365 and never snaps back.
        Check(mid.Yaw > 360f && mid.Yaw < 370f && mid.Has(PlayerMovementScript.Sample.FlagSprint), "yaw interpolates the short way: " + mid.Yaw);
        PanelTests();
        SharedHideTests();


        Console.WriteLine(_failed == 0 ? "ALL PASSED" : _failed + " FAILED");
        return _failed;
    }

    // The menu must stay inside its screen width limit on every screen shape and UI scale.
    private static void PanelTests()
    {
        var screens = new[] { (1920f, 1080f), (2560f, 1440f), (1920f, 1200f), (2560f, 1080f), (3440f, 1440f), (1440f, 1080f), (1280f, 1024f) };
        bool inside = true, poseInside = true;
        foreach ((float w, float h) in screens)
        {
            for (int step = 3; step <= 18; step++)
            {
                float scale = h / 1080f * (step / 10f);
                float vw = w / scale;
                PanelLayout.Panel(vw, out float width, out float fit);
                inside &= width * fit * scale <= w * PanelLayout.MaxScreenFraction + 0.01f && width >= PanelLayout.MinWidth && fit > 0f && fit <= 1f;
                float pose = PanelLayout.Fit(vw * PanelLayout.MaxScreenFraction, 460f);
                poseInside &= 460f * pose * scale <= w * PanelLayout.MaxScreenFraction + 0.01f;
            }
        }
        Check(inside, "panel stays within 35% on every screen and UI scale");
        Check(poseInside, "pose editor stays within 35% on every screen and UI scale");

        PanelLayout.Panel(1920f, out float normal, out float normalScale);
        Check(normal == PanelLayout.MaxWidth && normalScale == 1f, "1080p panel is 672 units at full size: " + normal);

        float full = PanelLayout.PanelHeight(1080f, false, 12, 44f, 70f, 5);
        Check(full == 1000f, "idle panel is full height: " + full);
        float small = PanelLayout.PanelHeight(1080f, true, 12, 44f, 70f, 5);
        Check(small == 598f, "flying panel uses the chosen rows: " + small);
        float allTabs = PanelLayout.PanelHeight(1080f, true, 6, 44f, 70f, 17);
        Check(allTabs >= 17 * PanelLayout.MinRailItem + 70f, "flying panel still fits all 17 tabs: " + allTabs);

        Check(PanelLayout.Columns(400f, 60f, 3, 6f) == 3, "short buttons share one line");
        Check(PanelLayout.Columns(400f, 150f, 4, 6f) == 2, "long buttons wrap to two columns");
        Check(PanelLayout.Columns(100f, 300f, 3, 6f) == 1, "a button never gets zero columns");

        int per = PanelLayout.TilesPerLine(240f, 60f, 12f);
        Check(per == 3 && PanelLayout.Lines(8, per) == 3, "tiles wrap so none are lost: " + per);
        Check(PanelLayout.Lines(0, 3) == 1, "an empty tile row still has one line");

        Check(PanelLayout.Tidy("MONTAGE") == "Montage", "caps title becomes sentence case");
        Check(PanelLayout.Tidy("1. BUILD AND PREVIEW YOUR PATH") == "1. Build and preview your path", "numbered title keeps its number");
        Check(PanelLayout.Tidy("RECORD PMC MOVEMENT") == "Record PMC movement", "acronyms stay upper case");
        Check(PanelLayout.Tidy("Outfit & Gear") == "Outfit & Gear", "mixed case text is untouched");
    }

    private sealed class FakeRenderer
    {
        public bool Off;
    }

    // Two features hiding the same renderer must not undo each other, in any release order.
    private static void SharedHideTests()
    {
        var hide = new SharedHide<FakeRenderer>(r => r.Off, (r, off) => r.Off = off);
        var gun = new FakeRenderer();
        hide.Hide(gun);      // weapon hider
        hide.Hide(gun);      // photo actor hides the source player
        hide.Release(gun);   // weapon hider lets go first
        Check(gun.Off, "renderer stays hidden while another feature still hides it");
        hide.Hide(gun);      // weapon hider hides again
        hide.Release(gun);   // photo actor removed
        hide.Release(gun);   // weapon hider lets go
        Check(!gun.Off && hide.Count == 0, "renderer is visible again after the last release");

        var hat = new FakeRenderer { Off = true };
        hide.Hide(hat);
        hide.Release(hat);
        Check(hat.Off, "a renderer that was hidden before keeps its own value");

        var pooled = new FakeRenderer();
        hide.Hide(pooled);
        hide.Forget(pooled);
        pooled.Off = false;
        hide.Release(pooled);
        Check(!pooled.Off, "a forgotten renderer is not changed by a later release");
    }
}
