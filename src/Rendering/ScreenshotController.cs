using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using System.Linq;
using System.Threading.Tasks;
using Trailer.Actors;
using Trailer.Camera;
using Trailer.Core;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

// Takes the shot, encodes and saves it as PNG plus an optional JSON sidecar of camera and actor info.
// Highlight secured.
namespace Trailer.Rendering
{
    // Capture is a coroutine: plain screen grabs go direct, anything bigger goes through HiResRenderer.
    internal sealed class ScreenshotController
    {
        private int _sequence;

        public bool Capturing { get; private set; }
        public string LastPath { get; private set; }
        public string LastError { get; private set; }

        public static string Directory => Path.Combine(TrailerPlugin.DataRoot, "Screenshots");

        public bool ExternalCapture { get; set; }

        // ExternalCapture blocks this when another renderer (e.g. DoF) is already capturing. No double
        // peeking.
        public IEnumerator Capture(PhotoCameraController camera, ActorManager actors, OverlayController overlays, PhotoDecor decor = null)
        {
            if (Capturing || ExternalCapture)
            {
                yield break;
            }
            Capturing = true;
            LastError = null;
            HiResRenderer.Request request = CurrentRequest();

            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            bool screen = request.Resolution == CaptureResolution.Screen && request.Supersample <= 1 && !request.Transparent;
            var renderer = new HiResRenderer();
            IEnumerator render = screen ? null : renderer.Render(camera, actors, request);
            _renderer = renderer;
            while (render != null)
            {
                // Steps the render enumerator by hand so an exception can be caught (yield cannot sit inside try/catch).
                // Big brain angle.
                object step;
                try
                {
                    if (!render.MoveNext())
                    {
                        break;
                    }
                    step = render.Current;
                }
                catch (Exception ex)
                {
                    LastError = "High-res render failed: " + ex.Message;
                    PhotoLog.Error("High-res render failed: " + ex);
                    _renderer = null;
                    Capturing = false;
                    yield break;
                }
                yield return step;
            }
            try
            {
                if (screen)
                {
                    Save(ScreenCapture.CaptureScreenshotAsTexture(), camera, actors, overlays, null);
                }
                else if (renderer.Result == null)
                {
                    LastError = "High-res render failed: " + (renderer.Error ?? "unknown error");
                }
                else
                {
                    Save(renderer.Result, camera, actors, request.Transparent ? null : overlays, renderer.Info, request.Transparent, renderer.WasComposite && !request.Transparent ? decor : null);
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                PhotoLog.Error("Photo failed: " + ex);
            }
            // Wait for the background file write so LastPath and LastError are locked in before returning.
            Task pending = _pendingWrite;
            while (pending != null && !pending.IsCompleted)
            {
                yield return null;
            }
            _pendingWrite = null;
            if (_pendingError != null)
            {
                LastError = _pendingError;
                LastPath = null;
                _pendingError = null;
            }
            if (LastError != null)
            {
                PhotoLog.Warn("Photo failed: " + LastError);
            }
            _renderer = null;
            Capturing = false;
        }

        private HiResRenderer _renderer;

        public bool DecorOnScreen => !Capturing || _renderer == null || !_renderer.ScreenIsComposite;

        private Task _pendingWrite;
        private volatile string _pendingError;

        public static HiResRenderer.Request CurrentRequest()
        {
            return new HiResRenderer.Request
            {
                Resolution = TrailerConfig.PhotoResolution.Value,
                Supersample = TrailerConfig.PhotoSupersample.Value,
                Transparent = TrailerConfig.TransparentBackground.Value,
                Subjects = TrailerConfig.CutoutSubjects.Value,
                KeepScene = TrailerConfig.CutoutKeepScene.Value
            };
        }

        // Applies decor and overlays in the frame region, crops, then encodes and writes the file. Full
        // combo.
        public string Save(Texture2D texture, PhotoCameraController camera, ActorManager actors, OverlayController overlays, Dictionary<string, object> extra, bool transparent = false, PhotoDecor decor = null)
        {
            try
            {
                RectInt region = CompositionOverlay.FrameRect(texture.width, texture.height, TrailerConfig.FrameAspectRatio.Value);
                if (decor != null && decor.Active)
                {
                    try
                    {
                        decor.Bake(texture, region);
                    }
                    catch (Exception ex)
                    {
                        PhotoLog.Warn("Decorations left out of the photo: " + ex.Message);
                    }
                }
                overlays?.Composite(texture, region);
                texture = CropToFrame(texture);
                if (!transparent)
                {
                    texture = Opaque(texture);
                }
                System.IO.Directory.CreateDirectory(Directory);
                string path = NextPath();
                int width = texture.width;
                int height = texture.height;
                bool rawOk = texture.format == TextureFormat.RGBA32 || texture.format == TextureFormat.RGB24;
                byte[] png = null;
                // Large images use the cracked array PNG encoder, falling back to EncodeToPNG if it whiffs.
                if ((long)width * height > AsyncEncodePixels && rawOk)
                {
                    GraphicsFormat format = texture.format == TextureFormat.RGBA32 ? GraphicsFormat.R8G8B8A8_UNorm : GraphicsFormat.R8G8B8_UNorm;
                    byte[] raw = texture.GetRawTextureData();
                    try
                    {
                        png = ImageConversion.EncodeArrayToPNG(raw, format, (uint)width, (uint)height);
                    }
                    catch (Exception ex)
                    {
                        PhotoLog.Warn($"PNG array encode failed ({format}), using the texture encoder: {ex.Message}");
                    }
                }
                if (png == null)
                {
                    png = texture.EncodeToPNG();
                }
                if (png == null || png.Length == 0)
                {
                    throw new InvalidOperationException($"could not save the {width}x{height} image as PNG.");
                }
                byte[] bytes = png;
                PhotoLog.Info($"Screenshot {width}x{height} encoded ({bytes.Length / 1048576f:0.0} MB), writing: {path}");
                _pendingError = null;
                // File write runs on a background task; errors get comms'd back through _pendingError.
                _pendingWrite = Task.Run(() =>
                {
                    try
                    {
                        File.WriteAllBytes(path, bytes);
                        PhotoLog.Info("Screenshot written: " + path);
                    }
                    catch (Exception ex)
                    {
                        _pendingError = "writing the file failed: " + ex.Message;
                        PhotoLog.Error("Writing " + path + " failed: " + ex);
                    }
                });
                LastPath = path;

                if (TrailerConfig.WriteSidecar.Value)
                {
                    WriteSidecar(Path.ChangeExtension(path, ".json"), camera, actors, width, height, extra);
                }
                return path;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                PhotoLog.Error("Screenshot failed: " + ex);
                return null;
            }
            finally
            {
                if (texture != null)
                {
                    UnityEngine.Object.Destroy(texture);
                }
            }
        }

        private const long AsyncEncodePixels = 3840L * 2160L;

        // Crops to the chosen aspect with sweaty raw byte copies when the format allows, else falls back to
        // GetPixels.
        private static Texture2D CropToFrame(Texture2D source)
        {
            FrameAspect aspect = TrailerConfig.FrameAspectRatio.Value;
            if (!TrailerConfig.CropToFrame.Value || aspect == FrameAspect.Native)
            {
                return source;
            }
            RectInt r = CompositionOverlay.FrameRect(source.width, source.height, aspect);
            if (r.width == source.width && r.height == source.height)
            {
                return source;
            }
            int bpp = source.format == TextureFormat.RGBA32 ? 4 : source.format == TextureFormat.RGB24 ? 3 : 0;
            if (bpp == 0)
            {
                var plain = new Texture2D(r.width, r.height, TextureFormat.RGB24, false);
                plain.SetPixels(source.GetPixels(r.x, r.y, r.width, r.height));
                plain.Apply();
                UnityEngine.Object.Destroy(source);
                return plain;
            }
            var cropped = new Texture2D(r.width, r.height, source.format, false);
            NativeArray<byte> src = source.GetRawTextureData<byte>();
            NativeArray<byte> dst = cropped.GetRawTextureData<byte>();
            for (int y = 0; y < r.height; y++)
            {
                NativeArray<byte>.Copy(src, ((r.y + y) * source.width + r.x) * bpp, dst, y * r.width * bpp, r.width * bpp);
            }
            cropped.Apply(false);
            UnityEngine.Object.Destroy(source);
            return cropped;
        }

        // Drops alpha by converting to RGB24 unless you called for a transparent photo.
        private static Texture2D Opaque(Texture2D source)
        {
            if (source.format == TextureFormat.RGB24)
            {
                return source;
            }
            var opaque = new Texture2D(source.width, source.height, TextureFormat.RGB24, false);
            opaque.SetPixels32(source.GetPixels32());
            opaque.Apply();
            UnityEngine.Object.Destroy(source);
            return opaque;
        }

        // Next free numbered file name for this timestamp and map, no overlap.
        private string NextPath()
        {
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string map = Sanitize(GameContext.MapDisplayName);
            string path;
            do
            {
                _sequence++;
                path = Path.Combine(Directory, $"Trailer_{stamp}_{map}_{_sequence:000}.png");
            }
            while (File.Exists(path));
            return path;
        }

        private static void WriteSidecar(string path, PhotoCameraController camera, ActorManager actors, int width, int height, Dictionary<string, object> extra)
        {
            UnityEngine.Camera cam = camera.Camera;
            Transform t = cam != null ? cam.transform : null;
            var data = new Dictionary<string, object>
            {
                ["mod"] = TrailerPlugin.Name + " " + TrailerPlugin.Version,
                ["timestampLocal"] = DateTime.Now.ToString("o"),
                ["map"] = GameContext.MapDisplayName,
                ["locationId"] = GameContext.LocationId,
                ["resolution"] = new[] { width, height },
                ["frameAspect"] = CompositionOverlay.AspectNames[(int)TrailerConfig.FrameAspectRatio.Value],
                ["croppedToFrame"] = TrailerConfig.CropToFrame.Value && TrailerConfig.FrameAspectRatio.Value != FrameAspect.Native,
                ["camera"] = new Dictionary<string, object>
                {
                    ["mode"] = camera.Mode.ToString(),
                    ["position"] = t != null ? new[] { t.position.x, t.position.y, t.position.z } : null,
                    ["rotationEuler"] = t != null ? new[] { t.eulerAngles.x, t.eulerAngles.y, t.eulerAngles.z } : null,
                    ["fov"] = cam != null ? cam.fieldOfView : 0f,
                    ["nearClip"] = cam != null ? cam.nearClipPlane : 0f,
                    ["farClip"] = cam != null ? cam.farClipPlane : 0f,
                    ["distanceFromAnchor"] = camera.DistanceFromAnchor
                },
                ["actors"] = actors == null ? null : actors.Actors.Select(a => new Dictionary<string, object>
                {
                    ["name"] = a.Name,
                    ["info"] = a.Info,
                    ["isPmc"] = a.IsPmc,
                    ["visible"] = a.Visible,
                    ["position"] = a.Root != null ? new[] { a.Root.position.x, a.Root.position.y, a.Root.position.z } : null,
                    ["yaw"] = a.Root != null ? a.Root.eulerAngles.y : 0f,
                    ["gearRackPose"] = a.CurrentPose?.PoseName,
                    ["poseDisplayName"] = a.CurrentPose?.DisplayName,
                    ["normalizedTime"] = a.NormalizedTime,
                    ["lookAtCamera"] = a.LookAtCamera,
                    ["inHandsWeaponVisible"] = a.WeaponVisible
                }).ToList()
            };
            if (extra != null)
            {
                foreach (KeyValuePair<string, object> kv in extra)
                {
                    data[kv.Key] = kv.Value;
                }
            }
            File.WriteAllText(path, JsonConvert.SerializeObject(data, Formatting.Indented));
        }

        private static string Sanitize(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                s = s.Replace(c, '_');
            }
            return s.Replace(' ', '_');
        }
    }
}
