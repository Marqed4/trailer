// CAPTURE tab: screenshot options and output size, plus the MP4 recording controls. Clip that.
using System;
using Trailer.Core;
using Trailer.Rendering;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        // Selector labels; mapped to supersample 1, 2 or 4 below. Buff tiers.
        private static readonly string[] SupersampleNames = { "Off", "2x", "4x" };

        private void DrawCapture()
        {
            ScreenshotController shots = _c.Screenshots;
            if (_kit.Action("Take Screenshot", shots.Capturing ? "Capturing" : KeyName(TrailerConfig.ScreenshotKey)))
            {
                _c.TakeScreenshot();
            }
            TrailerConfig.WriteSidecar.Value = _kit.Toggle("JSON Sidecar", TrailerConfig.WriteSidecar.Value);
            TrailerConfig.CropToFrame.Value = _kit.Toggle("Crop Photo To Frame", TrailerConfig.CropToFrame.Value);
            if (_kit.Action("Gallery", KeyName(TrailerConfig.GalleryKey)))
            {
                Gallery.Show();
            }

            _kit.Section("Resolution, Transparency");
            TrailerConfig.PhotoResolution.Value = _kit.Enum("Photo Resolution", TrailerConfig.PhotoResolution.Value, HiResRenderer.ResolutionNames);
            int ss = TrailerConfig.PhotoSupersample.Value;
            int ssIndex = _kit.Selector("Anti-Alias Supersample", SupersampleNames, ss >= 4 ? 2 : ss >= 2 ? 1 : 0);
            TrailerConfig.PhotoSupersample.Value = ssIndex == 2 ? 4 : ssIndex == 1 ? 2 : 1;
            TrailerConfig.TransparentBackground.Value = _kit.Toggle("Transparent Background", TrailerConfig.TransparentBackground.Value);
            // Request built from the current settings, used here to scout output size and show notes.
            HiResRenderer.Request request = ScreenshotController.CurrentRequest();
            if (request.Transparent)
            {
                TrailerConfig.CutoutSubjects.Value = _kit.Enum("Keep", TrailerConfig.CutoutSubjects.Value, new[] { "All Characters", "Photo Characters Only" });
                TrailerConfig.CutoutKeepScene.Value = _kit.Toggle("Keep Scene Shadows", TrailerConfig.CutoutKeepScene.Value);
            }
            Vector2Int outSize = HiResRenderer.OutputSize(request.Resolution);
            bool plain = request.Resolution == CaptureResolution.Screen && request.Supersample <= 1 && !request.Transparent;
            if (plain)
            {
                _kit.Value("Output", $"{outSize.x} x {outSize.y} (screen)");
            }
            else
            {
                int k = HiResRenderer.EffectiveSupersample(request);
                // Big chungus photos are taken as tiles x tiles screen captures (the note below says so).
                int tiles = HiResRenderer.TileCount(outSize.x * k);
                _kit.Value("Output", $"{outSize.x} x {outSize.y}" + (k > 1 ? $", rendered at {k}x" : "") + (tiles > 1 ? $", {tiles * tiles} tiles" : ""));
                _kit.Note(tiles > 1
                    ? $"The photo is made from {tiles * tiles} zoomed-in screen captures, so the screen cycles through them for a few seconds. Keep the scene frozen. Vignette, grain and chromatic aberration are off for tiled photos, or they'd repeat in every tile."
                    : "The screen is captured and scaled to this size.");
                if (_c.Decor.Active && request.Transparent)
                {
                    _kit.Note("Text, border and mask decorations are left out of transparent photos.");
                }
            }
            if (request.Transparent)
            {
                _kit.Note(request.KeepScene
                    ? "Characters keep the scene's shadows and reflections. Anything in front of them also shows in the cutout, so keep the view clear."
                    : "Only the characters are shown, so nothing blocks them, but shadows from the scene are gone too. Frames and stickers are left out of transparent photos.");
            }
            _kit.Value("Last Photo", string.IsNullOrEmpty(shots.LastPath) ? "None" : System.IO.Path.GetFileName(shots.LastPath));
            if (!string.IsNullOrEmpty(shots.LastError))
            {
                _kit.Note("Error: " + shots.LastError);
            }
            _kit.Note("Saved to " + ScreenshotController.Directory + ". The UI, grid and path visuals are hidden in the photo.");
        }

        // Not a tab of its own: gets called in from PathsTab.cs.
        private void DrawVideoRecording()
        {
            _kit.Section("4. RECORD MP4");
            VideoRecorder video = _c.Video;
            string ffmpeg = VideoRecorder.FindFfmpeg();
            _kit.Value("FFmpeg", ffmpeg == null ? "Not found" : System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(ffmpeg)) + "\\ffmpeg.exe");
            bool busy = video.Recording || video.Finishing;
            if (_kit.Action("Record MP4", video.Recording ? "Stop" : (video.Finishing ? "Finishing" : KeyName(TrailerConfig.VideoRecordKey))))
            {
                if (!video.Finishing)
                {
                    _c.ToggleVideo();
                }
            }
            if (!busy && _kit.Action("Record Path + MP4", "Start"))
            {
                if (!_c.Path.CanPlay)
                {
                    _c.LastMessage = "Add at least two keyframes before recording a path.";
                }
                else
                {
                    _c.ToggleVideo();
                    if (video.Recording)
                    {
                        _c.PlayPath();
                        _c.LastMessage = $"Recording path to MP4. Press {TrailerConfig.VideoRecordKey.Value} to stop.";
                    }
                }
            }
            if (!busy)
            {
                video.FrameRateIndex = _kit.Selector("Video Frame Rate", Array.ConvertAll(VideoRecorder.FrameRates, f => f + " fps"), video.FrameRateIndex);
                video.ResolutionIndex = _kit.Selector("Video Resolution", VideoRecorder.Resolutions, video.ResolutionIndex);
                // Slider is flipped (51 - value) so the right end means higher quality. Reverse tech.
                video.Quality = 51 - _kit.IntSlider("Video Quality", 51 - video.Quality, 18, 51);
                video.SpeedIndex = _kit.Selector("Encoding Speed", VideoRecorder.Speeds, video.SpeedIndex);
                video.Audio = _kit.Toggle("Record Game Audio", video.Audio);
                video.FlipVertical = _kit.Toggle("Flip Vertically", video.FlipVertical);
            }
            _kit.Value("Video", video.Status);
            _kit.Note("Use Record Path + MP4 to start a path and recording together. Use Record MP4 to film a move you fly by hand. The menu hides while recording. "
                      + $"Press {KeyName(TrailerConfig.VideoRecordKey)} again to stop. "
                      + "For smooth video, the game clock follows the video frame rate, so the game may run slower while recording. "
                      + "Game audio is recorded in sync, but the speakers are silent while recording. "
                      + (ffmpeg == null ? "FFmpeg isn't included. Download ffmpeg.exe (e.g. a Windows build from gyan.dev) and put it in " + System.IO.Path.GetDirectoryName(VideoRecorder.PluginFfmpeg) + ". " : "")
                      + "Videos: " + VideoRecorder.Directory + ". If the video comes out upside down, turn off Flip Vertically.");
        }
    }
}
