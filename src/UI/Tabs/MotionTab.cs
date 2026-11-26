// MOTION tab: free-camera speed, smoothing, attach to a character and position memory, plus handheld shake.
// Movement tech central.
using System.Globalization;
using Trailer.Camera;
using Trailer.Core;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        private void DrawMotion()
        {
            PhotoCameraController cam = _c.Camera;
            TrailerConfig.MoveSpeed.Value = _kit.Slider("Move Speed", TrailerConfig.MoveSpeed.Value, 0.1f, 50f, 0.5f, "0.0", " m/s");
            _kit.Value("Speed Scale", "x" + cam.SpeedScale.ToString("0.00", CultureInfo.InvariantCulture));
            TrailerConfig.MovementSmoothing.Value = _kit.Slider("Movement Smoothing", TrailerConfig.MovementSmoothing.Value, 0f, 0.999f, 0.01f, "0.000");
            TrailerConfig.MouseSmoothing.Value = _kit.Slider("Mouse Smoothing", TrailerConfig.MouseSmoothing.Value, 0f, 0.99f, 0.01f);
            TrailerConfig.LookSensitivity.Value = _kit.Slider("Sensitivity", TrailerConfig.LookSensitivity.Value, 0.05f, 20f, 0.1f);
            TrailerConfig.Wheel.Value = _kit.Enum("Mouse Wheel", TrailerConfig.Wheel.Value, new[] { "FOV Zoom", "Move Speed" });
            TrailerConfig.ZoomAmount.Value = _kit.Slider("Zoom Key Amount", TrailerConfig.ZoomAmount.Value, 0.05f, 0.95f, 0.05f);
            TrailerConfig.AttachType.Value = _kit.Enum("Attach Type", TrailerConfig.AttachType.Value, new[] { "Look At", "Parented" });
            TrailerConfig.AttachPoint.Value = _kit.Enum("Anchor On Characters", TrailerConfig.AttachPoint.Value, new[] { "Chest", "Head", "Feet" });
            if (TrailerConfig.AttachType.Value == CameraAttachType.Parented)
            {
                TrailerConfig.AttachTurn.Value = _kit.Enum("Turn With Target", TrailerConfig.AttachTurn.Value, new[] { "Heading Only", "Full (bone)", "Never" });
                TrailerConfig.AttachSmoothing.Value = _kit.Slider("Follow Smoothing", TrailerConfig.AttachSmoothing.Value, 0f, 0.95f, 0.05f);
            }
            // Builds the 'Attached To' text; for Look At mode it also calls out the name of the thing hit.
            string attachedTo = cam.Attachment.Attached ? cam.Attachment.TargetName : "Nothing";
            if (cam.Attachment.Attached && cam.Attachment.Type == CameraAttachType.LookAt && !string.IsNullOrEmpty(cam.Attachment.HitTargetName))
            {
                attachedTo += " / " + cam.Attachment.HitTargetName;
            }
            _kit.Value("Attached To", attachedTo);
            // Buttons returns the index clicked (0 or 1), or -1 when this pass was a whiff (nothing clicked).
            int a = _kit.Buttons($"Attach ({KeyName(TrailerConfig.AttachKey)})", $"Detach ({KeyName(TrailerConfig.DetachKey)})");
            if (a == 0)
            {
                cam.Attach(out string message);
                _c.LastMessage = message;
            }
            else if (a == 1)
            {
                cam.DetachKeepingPose();
            }
            // Memory list: Add stores the current pose, Next rotates to the next stored one.
            _kit.Value("Memory List", $"{_c.Memory.Count} positions");
            int m = _kit.Buttons("Add", "Next", "Clear");
            if (m == 0)
            {
                _c.Memory.Add(cam.CurrentPose);
            }
            else if (m == 1 && _c.Memory.Advance(out CameraPose next))
            {
                cam.Mode = CameraMode.Free;
                cam.SetPose(next);
            }
            else if (m == 2)
            {
                _c.Memory.Clear();
            }

            _kit.Section("Handheld shake, free camera");
            DrawShake(cam.Shake.Manual);
        }

        // Edits one ShakeSettings object in place; sliders only show when shake is enabled, no cap.
        private void DrawShake(ShakeSettings s)
        {
            s.Enabled = _kit.Toggle("Handheld Shake", s.Enabled);
            if (!s.Enabled)
            {
                return;
            }
            s.MoveStrength = _kit.Slider("  Position Strength", s.MoveStrength, 0f, 5f, 0.05f);
            s.MoveFrequency = _kit.Slider("  Position Frequency", s.MoveFrequency, 0.05f, 10f, 0.05f);
            s.RotationStrength = _kit.Slider("  Rotation Strength", s.RotationStrength, 0f, 5f, 0.05f);
            s.RotationFrequency = _kit.Slider("  Rotation Frequency", s.RotationFrequency, 0.05f, 10f, 0.05f);
        }
    }
}
