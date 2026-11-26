using EFT;
using Trailer.Core;
using UnityEngine;

// Keeps the camera glued to a raycast target (player body part or object) with smoothed pose. Sticky.
namespace Trailer.Camera
{
    // Runs the LookAt and Parented attach modes; the frame is what the controller reads each tick.
    internal sealed class CameraAttachment
    {
        // Aim and hit points are stored in local space so they stick with the target.
        private Vector3 _aimLocal;
        private Transform _hitTransform;
        private Vector3 _hitLocal;
        private Player _player;
        private bool _hasFrame;

        public Transform Target { get; private set; }
        public string TargetName { get; private set; }
        public string HitTargetName => _hitTransform != null ? _hitTransform.name : null;
        public CameraAttachType Type { get; private set; }
        public bool Attached => Target != null;

        public Vector3 FramePosition { get; private set; }
        public Quaternion FrameRotation { get; private set; } = Quaternion.identity;

        public Vector3 AimPoint => Target == null
            ? Vector3.zero
            : (Type == CameraAttachType.LookAt ? HitPoint : (_player != null ? AnchorPosition() : Target.TransformPoint(_aimLocal)));
        public Vector3 HitPoint => _hitTransform != null ? _hitTransform.TransformPoint(_hitLocal) : (Target != null ? Target.position : Vector3.zero);

        // Raycasts from the camera and locks onto whatever it tags; player colliders map to the Player.
        public bool TryAttach(UnityEngine.Camera camera, CameraAttachType type, float distance, out string message)
        {
            Transform t = camera.transform;
            if (!Physics.Raycast(t.position, t.forward, out RaycastHit hit, distance, ~0, QueryTriggerInteraction.Ignore))
            {
                message = $"Nothing to attach to within {distance:F0} m.";
                return false;
            }

            _hitTransform = hit.collider.transform;
            _hitLocal = _hitTransform.InverseTransformPoint(hit.point);
            Player player = GameContext.World != null ? GameContext.World.GetPlayerByCollider(hit.collider) : null;
            if (player != null)
            {
                _player = player;
                Target = player.Transform.Original;
                TargetName = player.Profile?.Nickname ?? player.name;
                _aimLocal = Vector3.zero;
            }
            else
            {
                _player = null;
                // Go for the rigidbody root so the offset stays stable on moving props.
                Target = hit.rigidbody != null ? hit.rigidbody.transform : hit.collider.transform;
                TargetName = Target.name;
                _aimLocal = Target.InverseTransformPoint(hit.point);
            }

            Type = type;
            _hasFrame = false;
            UpdateFrame(0f);
            message = $"Attached ({type}) to {TargetName}" + (type == CameraAttachType.LookAt ? $" at {hit.collider.name}." : (_player != null ? $" ({TrailerConfig.AttachPoint.Value.ToString().ToLowerInvariant()})." : "."));
            return true;
        }

        public void Detach()
        {
            Target = null;
            TargetName = null;
            _hitTransform = null;
            _hitLocal = Vector3.zero;
            _player = null;
            _hasFrame = false;
        }

        public void UpdateFrame(float dt)
        {
            if (Target == null)
            {
                return;
            }
            Vector3 position = AnchorPosition();
            Quaternion rotation = AnchorRotation();
            float smoothing = TrailerConfig.AttachSmoothing.Value;
            // Snap on first frame or when smoothing is off, otherwise ease toward the anchor. Clean.
            if (!_hasFrame || dt <= 0f || smoothing <= 0.001f)
            {
                FramePosition = position;
                FrameRotation = rotation;
                _hasFrame = true;
                return;
            }
            // Frame-rate independent lerp factor, normalised to 60 fps. Fair.
            float k = 1f - Mathf.Pow(smoothing, dt * 60f);
            FramePosition = Vector3.Lerp(FramePosition, position, k);
            FrameRotation = Quaternion.Slerp(FrameRotation, rotation, k);
        }

        // Picks head, feet or chest bone for players, with backups if bones are missing.
        private Vector3 AnchorPosition()
        {
            if (_player == null)
            {
                return Target.position;
            }
            PlayerBones bones = _player.PlayerBones;
            switch (TrailerConfig.AttachPoint.Value)
            {
                case AnchorPoint.Head when bones != null && bones.Head != null:
                    return bones.Head.Original.position;
                case AnchorPoint.Feet:
                    return _player.Transform.position;
                default:
                    return bones != null && bones.Ribcage != null ? bones.Ribcage.Original.position : _player.Transform.position + Vector3.up * 1.3f;
            }
        }

        // Rotation the camera inherits: none, full bone rotation, or yaw only (default branch). Pick one.
        private Quaternion AnchorRotation()
        {
            switch (TrailerConfig.AttachTurn.Value)
            {
                case AnchorTurn.None:
                    return Quaternion.identity;
                case AnchorTurn.Full:
                    if (_player != null)
                    {
                        PlayerBones bones = _player.PlayerBones;
                        if (TrailerConfig.AttachPoint.Value == AnchorPoint.Head && bones?.Head != null)
                        {
                            return bones.Head.Original.rotation;
                        }
                        if (TrailerConfig.AttachPoint.Value == AnchorPoint.Chest && bones?.Ribcage != null)
                        {
                            return bones.Ribcage.Original.rotation;
                        }
                    }
                    return Target.rotation;
                default:
                    // Flatten to the horizontal plane so pitch and roll of the target get ignored.
                    Vector3 forward = Vector3.ProjectOnPlane(Target.rotation * Vector3.forward, Vector3.up);
                    return forward.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(forward.normalized, Vector3.up) : Quaternion.identity;
            }
        }
    }
}
