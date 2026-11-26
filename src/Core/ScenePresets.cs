using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Trailer.Camera;
using Trailer.Lighting;
using Trailer.Rendering;
using UnityEngine;

// Scene presets: capture the current shot settings to json and slap them back on later.

namespace Trailer.Core
{
    // Serialized preset. Zero values often mean 'not saved', so Apply keeps the current value for those. No
    // accidental nerfs.
    internal sealed class ScenePresetFile
    {
        public int Version = 1;
        public string SavedOnMap;
        public string SavedAt;

        public Dictionary<string, float> Effects = new Dictionary<string, float>();
        public string Filter;
        public bool DofEnabled;
        public int DofMode;
        public float DofFocus;
        public float DofAperture;
        public float DofFocalSize;
        public float DofMaxBlur;
        public string FrameAspect;
        public bool CropToFrame;
        public string Guide;

        // Null when time of day was not overridden, so loading leaves the raid time alone. Hands off.
        public float? Hour;
        // Memorize the order, it matches Weather.Set: clouds, fog, rain, lightning, ... and the last entry is
        // rounded to an int.
        public float[] Weather;

        public List<DecorText> Texts = new List<DecorText>();
        public int Border;
        public float BorderWidth;
        public int BorderColor;
        public int Mask;
        public float MaskSize;
        public float MaskSoftness;
        public int MaskColor;
        public float MaskOpacity;
        public float MaskCorner;

        public bool FlashEnabled;
        public float FlashIntensity;
        public float FlashRange;
        public float FlashAngle;
        public float FlashWarmth;

        public float[] CameraPosition;
        public float CameraYaw;
        public float CameraPitch;
        public float CameraRoll;
        public float CameraFov;
        public LightRigFile Lights;
    }

    // Saves and loads the drip of a shot (effects, DOF, frame, time, weather, decor, flash, optional camera and lights).
    internal static class ScenePresets
    {
        public static string Directory => Path.Combine(TrailerPlugin.DataRoot, "Presets");

        public static string[] List()
        {
            if (!System.IO.Directory.Exists(Directory))
            {
                return Array.Empty<string>();
            }
            return ContentPacks.List(Directory);
        }

        public static string Save(TrailerController c, string name, string pack = null)
        {
            ScenePresetFile file = Capture(c);
            string path = ContentPacks.SaveFile(Directory, pack, LightRigs.Sanitize(name));
            File.WriteAllText(path, JsonConvert.SerializeObject(file, Formatting.Indented));
            ContentPacks.Invalidate(Directory);
            return path;
        }

        // includeCameraPose false is the play for the raid YAML export, which stores the camera separately.
        public static ScenePresetFile Capture(TrailerController c, bool includeCameraPose = true)
        {
            DepthOfFieldController dof = c.Dof;
            PhotoDecor d = c.Decor;
            var file = new ScenePresetFile
            {
                SavedOnMap = GameContext.LocationId,
                SavedAt = DateTime.Now.ToString("o"),
                Effects = c.Effects.SnapshotValues(),
                Filter = c.Effects.FilterAvailable ? c.Effects.Filter.ToString() : null,
                DofEnabled = dof.Enabled,
                DofMode = (int)dof.Mode,
                DofFocus = dof.FocusDistance,
                DofAperture = dof.Aperture,
                DofFocalSize = dof.FocalSize,
                DofMaxBlur = dof.MaxBlur,
                FrameAspect = TrailerConfig.FrameAspectRatio.Value.ToString(),
                CropToFrame = TrailerConfig.CropToFrame.Value,
                Guide = TrailerConfig.Guides.Value.ToString(),
                Hour = c.TimeOfDay.Overridden ? c.TimeOfDay.Hour : (float?)null,
                Weather = c.Weather.Overridden && c.Weather.Enabled
                    ? new[] { c.Weather.Clouds, c.Weather.Fog, c.Weather.Rain, c.Weather.Lightning, c.Weather.Wind, c.Weather.Temperature, c.Weather.WindDirection }
                    : null,
                Texts = d.Texts.ToList(),
                Border = (int)d.Border,
                BorderWidth = d.BorderWidth,
                BorderColor = d.BorderColor,
                Mask = (int)d.Mask,
                MaskSize = d.MaskSize,
                MaskSoftness = d.MaskSoftness,
                MaskColor = d.MaskColor,
                MaskOpacity = d.MaskOpacity,
                MaskCorner = d.MaskCorner,
                FlashEnabled = c.Lights.FlashEnabled,
                FlashIntensity = c.Lights.FlashIntensity,
                FlashRange = c.Lights.FlashRange,
                FlashAngle = c.Lights.FlashAngle,
                FlashWarmth = c.Lights.FlashWarmth
            };
            if (includeCameraPose)
            {
                CameraPose pose = c.Camera.CurrentPose;
                file.CameraPosition = LightRigs.V(pose.Position);
                file.CameraYaw = pose.Yaw;
                file.CameraPitch = pose.Pitch;
                file.CameraRoll = pose.Roll;
                file.CameraFov = pose.Fov;
            }
            Transform anchor = includeCameraPose && c.Camera.Camera != null ? c.Camera.Camera.transform : null;
            file.Lights = LightRigs.Capture(c.Lights.Lights, anchor, includeCameraPose ? "Camera" : "World");
            return file;
        }

        // Returns an error message if cooked, otherwise the summary from Apply.
        public static string Load(TrailerController c, string name, bool applyCamera, bool applyLights)
        {
            ScenePresetFile file;
            try
            {
                file = JsonConvert.DeserializeObject<ScenePresetFile>(File.ReadAllText(ContentPacks.FileOf(Directory, name)));
            }
            catch (Exception ex)
            {
                return "could not read: " + ex.Message;
            }
            if (file == null)
            {
                return "empty preset";
            }
            return Apply(c, file, applyCamera, applyLights);
        }

        // Applies each part and returns a comma list of what was done, shown to the user. Scoreboard.
        public static string Apply(TrailerController c, ScenePresetFile file, bool applyCamera, bool applyLights)
        {
            if (c == null || file == null)
            {
                return "empty preset, or Trailer is not open";
            }
            var applied = new List<string>();
            c.Effects.RestoreValues(file.Effects, file.Filter);
            applied.Add("effects");

            DepthOfFieldController dof = c.Dof;
            if (dof.Available)
            {
                dof.Mode = (FocusMode)Mathf.Clamp(file.DofMode, 0, 3);
                dof.FocusDistance = file.DofFocus > 0f ? file.DofFocus : dof.FocusDistance;
                dof.Aperture = file.DofAperture > 0f ? file.DofAperture : dof.Aperture;
                dof.FocalSize = file.DofFocalSize > 0f ? file.DofFocalSize : dof.FocalSize;
                dof.MaxBlur = file.DofMaxBlur > 0f ? file.DofMaxBlur : dof.MaxBlur;
                dof.SetEnabled(file.DofEnabled);
                applied.Add("depth of field");
            }

            if (Enum.TryParse(file.FrameAspect, out FrameAspect aspect))
            {
                TrailerConfig.FrameAspectRatio.Value = aspect;
            }
            TrailerConfig.CropToFrame.Value = file.CropToFrame;
            if (Enum.TryParse(file.Guide, out CompositionGuide guide))
            {
                TrailerConfig.Guides.Value = guide;
            }
            applied.Add("frame");

            if (file.Hour.HasValue && c.TimeOfDay.Available)
            {
                c.TimeOfDay.SetHour(file.Hour.Value, c.Restores);
                applied.Add("time");
            }
            if (file.Weather != null && file.Weather.Length >= 7 && Environment.WeatherOverride.Available)
            {
                float[] w = file.Weather;
                c.Weather.Set(c.Restores, w[0], w[1], w[2], w[3], w[4], w[5], Mathf.RoundToInt(w[6]));
                applied.Add("weather");
            }

            PhotoDecor d = c.Decor;
            d.Texts.Clear();
            if (file.Texts != null)
            {
                d.Texts.AddRange(file.Texts.Where(t => t != null));
            }
            d.SelectedText = 0;
            d.Border = (BorderStyle)Mathf.Clamp(file.Border, 0, 2);
            d.BorderWidth = file.BorderWidth > 0f ? file.BorderWidth : d.BorderWidth;
            d.BorderColor = file.BorderColor;
            d.Mask = (DecorMask)Mathf.Clamp(file.Mask, 0, 3);
            d.MaskSize = file.MaskSize > 0f ? file.MaskSize : d.MaskSize;
            d.MaskSoftness = file.MaskSoftness;
            d.MaskColor = file.MaskColor;
            d.MaskOpacity = file.MaskOpacity > 0f ? file.MaskOpacity : d.MaskOpacity;
            d.MaskCorner = file.MaskCorner;
            applied.Add("text/border/mask");

            c.Lights.FlashEnabled = file.FlashEnabled;
            if (file.FlashIntensity > 0f)
            {
                c.Lights.FlashIntensity = file.FlashIntensity;
                c.Lights.FlashRange = file.FlashRange;
                c.Lights.FlashAngle = file.FlashAngle;
                c.Lights.FlashWarmth = file.FlashWarmth;
            }

            // Camera and world-space lights only make sense on the map they were saved on. Map diff.
            bool sameMap = file.SavedOnMap == GameContext.LocationId;
            if (applyCamera)
            {
                if (sameMap && file.CameraPosition != null)
                {
                    c.Camera.Mode = CameraMode.Free;
                    c.Camera.SetPose(new CameraPose
                    {
                        Position = LightRigs.V(file.CameraPosition),
                        Yaw = file.CameraYaw,
                        Pitch = file.CameraPitch,
                        Roll = file.CameraRoll,
                        Fov = file.CameraFov
                    });
                    applied.Add("camera");
                }
                else
                {
                    applied.Add("camera skipped (saved on " + file.SavedOnMap + ")");
                }
            }
            if (applyLights && file.Lights?.Lights != null && file.Lights.Lights.Count > 0)
            {
                if (sameMap)
                {
                    int n = LightRigs.Apply(file.Lights, c.Lights, c.Restores, null, true);
                    applied.Add(n + " lights");
                }
                else
                {
                    // Different map: rotate to plan B and place the lights relative to the camera instead.
                    int n = LightRigs.Apply(file.Lights, c.Lights, c.Restores, c.Camera.Camera != null ? c.Camera.Camera.transform : null, false);
                    applied.Add(n + " lights (around the camera)");
                }
            }
            return string.Join(", ", applied);
        }
    }
}
