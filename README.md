# Trailer

A photo and video studio for **SPT 4.1**.

Freeze or film a live raid, fly the camera, build editable spline paths, record camera moves, animate characters, and capture montage-ready video.

## What you can do

- Freeze the raid
- Fly the camera anywhere, live or frozen
- Build and edit camera paths
- Record a hand-flown camera move or play it back
- Animate the camera and characters on a timeline
- Pose characters
- Change clothes and gear
- Add bots and script fights with timed orders (walk, sprint, hold, hold fire, crouch, engage)
- Record your own PMC movement and replay it while the camera flies a path
- Start the path, PMC route and fight together with **Action!**, optionally recording MP4
- Change light, time and weather
- Take photos (up to 16K) and record video

## Install

1. Put `Trailer.dll` in `BepInEx/plugins/Trailer/` inside your SPT folder.
2. Start a raid.
3. Press **F10** to open frozen, or **F5** to fly the camera while the raid continues.
4. For MP4 recording, install FFmpeg to `C:\Program Files\FFmpeg\bin` (found automatically), or put `ffmpeg.exe` next to `Trailer.dll`, or set its path in the BepInEx config. FFmpeg is not included in this repository because the Windows build is over 200 MB.

## Keys

| Key | What it does |
|---|---|
| F10 | Open or close frozen Trailer |
| F5 | Open a live camera session |
| F6 / F7 / F8 | Detach / slow motion / add a path keyframe |
| F2 / F3 | Record or replay a hand-flown camera move |
| Ctrl+F12 | Record an MP4 |
| P | Take a photo |
| F11 | Hide or show the menu |
| Ctrl+G | Open the gallery |

You can change every key in Trailer under **FRAME > Interface > Keybinds**.

## Something broke?

Go to the **DEBUG** tab, press **Copy report**, and send it together with `BepInEx/LogOutput.log`.

## For developers

Copy the game's DLLs from your SPT folder into `src/References/` (see `Trailer.csproj` for the list), then run:

```bash
dotnet build src/Trailer.csproj -c Release
```

The mod builds `Trailer.dll`. The plugin identifier is `com.marqed.trailer`, and saved content lives in `<SPT>/Trailer/`.

## Licence

Licensed under [AGPL-3.0](LICENSE).

## Credits

- CD Projekt Red (UI layout)
- Dnc4r/Sage
- psiberx
