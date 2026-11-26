using EFT;
using EFT.CameraControl;
using Trailer.Actors;
using Trailer.Core;
using Trailer.Pause;
using UnityEngine;

// Pilots the game's main camera as a free photo camera: input, movement modes, spectating and output.
namespace Trailer.Camera
{
    internal enum CameraMode
    {
        Free,
        Orbit,
        Tripod,
        FirstPerson
    }

    // Holds the logical pose (_position, yaw, pitch, roll) and locks it into the real camera in Apply.
    internal sealed class PhotoCameraController
    {
        public const float MinFov = 5f;
        public const float MaxFov = 120f;
        private const float FullFlick = 10f;

        private UnityEngine.Camera _camera;
        private Transform _transform;
        private Player _player;

        private Vector3 _position;
        private float _yaw;
        private float _pitch;
        private float _roll;
        private float _fov;
        private float _near;
        private float _far;

        private Vector3 _velocity;
        private Vector2 _smoothedMouse;
        private float _zoomBlend;
        private float _zoomVelocity;

        // Last pose actually sent to the camera, which can diff from _position (attach, shake, paths).
        private Vector3 _appliedPosition;
        private Quaternion _appliedRotation;
        private float _appliedFov;
        private bool _hasApplied;
        private bool _hasPathAimRotation;
        private Quaternion _pathAimRotation;

        private Vector3 _anchor;
        private float _speedScale = 1f;
        private float _orbitDistance = 3f;
        private float _startFov = 60f;
        private float _startNear = 0.05f;
        private float _startFar = 1000f;

        public CameraMode Mode { get; set; } = CameraMode.Free;
        public bool HorizonLock { get; set; }
        public bool Owned { get; private set; }
        // Smoothing buff on top of the config values, for example while a route replays. 0 changes nothing.
        public float SmoothingFloor { get; set; }

        public bool IsBeingPiloted { get; private set; }
        public UnityEngine.Camera Camera => _camera;
        public CameraAttachment Attachment { get; } = new CameraAttachment();
        public Vector3 Position => _hasApplied ? _appliedPosition : _position;
        public Quaternion Rotation => _hasApplied ? _appliedRotation : Quaternion.Euler(_pitch, _yaw, _roll);
        public Vector3 Anchor => _anchor;
        public float SpeedScale => _speedScale;
        // Roll is hardstuck at zero while horizon lock is on.
        public float Roll
        {
            get => _roll;
            set => _roll = HorizonLock ? 0f : Mathf.Clamp(value, -180f, 180f);
        }
        public float EffectiveFov => Mathf.Lerp(_fov, Mathf.Max(MinFov, _fov * (1f - TrailerConfig.ZoomAmount.Value)), _zoomBlend);
        public int DriftCount { get; private set; }
        public float LastDrift { get; private set; }
        public bool ExternallyDriven { get; private set; }

        private bool Parented => Attachment.Attached && Attachment.Type == CameraAttachType.Parented;

        public float Fov
        {
            get => _fov;
            set => _fov = Mathf.Clamp(value, MinFov, MaxFov);
        }

        public float NearClip
        {
            get => _near;
            set
            {
                _near = Mathf.Clamp(value, 0.01f, 10f);
                _far = Mathf.Max(_far, _near + 1f);
            }
        }

        public float FarClip
        {
            get => _far;
            set => _far = Mathf.Clamp(value, _near + 1f, 20000f);
        }

        public float Radius => TrailerConfig.RadiusMeters(TrailerConfig.RadiusProfile.Value);

        public float DistanceFromAnchor => Vector3.Distance(Position, _anchor);

        // Takes over the game camera and pushes an undo onto the restore stack that puts everything back. GG.
        public bool Acquire(Player player, RestoreStack stack, out string error)
        {
            error = null;
            _camera = CameraManager.Instance.Camera;
            if (_camera == null)
            {
                error = "CameraManager.Instance.Camera is null";
                return false;
            }

            _player = player;
            _transform = _camera.transform;

            Vector3 originalPosition = _transform.position;
            Quaternion originalRotation = _transform.rotation;
            float originalFov = _camera.fieldOfView;
            float originalNear = _camera.nearClipPlane;
            float originalFar = _camera.farClipPlane;
            UnityEngine.Camera ownedCamera = _camera;

            // Player camera controller is benched while we own the camera so it can't snap it back.
            PlayerCameraController playerCameraController = player.GetComponent<PlayerCameraController>();
            bool pccWasEnabled = playerCameraController != null && playerCameraController.enabled;

            stack.Push("camera ownership", () =>
            {
                Owned = false;
                StopSpectating();
                ExternallyDriven = false;
                Attachment.Detach();
                LensOverride = null;
                if (_lensOverridden && ownedCamera != null)
                {
                    ownedCamera.usePhysicalProperties = false;
                    ownedCamera.lensShift = Vector2.zero;
                    _lensOverridden = false;
                }
                ProjectionOverride = null;
                if (_projectionOverridden && ownedCamera != null)
                {
                    ownedCamera.ResetProjectionMatrix();
                    _projectionOverridden = false;
                }
                FreezeFlags.CameraOwned = false;
                Application.onBeforeRender -= OnBeforeRender;
                if (ownedCamera != null)
                {
                    ownedCamera.transform.SetPositionAndRotation(originalPosition, originalRotation);
                    ownedCamera.fieldOfView = originalFov;
                    ownedCamera.nearClipPlane = originalNear;
                    ownedCamera.farClipPlane = originalFar;
                }
                if (playerCameraController != null)
                {
                    playerCameraController.enabled = pccWasEnabled;
                }
            });

            if (playerCameraController != null)
            {
                playerCameraController.enabled = false;
            }
            else
            {
                PhotoLog.WarnOnce("no-pcc", "PlayerCameraController not found, camera snap blocked by P12 only.");
            }

            FreezeFlags.CameraOwned = true;
            Owned = true;

            _position = originalPosition;
            Vector3 euler = originalRotation.eulerAngles;
            _pitch = NormalizePitch(euler.x);
            _yaw = euler.y;
            _roll = 0f;
            float startFov = TrailerConfig.CameraFov.Value > 0f ? TrailerConfig.CameraFov.Value : originalFov;
            _fov = Mathf.Clamp(startFov, MinFov, MaxFov);
            _near = Mathf.Clamp(originalNear, 0.01f, 10f);
            _far = Mathf.Max(originalFar, _near + 1f);
            _startFov = _fov;
            _startNear = _near;
            _startFar = _far;
            _anchor = player.Transform.position + Vector3.up * 1.5f;
            _velocity = Vector3.zero;
            _smoothedMouse = Vector2.zero;
            _zoomBlend = 0f;
            _speedScale = 1f;
            _hasApplied = false;
            DriftCount = 0;
            LastDrift = 0f;
            Mode = CameraMode.Free;

            Application.onBeforeRender += OnBeforeRender;
            return true;
        }

        public CameraPose CurrentPose
        {
            get
            {
                Quaternion r = Rotation;
                Vector3 e = r.eulerAngles;
                return new CameraPose { Position = Position, Yaw = e.y, Pitch = NormalizePitch(e.x), Roll = NormalizePitch(e.z), Fov = _fov };
            }
        }

        public void ResetLens()
        {
            HorizonLock = false;
            _roll = 0f;
            _fov = _startFov;
            _near = _startNear;
            _far = _startFar;
            _zoomBlend = 0f;
            _speedScale = 1f;
            foreach (ShakeSettings s in new[] { Shake.Manual, Shake.Path })
            {
                var d = new ShakeSettings();
                s.Enabled = false;
                s.MoveFrequency = d.MoveFrequency;
                s.MoveStrength = d.MoveStrength;
                s.RotationFrequency = d.RotationFrequency;
                s.RotationStrength = d.RotationStrength;
            }
        }

        // Jump to a saved pose; detaches first so the pose isn't offset by an attachment.
        public void SetPose(CameraPose pose)
        {
            DetachKeepingPose();
            _position = ClampToRadius(pose.Position);
            _yaw = pose.Yaw;
            _pitch = Mathf.Clamp(pose.Pitch, -89f, 89f);
            _roll = HorizonLock ? 0f : pose.Roll;
            Fov = pose.Fov;
            _velocity = Vector3.zero;
            _hasApplied = false;
        }

        public void DriveExternally(Vector3 position, Quaternion rotation, float fov)
        {
            DetachKeepingPose();
            _hasPathAimRotation = false;
            SetExternalPose(position, rotation, fov);
        }

        // Path playback with a LookAt target: the path gives position, the aim is smoothed toward the target.
        // Locked on.
        public void DrivePathExternally(Vector3 position, Quaternion rotation, float fov)
        {
            if (!Attachment.Attached || Attachment.Type != CameraAttachType.LookAt)
            {
                DriveExternally(position, rotation, fov);
                return;
            }

            Vector3 direction = Attachment.AimPoint - position;
            if (direction.sqrMagnitude > 1e-4f)
            {
                rotation = Quaternion.FromToRotation(rotation * Vector3.forward, direction.normalized) * rotation;
                float smoothing = TrailerConfig.LookAtSmoothing.Value;
                float t = smoothing <= 0f ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / smoothing);
                if (!_hasPathAimRotation)
                {
                    _pathAimRotation = rotation;
                    _hasPathAimRotation = true;
                }
                else
                {
                    _pathAimRotation = Quaternion.Slerp(_pathAimRotation, rotation, t);
                }
                rotation = _pathAimRotation;
            }

            SetExternalPose(position, rotation, fov);
        }

        // Mirrors an externally supplied pose into the internal fields so leaving drive mode doesn't jump.
        private void SetExternalPose(Vector3 position, Quaternion rotation, float fov)
        {
            ExternallyDriven = true;
            _position = position;
            Vector3 e = rotation.eulerAngles;
            _yaw = e.y;
            _pitch = NormalizePitch(e.x);
            _roll = NormalizePitch(e.z);
            Fov = fov;
            _velocity = Vector3.zero;
            _appliedPosition = position;
            _appliedRotation = rotation;
            _appliedFov = Mathf.Clamp(fov, MinFov, MaxFov);
            _hasApplied = true;
        }

        public void EndExternalDrive()
        {
            ExternallyDriven = false;
            _hasPathAimRotation = false;
        }

        public void ResetRoll() => _roll = 0f;

        // Manual navigation is locked out while parented, driven by something else or spectating a live
        // subject.
        public bool CanNavigate => Owned && !ExternallyDriven && !Parented && ActorSubject == null && !SubjectAlive;

        private bool PrepareNavigate()
        {
            if (!CanNavigate)
            {
                return false;
            }
            if (Attachment.Attached)
            {
                DetachKeepingPose();
            }
            if (Mode != CameraMode.Free)
            {
                Mode = CameraMode.Free;
            }
            _velocity = Vector3.zero;
            _hasApplied = false;
            return true;
        }

        // Orbits the camera around a pivot by swinging its offset, with pitch clamped to avoid flipping.
        public void OrbitAround(Vector3 pivot, float yawDegrees, float pitchDegrees)
        {
            if (!PrepareNavigate())
            {
                return;
            }
            float pitch = Mathf.Clamp(_pitch + pitchDegrees, -89f, 89f);
            Quaternion before = Quaternion.Euler(_pitch, _yaw, 0f);
            Quaternion after = Quaternion.Euler(pitch, _yaw + yawDegrees, 0f);
            Vector3 offset = _position - pivot;
            _position = ClampToRadius(pivot + after * (Quaternion.Inverse(before) * offset));
            _yaw += yawDegrees;
            _pitch = pitch;
        }

        // Pan speed is scaled by distance and fov so a pixel drag moves the view about one pixel. Pixel
        // perfect.
        public void PanView(Vector2 pixels, float distance)
        {
            if (!PrepareNavigate() || _camera == null)
            {
                return;
            }
            float perPixel = 2f * Mathf.Max(0.05f, distance) * Mathf.Tan(EffectiveFov * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
            Quaternion look = Quaternion.Euler(_pitch, _yaw, _roll);
            _position = ClampToRadius(_position - (look * Vector3.right) * pixels.x * perPixel - (look * Vector3.up) * pixels.y * perPixel);
        }

        // Pushes toward a pivot by a fraction of the remaining distance, stopping before the pivot.
        public void DollyToward(Vector3 pivot, float amount)
        {
            if (!PrepareNavigate())
            {
                return;
            }
            Quaternion look = Quaternion.Euler(_pitch, _yaw, _roll);
            Vector3 forward = look * Vector3.forward;
            float distance = Mathf.Max(0.05f, Vector3.Dot(pivot - _position, forward));
            float step = distance * Mathf.Clamp(amount, -0.9f, 0.9f);
            if (distance - step < 0.08f)
            {
                step = distance - 0.08f;
            }
            _position = ClampToRadius(_position + forward * step);
        }

        // Backs the camera off far enough that a sphere around the bounds fits in the fov. Positioning diff.
        public void FrameBounds(Bounds bounds)
        {
            if (!PrepareNavigate())
            {
                return;
            }
            Quaternion look = Quaternion.Euler(_pitch, _yaw, _roll);
            float radius = Mathf.Max(0.1f, bounds.extents.magnitude);
            float distance = radius / Mathf.Sin(Mathf.Max(5f, EffectiveFov) * 0.5f * Mathf.Deg2Rad) * 1.1f;
            _position = ClampToRadius(bounds.center - look * Vector3.forward * distance);
        }

        public void ToggleOrbit()
        {
            DetachKeepingPose();
            if (Mode == CameraMode.Orbit || Mode == CameraMode.FirstPerson)
            {
                StopSpectating();
                Mode = CameraMode.Free;
                return;
            }
            Mode = CameraMode.Orbit;
            _orbitDistance = Mathf.Clamp(Vector3.Distance(_position, OrbitTarget()), 0.5f, 50f);
            Vector3 toCamera = _position - OrbitTarget();
            if (toCamera.sqrMagnitude > 1e-4f)
            {
                Vector3 e = Quaternion.LookRotation(-toCamera.normalized, Vector3.up).eulerAngles;
                _yaw = e.y;
                _pitch = NormalizePitch(e.x);
            }
        }

        public void ToggleTripod()
        {
            Mode = Mode == CameraMode.Tripod ? CameraMode.Free : CameraMode.Tripod;
            _velocity = Vector3.zero;
        }

        // For Parented the pose is converted into the attachment's local space so it holds its offset.
        public bool Attach(out string message)
        {
            DetachKeepingPose();
            if (!Attachment.TryAttach(_camera, TrailerConfig.AttachType.Value, TrailerConfig.AttachRaycastDistance.Value, out message))
            {
                return false;
            }
            Mode = CameraMode.Free;
            if (Attachment.Type == CameraAttachType.Parented)
            {
                Quaternion frame = Attachment.FrameRotation;
                Quaternion local = Quaternion.Inverse(frame) * Rotation;
                _position = Quaternion.Inverse(frame) * (Position - Attachment.FramePosition);
                Vector3 e = local.eulerAngles;
                _yaw = e.y;
                _pitch = NormalizePitch(e.x);
                _roll = NormalizePitch(e.z);
            }
            _velocity = Vector3.zero;
            return true;
        }

        public void DetachKeepingPose()
        {
            if (!Attachment.Attached)
            {
                return;
            }
            Vector3 worldPos = Position;
            Vector3 e = Rotation.eulerAngles;
            Attachment.Detach();
            _position = worldPos;
            _yaw = e.y;
            _pitch = NormalizePitch(e.x);
            _roll = NormalizePitch(e.z);
            _velocity = Vector3.zero;
        }

        // Per frame input: mouse look, wheel, zoom, roll, then the movement for the current mode. Full combo.
        public void Tick(float dt, bool lookEnabled, bool keysEnabled, bool wheelEnabled)
        {
            IsBeingPiloted = false;
            if (!Owned || ExternallyDriven)
            {
                return;
            }

            if (Attachment.Attached && Attachment.Target == null)
            {
                Attachment.Detach();
            }

            // WASD alias lets the usual keys clutch up when the game input is blocked.
            bool aliases = TrailerConfig.WasdAlias.Value && (FreezeFlags.InputBlocked || FreezeFlags.PlayerMoveBlocked);

            Vector2 rawMouse = lookEnabled
                ? new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * TrailerConfig.LookSensitivity.Value
                : Vector2.zero;
            IsBeingPiloted = (lookEnabled && Input.GetMouseButton(1)) || rawMouse.sqrMagnitude > 1e-4f;
            // Frame-rate independent smoothing factor, normalised to 60 fps. No fps diff.
            float mouseT = 1f - Mathf.Pow(Mathf.Max(TrailerConfig.MouseSmoothing.Value, SmoothingFloor), dt * 60f);
            _smoothedMouse = Vector2.Lerp(_smoothedMouse, rawMouse, mouseT);

            bool lookingAt = Attachment.Attached && Attachment.Type == CameraAttachType.LookAt;
            // A big mouse flick breaks Look At so the user can take over.
            if (lookingAt && rawMouse.magnitude / TrailerConfig.LookSensitivity.Value > TrailerConfig.LookAtEscapeThreshold.Value * FullFlick)
            {
                DetachKeepingPose();
                lookingAt = false;
                PhotoLog.Verbose("Look At released by mouse movement.");
            }
            if (!lookingAt)
            {
                _yaw += _smoothedMouse.x;
                _pitch = Mathf.Clamp(_pitch - _smoothedMouse.y, -89f, 89f);
            }

            if (wheelEnabled)
            {
                HandleWheel();
            }
            HandleZoom(dt);

            bool menu = UI.InputContext.MenuActive;
            if (keysEnabled)
            {
                if (!HorizonLock && !menu)
                {
                    float rollInput = (TrailerConfig.Held(TrailerConfig.RollLeft) ? 1f : 0f) - (TrailerConfig.Held(TrailerConfig.RollRight) ? 1f : 0f);
                    _roll += rollInput * TrailerConfig.RollSpeed.Value * dt;
                }
                if (TrailerConfig.ResetRotation.Value.IsDown() || (aliases && !menu && Input.GetKeyDown(KeyCode.R)))
                {
                    ResetRoll();
                }
            }
            if (HorizonLock)
            {
                _roll = 0f;
            }

            switch (Mode)
            {
                case CameraMode.Free:
                    MoveFree(dt, keysEnabled, aliases);
                    break;
                case CameraMode.Orbit:
                    MoveOrbit();
                    break;
                case CameraMode.FirstPerson:
                    if (ActorSubject != null)
                    {
                        FollowActorEyes();
                    }
                    else
                    {
                        FollowEyes(dt);
                    }
                    break;
                case CameraMode.Tripod:
                    _velocity = Vector3.zero;
                    break;
            }

            if (lookingAt)
            {
                AimAt(Attachment.AimPoint, dt);
            }
        }

        private void HandleWheel()
        {
            float wheel = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(wheel) < 1e-4f)
            {
                return;
            }
            IsBeingPiloted = true;
            bool speedHeld = TrailerConfig.Held(TrailerConfig.SpeedKey);
            if (Mode == CameraMode.Orbit && !speedHeld)
            {
                _orbitDistance = Mathf.Clamp(_orbitDistance * Mathf.Pow(0.85f, wheel * 10f), 0.5f, 50f);
            }
            else if (speedHeld || TrailerConfig.Wheel.Value == WheelFunction.MoveSpeed)
            {
                _speedScale = Mathf.Clamp(_speedScale * Mathf.Pow(TrailerConfig.WheelSpeedStep.Value, wheel * 10f), 0.02f, 50f);
            }
            else
            {
                Fov -= wheel * TrailerConfig.FovZoomSpeed.Value * 0.2f;
            }
        }

        private void HandleZoom(float dt)
        {
            bool zoomHeld = TrailerConfig.Held(TrailerConfig.ZoomKey);
            if (zoomHeld)
            {
                IsBeingPiloted = true;
            }
            float target = zoomHeld ? 1f : 0f;
            _zoomBlend = Mathf.SmoothDamp(_zoomBlend, target, ref _zoomVelocity, TrailerConfig.ZoomTime.Value, Mathf.Infinity, dt);
        }

        // Free fly movement; menu keys are subbed in while the UI is open.
        private void MoveFree(float dt, bool keysEnabled, bool aliases)
        {
            Vector3 input = Vector3.zero;
            float vertical = 0f;
            float speed = TrailerConfig.MoveSpeed.Value * _speedScale;
            if (keysEnabled && UI.InputContext.MenuActive)
            {
                if (TrailerConfig.Held(TrailerConfig.UiCamForward)) input.z += 1f;
                if (TrailerConfig.Held(TrailerConfig.UiCamBack)) input.z -= 1f;
                if (TrailerConfig.Held(TrailerConfig.UiCamRight)) input.x += 1f;
                if (TrailerConfig.Held(TrailerConfig.UiCamLeft)) input.x -= 1f;
                if (TrailerConfig.Held(TrailerConfig.UiCamUp)) vertical += 1f;
                if (TrailerConfig.Held(TrailerConfig.UiCamDown)) vertical -= 1f;
            }
            else if (keysEnabled)
            {
                if (TrailerConfig.Held(TrailerConfig.MoveForward) || (aliases && Input.GetKey(KeyCode.W))) input.z += 1f;
                if (TrailerConfig.Held(TrailerConfig.MoveBack) || (aliases && Input.GetKey(KeyCode.S))) input.z -= 1f;
                if (TrailerConfig.Held(TrailerConfig.MoveRight) || (aliases && Input.GetKey(KeyCode.D))) input.x += 1f;
                if (TrailerConfig.Held(TrailerConfig.MoveLeft) || (aliases && Input.GetKey(KeyCode.A))) input.x -= 1f;
                if (TrailerConfig.Held(TrailerConfig.MoveUp)) vertical += 1f;
                if (TrailerConfig.Held(TrailerConfig.MoveDown)) vertical -= 1f;
            }
            IsBeingPiloted |= input.sqrMagnitude > 1e-4f || Mathf.Abs(vertical) > 1e-4f;
            if (keysEnabled)
            {

                if (TrailerConfig.Held(TrailerConfig.MoveFast))
                {
                    speed *= TrailerConfig.FastMultiplier.Value;
                }
                if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
                {
                    speed *= TrailerConfig.SlowMultiplier.Value;
                }
            }

            Quaternion look = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 targetVelocity = (look * Vector3.ClampMagnitude(input, 1f) + Vector3.up * vertical) * speed;
            float t = 1f - Mathf.Pow(Mathf.Max(TrailerConfig.MovementSmoothing.Value, SmoothingFloor), dt * 60f);
            _velocity = Vector3.Lerp(_velocity, targetVelocity, t);
            if (_velocity.sqrMagnitude < 1e-8f)
            {
                _velocity = Vector3.zero;
                return;
            }

            // Parented movement is local to the attachment, so world collision gets skipped. Ez.
            if (Parented)
            {
                _position += _velocity * dt;
                return;
            }

            Vector3 target = ClampToRadius(_position + _velocity * dt);
            Vector3 resolved = CameraCollision.Resolve(_position, target, TrailerConfig.CollisionMode.Value, TrailerConfig.CollisionRadius.Value);
            // If collision changed the move, feed it back into velocity so the camera doesn't shove into the wall.
            if ((resolved - target).sqrMagnitude > 1e-6f)
            {
                _velocity = (resolved - _position) / Mathf.Max(dt, 1e-5f);
            }
            _position = resolved;
        }

        private void MoveOrbit()
        {
            Vector3 target = OrbitTarget();
            Quaternion look = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 desired = ClampToRadius(target - look * Vector3.forward * _orbitDistance);
            _position = CameraCollision.Resolve(target, desired, TrailerConfig.CollisionMode.Value, TrailerConfig.CollisionRadius.Value);
        }

        // Smoothly tracks toward the Look At point, with pitch clamped.
        private void AimAt(Vector3 point, float dt)
        {
            Vector3 dir = point - _position;
            if (dir.sqrMagnitude < 1e-4f)
            {
                return;
            }
            Vector3 e = Quaternion.LookRotation(dir.normalized, Vector3.up).eulerAngles;
            float smoothing = TrailerConfig.LookAtSmoothing.Value;
            float t = smoothing <= 0f ? 1f : 1f - Mathf.Exp(-dt / smoothing);
            _yaw = Mathf.LerpAngle(_yaw, e.y, t);
            _pitch = Mathf.Clamp(Mathf.LerpAngle(_pitch, NormalizePitch(e.x), t), -89f, 89f);
        }

        public Vector3 OrbitTarget()
        {
            Player p = SubjectAlive ? Subject : _player;
            if (p != null && p.PlayerBones != null && p.PlayerBones.Ribcage != null)
            {
                return p.PlayerBones.Ribcage.Original.position;
            }
            return p != null ? p.Transform.position + Vector3.up * 1.3f : _anchor;
        }

        public Player Subject { get; private set; }

        private bool SubjectAlive => Subject != null && Subject.HealthController != null && Subject.HealthController.IsAlive;
        private readonly System.Collections.Generic.List<Renderer> _hiddenForEyes = new System.Collections.Generic.List<Renderer>();

        public void Spectate(Player player, bool firstPerson)
        {
            StopSpectating();
            if (player == null)
            {
                return;
            }
            DetachKeepingPose();
            Subject = player;
            if (firstPerson)
            {
                Mode = CameraMode.FirstPerson;
                HideHead(player);
                FollowEyes(0f);
            }
            else
            {
                Mode = CameraMode.Free;
                // Start behind the subject then run back orbit mode.
                _position = OrbitTarget() - player.Transform.rotation * Vector3.forward * 2.5f + Vector3.up * 0.3f;
                ToggleOrbit();
            }
        }

        // Also gives back any renderers hidden for first person. GG.
        public void StopSpectating()
        {
            foreach (Renderer r in _hiddenForEyes)
            {
                RenderHide.Renderers.Release(r);
            }
            _hiddenForEyes.Clear();
            if ((Subject != null || ActorSubject != null) && (Mode == CameraMode.FirstPerson || Mode == CameraMode.Orbit))
            {
                Mode = CameraMode.Free;
            }
            Subject = null;
            ActorSubject = null;
        }

        public PhotoActor ActorSubject { get; private set; }

        public void ViewThroughActor(PhotoActor actor)
        {
            StopSpectating();
            if (actor == null || actor.Status != ActorStatus.Ready || actor.Root == null)
            {
                return;
            }
            DetachKeepingPose();
            ActorSubject = actor;
            Mode = CameraMode.FirstPerson;
            Transform head = actor.Head;
            if (head != null)
            {
                foreach (Renderer r in actor.Root.GetComponentsInChildren<Renderer>(true))
                {
                    // Hide renderers near the head so the camera doesn't see the inside of the face. Cursed
                    // angle.
                    if (r != null && !r.forceRenderingOff && (r.bounds.center - head.position).sqrMagnitude < 0.3f * 0.3f)
                    {
                        RenderHide.Renderers.Hide(r);
                        _hiddenForEyes.Add(r);
                    }
                }
            }
            // Tiny up bias keeps the look rotation valid if forward is straight up or down. No whiffs.
            Vector3 e = Quaternion.LookRotation(Vector3.ProjectOnPlane(actor.Root.forward, Vector3.up).normalized + Vector3.up * 1e-4f, Vector3.up).eulerAngles;
            _yaw = e.y;
            _pitch = 0f;
            _roll = 0f;
            FollowActorEyes();
        }

        private void FollowActorEyes()
        {
            PhotoActor a = ActorSubject;
            if (a == null || a.Status != ActorStatus.Ready || a.Root == null)
            {
                StopSpectating();
                return;
            }
            Transform head = a.Head;
            Vector3 up = a.Root.up;
            Vector3 forward = Quaternion.Euler(_pitch, _yaw, 0f) * Vector3.forward;
            Vector3 eyes = head != null ? head.position + up * 0.07f : a.Root.position + up * 1.6f;
            _position = eyes + forward * 0.09f;
            _velocity = Vector3.zero;
        }

        private void HideHead(Player player)
        {
            Transform head = player.PlayerBones?.Head?.Original;
            if (head == null)
            {
                return;
            }
            foreach (Renderer r in player.GetComponentsInChildren<Renderer>(true))
            {
                if (r != null && !r.forceRenderingOff && (r.bounds.center - head.position).sqrMagnitude < 0.35f * 0.35f)
                {
                    RenderHide.Renderers.Hide(r);
                    _hiddenForEyes.Add(r);
                }
            }
        }

        private void FollowEyes(float dt)
        {
            if (!SubjectAlive)
            {
                StopSpectating();
                return;
            }
            Transform head = Subject.PlayerBones?.Head?.Original;
            Vector3 look = Subject.LookDirection;
            if (look.sqrMagnitude < 1e-4f)
            {
                look = Subject.Transform.rotation * Vector3.forward;
            }
            look.Normalize();
            Vector3 eyes = head != null ? head.position + Vector3.up * 0.06f : Subject.Transform.position + Vector3.up * 1.6f;
            _position = eyes + look * 0.1f;
            _velocity = Vector3.zero;
            Vector3 e = Quaternion.LookRotation(look, Vector3.up).eulerAngles;
            float t = dt <= 0f ? 1f : 1f - Mathf.Exp(-dt / 0.05f);
            _yaw = Mathf.LerpAngle(_yaw, e.y, t);
            _pitch = Mathf.Clamp(Mathf.LerpAngle(_pitch, NormalizePitch(e.x), t), -89f, 89f);
            _roll = 0f;
        }

        // Keeps the camera zoned inside the configured radius around the anchor.
        private Vector3 ClampToRadius(Vector3 p)
        {
            float radius = Radius;
            if (float.IsInfinity(radius))
            {
                return p;
            }
            Vector3 offset = p - _anchor;
            return offset.sqrMagnitude > radius * radius ? _anchor + offset.normalized * radius : p;
        }

        // Called each late frame: cooks the final pose (attachment, zoom) then writes it to the camera.
        public void Apply()
        {
            if (!Owned || _camera == null)
            {
                return;
            }

            if (!ExternallyDriven)
            {
                Quaternion rotation = Quaternion.Euler(_pitch, _yaw, _roll);
                Vector3 position = _position;
                if (Parented)
                {
                    Attachment.UpdateFrame(PhotoTime.Unscaled);
                    position = Attachment.FramePosition + Attachment.FrameRotation * _position;
                    rotation = Attachment.FrameRotation * rotation;
                }
                _appliedPosition = position;
                _appliedRotation = rotation;
                _appliedFov = EffectiveFov;
                _hasApplied = true;
            }

            WriteCamera();
        }

        private bool _projectionOverridden;

        public Matrix4x4? ProjectionOverride { get; set; }

        public struct Lens
        {
            public Vector2 Sensor;
            public float Focal;
            public Vector2 Shift;
        }

        public Lens? LensOverride { get; set; }

        private bool _lensOverridden;

        public CameraShake Shake { get; } = new CameraShake();

        private Vector3 _writtenPosition;

        // Applies shake (skipped with lens or projection overrides) and writes transform, lens and clip planes.
        // GG.
        private void WriteCamera()
        {
            Vector3 position = _appliedPosition;
            Quaternion rotation = _appliedRotation;
            if (!ProjectionOverride.HasValue && !LensOverride.HasValue)
            {
                Shake.Evaluate(ExternallyDriven, out Vector3 offset, out Quaternion shakeRotation);
                position += rotation * offset;
                rotation *= shakeRotation;
            }
            _writtenPosition = position;
            _transform.SetPositionAndRotation(position, rotation);
            if (LensOverride.HasValue)
            {
                Lens lens = LensOverride.Value;
                _camera.usePhysicalProperties = true;
                _camera.gateFit = UnityEngine.Camera.GateFitMode.None;
                _camera.sensorSize = lens.Sensor;
                _camera.focalLength = lens.Focal;
                _camera.lensShift = lens.Shift;
                _lensOverridden = true;
            }
            else
            {
                if (_lensOverridden)
                {
                    _camera.usePhysicalProperties = false;
                    _camera.lensShift = Vector2.zero;
                    _camera.ResetProjectionMatrix();
                    _lensOverridden = false;
                }
                _camera.fieldOfView = _appliedFov;
            }
            _camera.nearClipPlane = _near;
            _camera.farClipPlane = _far;
            if (ProjectionOverride.HasValue)
            {
                _camera.projectionMatrix = ProjectionOverride.Value;
                _projectionOverridden = true;
            }
            else if (_projectionOverridden)
            {
                _camera.ResetProjectionMatrix();
                _projectionOverridden = false;
            }
        }

        // Re-applies the pose right before rendering in case the game moved the camera after LateUpdate.
        private void OnBeforeRender()
        {
            if (!Owned || _camera == null || !_hasApplied)
            {
                return;
            }

            float drift = Vector3.Distance(_transform.position, _writtenPosition);
            if (drift > 0.001f || (!LensOverride.HasValue && Mathf.Abs(_camera.fieldOfView - _appliedFov) > 0.01f))
            {
                DriftCount++;
                LastDrift = drift;
                if (DriftCount == 1)
                {
                    PhotoLog.Warn($"Camera changed after LateUpdate (moved {drift:F3} m, fov {_camera.fieldOfView:F1}), re-applied before render.");
                }
            }
            WriteCamera();
        }

        public bool IsDrivenCameraCurrent => _camera != null && CameraManager.Instance.Camera == _camera;

        // Euler angles come back 0..360, this maps them to -180..180. Ez.
        public static float NormalizePitch(float x) => x > 180f ? x - 360f : x;
    }
}
