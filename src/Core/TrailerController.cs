using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using EFT;
using EFT.InputSystem;
using Trailer.Actors;
using Trailer.Camera;
using Trailer.Culling;
using Trailer.Lighting;
using Trailer.Pause;
using Trailer.Rendering;
using Trailer.UI;
using UnityEngine;

// Shot caller for a camera session: enter/exit, freeze, hotkeys, camera/path/recording playback, PMC movement
// scripts and fight/bot control. Lives on the GameWorld and drives the UI each frame.
namespace Trailer.Core
{
    // Every change a session makes is pushed on a restore stack so exit can undo it. Zero evidence left.
    internal sealed class TrailerController : MonoBehaviour
    {
        // _session lasts the whole session; _freezeStack only while frozen, so unfreezing undoes just that.
        // Surgical.
        private readonly RestoreStack _session = new RestoreStack();
        private readonly RestoreStack _freezeStack = new RestoreStack();
        private readonly RaidFreezeController _freeze = new RaidFreezeController();
        private readonly TimeDilation _dilation = new TimeDilation();
        private readonly PhotoCullingAnchor _culling = new PhotoCullingAnchor();
        private readonly Dictionary<Animator, AnimatorCullingMode> _playerAnimatorCulling =
            new Dictionary<Animator, AnimatorCullingMode>();
        private readonly ScreenshotController _screenshots = new ScreenshotController();
        private readonly PathVisuals _pathVisuals = new PathVisuals();
        private TrailerUI _ui;
        private Coroutine _dofRoutine;

        private Coroutine _enterRoutine;
        private PlayerStateSnapshot _snapshot;
        private Player _player;
        private bool _playerAnimatorCullingRestoreRegistered;
        private float _enteredAt;
        private float _sessionBaseTimeScale = 1f;
        private bool _everLive;
        private bool _gameSpeedOn;

        public static TrailerController Instance { get; private set; }

        public TrailerState State { get; private set; } = TrailerState.Inactive;
        public bool Frozen { get; private set; }
        public bool StartedLive { get; private set; }
        // Live means the raid keeps sweating away while the camera is out.
        public bool Live => State == TrailerState.Active && !Frozen;
        public bool CameraHasMouse { get; set; } = true;

        public PhotoCameraController Camera { get; } = new PhotoCameraController();
        public CameraBookmarks Bookmarks { get; } = new CameraBookmarks();
        public CameraMemoryList Memory { get; } = new CameraMemoryList();
        public PathSet Paths { get; } = new PathSet();
        public CameraPath Path => Paths.Active;
        public Trailer.Animation.SceneTimeline Timeline => _ui?.Timeline.Timeline;
        public CameraRecording Recording { get; } = new CameraRecording();
        public PlayerMovementScript MovementScript { get; } = new PlayerMovementScript();
        // Keyboard and mouse intent for the PMC (and bots), kept out of this class. Not its lane.
        public ActorInputController ActorInput { get; } = new ActorInputController();
        // Alt+Z undo and Alt+Shift+Z redo for camera path edits. Ez.
        public PathUndo PathHistory { get; } = new PathUndo();
        public Trailer.Spawning.FightDirector Fight { get; } = new Trailer.Spawning.FightDirector();
        public PathVisuals PathVisuals => _pathVisuals;
        public LightingStudio Lights { get; } = new LightingStudio();
        public PhotoEffects Effects { get; } = new PhotoEffects();
        public DepthOfFieldController Dof { get; } = new DepthOfFieldController();
        public DofRenderer DofRender { get; } = new DofRenderer();
        public VideoRecorder Video { get; } = new VideoRecorder();
        public OverlayController Overlays { get; } = new OverlayController();
        public PhotoDecor Decor { get; } = new PhotoDecor();
        public Trailer.Environment.TimeOfDayController TimeOfDay { get; } = new Trailer.Environment.TimeOfDayController();
        public Trailer.Environment.WeatherOverride Weather { get; } = new Trailer.Environment.WeatherOverride();
        public ActorManager Actors { get; } = new ActorManager();
        public WeaponHider Weapons { get; } = new WeaponHider();
        public BotFreezer BotFreeze { get; } = new BotFreezer();
        public Trailer.Spawning.BotSpawnService BotSpawns { get; } = new Trailer.Spawning.BotSpawnService();
        public PhotoCullingAnchor Culling => _culling;
        public ScreenshotController Screenshots => _screenshots;
        public RaidFreezeController Freeze => _freeze;
        public TimeDilation Dilation => _dilation;
        public RestoreStack Restores => _session;
        public RestoreStack FreezeRestores => _freezeStack;
        public Player Player => _player;
        public bool UiVisible { get; set; } = true;
        public string LastMessage { get; set; } = "";
        public List<string> LastExitFailures { get; private set; } = new List<string>();
        public List<string> LastSnapshotDiff { get; private set; } = new List<string>();
        public float ActiveSeconds => State == TrailerState.Active ? Time.unscaledTime - _enteredAt : 0f;
        public bool BsgCullingDisabled => FreezeFlags.BsgCullingDisabled;
        public bool Playback => Path.Playing || Recording.Playing || (_ui != null && _ui.Timeline.Timeline.Playing);

        private void Awake()
        {
            Instance = this;
            _ui = new TrailerUI(this);
        }

        private bool _guidePending;
        private bool _galleryOnEnter;
        private bool _galleryOnly;

        // Order matters, lock it in: modal windows first, then keys, then validity check, then camera driving. A separate
        // raid-clock hold, so the clock can stand still while the raid is live and even after the session ends.
        private readonly RaidTimerPause _clockHold = new RaidTimerPause();
        private bool _wasReplay;
        private bool _clockHoldWasFrozen;

        public bool RaidClockHeld => FreezeFlags.RaidClockHeld;

        public string RaidClockStatus => _clockHold.Status;

        // Turns the raid clock hold on or off. Held time is added back to the timer every frame, and the end-by-timer patch
        // stops the raid ending (no early gg), until this is turned off, the raid ends, or the client closes.
        public void SetRaidClockHeld(bool held)
        {
            if (held == FreezeFlags.RaidClockHeld)
            {
                return;
            }
            if (held)
            {
                if (!_clockHold.Begin())
                {
                    LastMessage = "Can't hold the raid clock: no raid timer found.";
                    return;
                }
                FreezeFlags.RaidClockHeld = true;
                LastMessage = "Raid clock held. The timer won't end the raid until you release it.";
                return;
            }
            FreezeFlags.RaidClockHeld = false;
            // A freeze is already shifting the timer, so do not double tap that time and count it twice.
            if (FreezeFlags.RaidTimerFrozen)
            {
                _clockHold.Skip();
            }
            _clockHold.End();
            LastMessage = "Raid clock running again.";
        }

        // Called every frame, even with no session open. A freeze shifts the timer itself, so only restart the step clock then.
        private void TickClockHold()
        {
            if (!FreezeFlags.RaidClockHeld)
            {
                return;
            }
            bool frozen = FreezeFlags.RaidTimerFrozen;
            // The frame a freeze ends, its own pause has already shifted the timer for this stretch, so skip it once.
            // No double dip.
            if (frozen || _clockHoldWasFrozen)
            {
                _clockHoldWasFrozen = frozen;
                _clockHold.Skip();
                return;
            }
            _clockHold.Tick();
        }

        private void Update()
        {
            TickClockHold();
            if (State == TrailerState.Active && _ui.ModalOpen)
            {
                _freeze.TickTimer();
                _ui.TickWindows();
                return;
            }
            HandleSessionKeys();
            if (State != TrailerState.Active)
            {
                return;
            }
            if (_galleryOnly && !_ui.Gallery.Open)
            {
                _galleryOnly = false;
                Exit("gallery closed");
                return;
            }

            if (!SessionValid(out string reason))
            {
                ForceExit(reason);
                return;
            }

            _freeze.TickTimer();
            Weapons.HidePmcWhileCamera = TrailerConfig.AutoHidePmcWeapon.Value && CameraHasMouse;
            Weapons.PmcCopyWeapon = () => Actors.Pmc?.InHandsWeapon;
            Weapons.Tick(_player, _session);
            PathHistory.Tick(Path, Time.unscaledTime);

            if (DofRender.Rendering)
            {
                if (TrailerConfig.UiExit.Value.IsDown() || TrailerConfig.ToggleKey.Value.IsDown())
                {
                    DofRender.Cancel();
                    LastMessage = "Cancelling DoF render...";
                }
                return;
            }

            if (!UiVisible)
            {
                InputContext.LeaveField();
            }
            bool typing = InputContext.Typing;
            bool leftFieldWithEsc = false;
            if (typing && (TrailerConfig.UiExit.Value.IsDown() || TrailerConfig.UiHide.Value.IsDown()))
            {
                leftFieldWithEsc = TrailerConfig.UiExit.Value.IsDown();
                InputContext.LeaveField();
                typing = false;
            }
            InputContext.Update(true, UiVisible);
            if (!typing && !leftFieldWithEsc)
            {
                HandleUndoKeys();
                if (HandleHotkeys())
                {
                    return;
                }
                if (UiVisible && _ui.PoseEditor.Open)
                {
                    _ui.PoseEditor.HandleKeys();
                }
                else if (UiVisible && !_ui.Spawner.Open && !_ui.Addons.Open && !_ui.Gallery.Open)
                {
                    _ui.HandleKeys();
                }
            }
            // While a PMC route or fight script plays, hand the user the camera (once, when playback starts) and smooth it.
            // Butter.
            bool replay = MovementScript.Playing || Fight.Playing;
            if (replay && !_wasReplay && TrailerConfig.ReplayCameraControl.Value)
            {
                CameraHasMouse = true;
            }
            _wasReplay = replay;
            Camera.SmoothingFloor = replay ? TrailerConfig.ReplayCameraSmoothing.Value : 0f;
            UpdateInputOwnership();
            InputContext.Update(true, UiVisible);

            _dilation.Tick();
            TimeOfDay.Tick(Frozen);
            float pathDt = TrailerConfig.PathUsesRealTime.Value ? PhotoTime.Unscaled : PhotoTime.Scaled;

            // Only one driver clutches the frame: timeline, recording, path, else the free camera.
            if (_ui.Timeline.Tick(out Vector3 tp, out Quaternion tr, out float tf))
            {
                Camera.DriveExternally(tp, tr, tf);
            }
            else if (Recording.Tick(pathDt, out Vector3 rp, out Quaternion rr, out float rf))
            {
                Camera.DriveExternally(rp, rr, rf);
            }
            else if (Path.Tick(pathDt))
            {
                Path.Evaluate(Path.EasedProgress, out Vector3 pp, out Quaternion pr, out float pf);
                Camera.DrivePathExternally(pp, pr, pf);
            }
            else if (Camera.ExternallyDriven)
            {
                Camera.EndExternalDrive();
            }
            // With the UI up, the mouse only looks while right button is held. Hold to peek.
            bool look = UiVisible ? Input.GetMouseButton(1) : CameraHasMouse;
            bool overUi = UiVisible && _ui.PointerOverUi;
            if (overUi)
            {
                _ui.Scroll(Input.mouseScrollDelta.y);
            }
            if (PoseMode)
            {
                bool fly = look && _ui.PoseEditor.AllowsFly;
                Camera.Tick(PhotoTime.Unscaled, fly, fly && !typing, fly && !overUi);
            }
            else
            {
                Camera.Tick(PhotoTime.Unscaled, look, !typing, !overUi);
            }
            // Keeps the followed keyframe stuck to the camera like a sweaty duo while editing.
            if (Path.FollowKey >= 0 && Path.FollowKey < Path.Keys.Count && !Playback)
            {
                PathKeyframe followed = Path.Keys[Path.FollowKey];
                // Only mark the path changed when the camera really moved, so a camping camera does not bump the version every
                // frame.
                if (followed.Position != Camera.Position || followed.Rotation != Camera.Rotation || !Mathf.Approximately(followed.Fov, Camera.Fov))
                {
                    followed.Position = Camera.Position;
                    followed.Rotation = Camera.Rotation;
                    followed.Fov = Camera.Fov;
                    Path.MarkDirty();
                }
            }
            Recording.TickRecord(PhotoTime.Unscaled, Camera.Position, Camera.Rotation, Camera.EffectiveFov);
            Actors.Tick();
            if (Camera.Camera != null)
            {
                Dof.Tick(Camera.Camera, Camera.OrbitTarget(), Camera.Attachment.Target, Time.unscaledDeltaTime);
            }
        }

        // Camera is applied late so it diffs whatever the game moved this frame and overrides it.
        private void LateUpdate()
        {
            if (State != TrailerState.Active)
            {
                return;
            }

            if (Live)
            {
                Fight.Tick(Time.deltaTime, BotSpawns.Spawned, _player);
            }
            else if (Fight.Playing)
            {
                Fight.Stop();
            }

            Camera.Apply();
            if (Camera.Camera != null)
            {
                Lights.UpdateFlash(_session, Camera.Camera.transform, _screenshots.Capturing || DofRender.Rendering);
            }

            Actors.LateTick(Camera.Camera);
            _ui.Spawner.LateTick();
            Vector3? playerCullingPosition = _player != null ? _player.Transform.position + Vector3.up : (Vector3?)null;
            _culling.Tick(Camera.Position, playerCullingPosition);
            _pathVisuals.Update(Path, !_screenshots.Capturing && !Playback && !DofRender.Rendering);

            if (Live && !CameraHasMouse && !UiVisible)
            {
                if (_cursorShown == true)
                {
                    GameCursor(false);
                }
                _cursorShown = null;
                return;
            }
            bool showCursor = UiVisible && !Input.GetMouseButton(1);
            if (_cursorShown != showCursor)
            {
                _cursorShown = showCursor;
                GameCursor(showCursor);
            }
        }

        private bool? _cursorShown;

        // Falls back to raw Unity cursor calls if the game's event is unavailable. Plan B locked in.
        private static void GameCursor(bool show)
        {
            try
            {
                EFT.GlobalEvents.GlobalEventsController.Instance.CreateCommonEvent<EFT.GlobalEvents.ToggleShowInGameCursorEvent>().Invoke(show);
            }
            catch (Exception ex)
            {
                PhotoLog.WarnOnce("gamecursor", "Game cursor switch failed, using Unity directly: " + ex.Message);
                Cursor.visible = show;
                Cursor.lockState = show ? CursorLockMode.None : CursorLockMode.Locked;
            }
        }

        // Draw order depends on mode, no mixups: video, screenshot, DoF render, then normal overlays and UI.
        private void OnGUI()
        {
            if (State != TrailerState.Active)
            {
                return;
            }
            if (Video.Recording)
            {
                if (Event.current.type == EventType.Repaint)
                {
                    Rect frame = CompositionOverlay.FrameScreenRect();
                    Overlays.DrawOnScreen(frame);
                    Decor.Draw(frame);
                }
                return;
            }
            if (_screenshots.Capturing || DofRender.HideOverlay)
            {
                if (_screenshots.DecorOnScreen)
                {
                    Decor.Draw(CompositionOverlay.FrameScreenRect());
                }
                return;
            }
            if (DofRender.Rendering)
            {
                if (Event.current.type == EventType.Repaint)
                {
                    HudTheme.Ensure();
                    float w = Screen.width * 0.3f;
                    var bar = new Rect((Screen.width - w) * 0.5f, Screen.height - 40f, w, 6f);
                    HudTheme.Fill(bar, HudTheme.P.RowFill);
                    HudTheme.Fill(new Rect(bar.x, bar.y, w * DofRender.Progress, bar.height), HudTheme.P.Highlight);
                    GUI.Label(new Rect(bar.x, bar.y - 22f, w, 20f), $"DOF RENDER {DofRender.Progress * 100f:0}%   ({TrailerConfig.UiExit.Value} to cancel)", HudTheme.HudSmall);
                }
                return;
            }
            if (Event.current.type == EventType.Repaint)
            {
                CompositionOverlay.DrawLetterbox();
                Overlays.DrawOnScreen(CompositionOverlay.FrameScreenRect());
                Decor.Draw(CompositionOverlay.FrameScreenRect());
                if (UiVisible || TrailerConfig.GuidesWhenUiHidden.Value)
                {
                    CompositionOverlay.DrawGuides();
                }
                if (UiVisible && Dof.FocusPoint.HasValue && Camera.Camera != null)
                {
                    DrawFocusMarker(Dof.FocusPoint.Value);
                }
            }
            bool modal = _ui.ModalOpen;
            bool enabledBefore = GUI.enabled;
            GUI.enabled = !modal;
            if (UiVisible || modal)
            {
                _ui.DrawPathEditor();
                _ui.PoseEditor.DrawGizmos();
                _ui.Draw();
            }
            GUI.enabled = enabledBefore;
            _ui.DrawWindows();
            DrawExitConfirm();
        }

        private void DrawFocusMarker(Vector3 world)
        {
            Vector3 s = ScreenSpace.WorldToScreen(Camera.Camera, world);
            if (s.z <= 0f)
            {
                return;
            }
            HudTheme.Ensure();
            var c = new Vector2(s.x, Screen.height - s.y);
            Color col = HudTheme.P.Highlight;
            const float r = 14f;
            const float l = 6f;
            HudTheme.Fill(new Rect(c.x - r, c.y - r, l, 1f), col);
            HudTheme.Fill(new Rect(c.x - r, c.y - r, 1f, l), col);
            HudTheme.Fill(new Rect(c.x + r - l, c.y - r, l, 1f), col);
            HudTheme.Fill(new Rect(c.x + r, c.y - r, 1f, l), col);
            HudTheme.Fill(new Rect(c.x - r, c.y + r, l, 1f), col);
            HudTheme.Fill(new Rect(c.x - r, c.y + r - l, 1f, l), col);
            HudTheme.Fill(new Rect(c.x + r - l, c.y + r, l, 1f), col);
            HudTheme.Fill(new Rect(c.x + r, c.y + r - l, 1f, l + 1f), col);
            HudTheme.Fill(new Rect(c.x - 1f, c.y - 1f, 3f, 3f), col);
        }

        private void OnDestroy()
        {
            StopVideo(raidEnding: true);
            if (FreezeFlags.RaidClockHeld)
            {
                FreezeFlags.RaidClockHeld = false;
                _clockHold.End();
            }
            ForceExit("controller destroyed (raid end / scene unload)");
            BotFreeze.Release("raid end");
            _pathVisuals.Destroy();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        // Runs even when inactive, since these keys are what start a session. Queue up.
        private void HandleSessionKeys()
        {
            if (TrailerConfig.BotFreezeKey.Value.IsDown() && !InputContext.Typing)
            {
                ToggleBotFreeze();
            }
            BotFreeze.Tick();
            BotSpawns.Tick();

            if (TickExitConfirm())
            {
                return;
            }

            if (TrailerConfig.ToggleKey.Value.IsDown())
            {
                switch (State)
                {
                    case TrailerState.Inactive:
                        TryStart(frozen: true);
                        break;
                    case TrailerState.Active when !Frozen:
                        SetFrozen(true);
                        break;
                    // Toggle rotates live -> frozen -> live; a session that started frozen exits instead.
                    case TrailerState.Active when StartedLive:
                        SetFrozen(false);
                        break;
                    case TrailerState.Active:
                        RequestExit("user");
                        break;
                    default:
                        PhotoLog.Verbose("Toggle ignored while " + State);
                        break;
                }
            }

            if (TrailerConfig.GalleryKey.Value.IsDown() && State == TrailerState.Inactive)
            {
                _galleryOnEnter = true;
                TryStart(frozen: true);
                // Still inactive means the start was refused, so the gallery request must not wait for the next F10.
                if (State == TrailerState.Inactive)
                {
                    _galleryOnEnter = false;
                }
            }

            if (TrailerConfig.UnsnapKey.Value.IsDown())
            {
                if (State == TrailerState.Inactive)
                {
                    TryStart(frozen: false);
                }
                else if (State == TrailerState.Active)
                {
                    RequestExit("camera snapped back");
                }
            }
        }

        public void ToggleBotFreeze()
        {
            BotFreeze.Toggle();
            string msg = BotFreeze.Active ? $"Bots frozen ({BotFreeze.Count}). Press {TrailerConfig.BotFreezeKey.Value} to release." : "Bots released.";
            LastMessage = msg;
            if (State != TrailerState.Active)
            {
                try
                {
                    EFT.Communications.NotificationManager.DisplayMessageNotification("Trailer: " + msg);
                }
                catch (Exception ex)
                {
                    PhotoLog.Verbose("Notification failed: " + ex.Message);
                }
            }
        }

        // Checked every frame so death or raid end cleans up the session. Gg, tidy up.
        private bool SessionValid(out string reason)
        {
            reason = null;
            GameWorld world = GameContext.World;
            if (world == null || _player == null || _player.HealthController == null || !_player.HealthController.IsAlive)
            {
                reason = "player or world no longer available";
                return false;
            }
            if (world is HideoutGameWorld)
            {
                if (!TrailerConfig.AllowInHideout.Value)
                {
                    reason = "Hideout sessions disabled";
                    return false;
                }
                return true;
            }
            if (GameContext.Game == null || GameContext.Game.Status != GameStatus.Started)
            {
                reason = "raid no longer running";
                return false;
            }
            return true;
        }

        private void TryStart(bool frozen)
        {
            if (!TrailerConfig.GuideDone.Value)
            {
                frozen = true;
                _guidePending = true;
            }
            _player = GameContext.MainPlayer;
            if (!SessionValid(out string reason))
            {
                LastMessage = "Trailer unavailable: " + reason + ".";
                PhotoLog.Info(LastMessage);
                _player = null;
                return;
            }
            _enterRoutine = StartCoroutine(EnterRoutine(frozen));
        }

        // Coroutine so setup can wait a few frames; any failed step aborts and restores everything. Clean
        // remake.
        private IEnumerator EnterRoutine(bool frozen)
        {
            bool completed = false;
            State = TrailerState.Entering;
            StartedLive = !frozen;
            _everLive = !frozen;
            Frozen = false;
            _gameSpeedOn = false;
            _sessionBaseTimeScale = Time.timeScale;
            _freeze.Reset();
            LastExitFailures = new List<string>();
            LastSnapshotDiff = new List<string>();

            try
            {
                State = TrailerState.Snapshotting;
                if (!Step("player snapshot", () => _snapshot = PlayerStateSnapshot.Capture(_player))) yield break;
                if (!Step("cursor", RegisterCursorRestore)) yield break;
                if (!Step("input ownership", RegisterInputOwnershipRestore)) yield break;

                State = TrailerState.Freezing;
                if (frozen)
                {
                    if (!Step("freeze (gameplay layers)", () => FreezeGameplayLayers(_freezeStack))) yield break;
                }
                else if (TrailerConfig.ProtectPlayerWhileUnsnapped.Value)
                {
                    if (!Step("live damage protection", () => _freeze.EnableDamageBlock(_session, "live"))) yield break;
                }

                if (TrailerConfig.SwitchToThirdPerson.Value)
                {
                    if (!Step("third-person view", SwitchToThirdPerson)) yield break;
                    if (frozen)
                    {
                        int frames = TrailerConfig.SettleFrames.Value;
                        for (int i = 0; i < frames; i++)
                        {
                            yield return null;
                            if (!SessionValid(out string why))
                            {
                                PhotoLog.Warn("Session became invalid while entering: " + why);
                                yield break;
                            }
                        }
                    }
                }

                if (frozen)
                {
                    if (!Step("freeze (world)", () => { _freeze.FreezeWorld(_freezeStack); TimeOfDay.Hold(_freezeStack); HoldAnimators(_freezeStack); })) yield break;
                    Frozen = true;
                }

                string cameraError = null;
                // Acquire reports its error through cameraError, rethrown so Step handles it. Clean comms.
                if (!Step("camera ownership", () =>
                    {
                        if (!Camera.Acquire(_player, _session, out cameraError))
                        {
                            throw new InvalidOperationException(cameraError);
                        }
                    }))
                {
                    yield break;
                }

                TimeOfDay.ResetSession();

                // Forget any LOD handle left over from an old lobby (previous session).
                _lodHandle = null;

                Actors.ResetSession();
                Weather.ResetSession();
                Animation.GearRackPoseLibrary.Refresh();
                Animation.BodyClipLibrary.Refresh(Player);
                Step("effects discovery", () =>
                {
                    Effects.Probe(Camera.Camera, _session);
                    Dof.Probe(Camera.Camera, _session);
                    OverlayLibrary.Refresh();
                });

                if (TrailerConfig.CameraAnchoredVolumes.Value)
                {
                    _culling.RestorePoint = () => _everLive && _player != null ? _player.Transform.position + Vector3.up : (Vector3?)null;
                    Step("camera-anchored culling", () => _culling.Activate(_session));
                }
                if (frozen || TrailerConfig.HideHudWhenUnsnapped.Value)
                {
                    Step("hide HUD", () => HudController.Hide(_session));
                }

                CameraHasMouse = frozen || TrailerConfig.CameraMouseOnUnsnap.Value;
                _enteredAt = Time.unscaledTime;
                State = TrailerState.Active;
                completed = true;
                if (_galleryOnEnter && !_guidePending)
                {
                    _galleryOnly = true;
                    UiVisible = true;
                    _ui.Gallery.Show();
                }
                _galleryOnEnter = false;
                if (_guidePending)
                {
                    _guidePending = false;
                    UiVisible = true;
                    _ui.OpenGuide();
                }
                LastMessage = frozen ? "Trailer active (frozen)." : "Camera unsnapped (live).";
                PhotoLog.Info((frozen ? "Trailer entered (frozen)" : "Camera unsnapped (live)") + ". Layers: " + string.Join("; ", Describe(_freeze.LayerStatus)));
            }
            finally
            {
                _enterRoutine = null;
                if (!completed)
                {
                    _galleryOnEnter = false;
                    PhotoLog.Warn("Enter failed, restoring.");
                    RestoreAll("enter aborted");
                }
            }
        }

        // Gameplay-side freeze: damage, input, bots, raid timer. World freeze is handled by a separate
        // teammate.
        private void FreezeGameplayLayers(RestoreStack stack)
        {
            _freeze.EnableDamageBlock(stack, "freeze");
            _freeze.EnableInputBlock(stack);
            _freeze.FreezeBots(stack);
            _freeze.PauseRaidTimer(stack);
            if (TrailerConfig.RelaxEmptyHands.Value && _player != null)
            {
                _relaxedArms.Enable(_player);
                stack.Push("relaxed arms", _relaxedArms.Disable);
            }
        }

        private readonly RelaxedArms _relaxedArms = new RelaxedArms();

        // Freeze or unfreeze while the session stays open; a whiffed freeze gets rolled back.
        public void SetFrozen(bool frozen, bool preservePhotoActors = false)
        {
            if (State != TrailerState.Active || frozen == Frozen)
            {
                return;
            }

            if (frozen)
            {
                if (Step("freeze", () =>
                    {
                        FreezeGameplayLayers(_freezeStack);
                        _freeze.FreezeWorld(_freezeStack);
                        HoldAnimators(_freezeStack);
                        TimeOfDay.Hold(_freezeStack);
                    }))
                {
                    Frozen = true;
                    CameraHasMouse = true;
                    LastMessage = "Scene frozen.";
                }
                else
                {
                    UnwindFreeze();
                }
                return;
            }

            UnwindFreeze();
            _everLive = true;
            if (!preservePhotoActors)
            {
                Actors.RemoveAll();
            }
            LastMessage = "Scene live.";
        }

        private void UnwindFreeze()
        {
            List<string> failures = _freezeStack.UnwindAll();
            LastExitFailures.AddRange(failures);
            Frozen = false;
            _freeze.MarkUnfrozen();
            _dilation.Reapply();
        }

        // Runs one setup step and turns a whiff (exception) into a message plus false.
        private bool Step(string name, Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                LastMessage = $"Trailer step failed ({name}): {ex.Message}";
                PhotoLog.Error($"Step '{name}' failed: {ex}");
                return false;
            }
        }

        private void RegisterCursorRestore()
        {
            _cursorShown = null;
            _session.Push("cursor", () =>
            {
                GameCursor(false);
                _cursorShown = null;
            });
        }

        private void RegisterInputOwnershipRestore()
        {
            _session.Push("live input ownership", () =>
            {
                FreezeFlags.PlayerLookBlocked = false;
                FreezeFlags.PlayerCommandsBlocked = false;
                FreezeFlags.PlayerMoveBlocked = false;
                InputContext.Reset();
            });
        }

        // Only blocks the player's input while live; frozen mode already has that angle covered elsewhere.
        private void UpdateInputOwnership()
        {
            bool live = Live;
            FreezeFlags.PlayerLookBlocked = live && (CameraHasMouse || UiVisible);
            FreezeFlags.PlayerCommandsBlocked = live && ((CameraHasMouse && TrailerConfig.BlockPlayerCommandsWithMouse.Value) || UiVisible);
            FreezeFlags.PlayerMoveBlocked = live && (UiVisible || CameraHasMouse);
        }

        private void SwitchToThirdPerson()
        {
            Player player = _player;
            EPointOfView previous = player.PointOfView;
            if (previous == EPointOfView.ThirdPerson)
            {
                return;
            }
            _session.Push("point of view", () =>
            {
                if (player != null && player.HealthController != null && player.HealthController.IsAlive)
                {
                    player.PointOfView = previous;
                }
            });
            player.PointOfView = EPointOfView.ThirdPerson;
        }

        // Each reset runs in its own guard so one choke does not stop the rest.
        public void ResetToDefaults(bool clearScene)
        {
            if (State != TrailerState.Active)
            {
                return;
            }
            var failed = new List<string>();
            void Run(string name, Action action)
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    failed.Add(name);
                    PhotoLog.Warn($"Reset of {name} failed: {ex.Message}");
                }
            }

            Run("paths", () => { Paths.StopAll(); Recording.StopPlayback(); MovementScript.StopPlayback(); MovementScript.End(); Fight.ResetSession(); });
            Run("camera", Camera.ResetLens);
            Run("effects", Effects.ResetAll);
            Run("depth of field", () => { Dof.ResetSettings(); DofRender.ResetSettings(); });
            Run("overlays", () => { Overlays.Clear(); Overlays.FrameOpacity = 1f; });
            Run("decorations", Decor.Reset);
            Run("frame", () =>
            {
                ResetEntry(TrailerConfig.Guides);
                ResetEntry(TrailerConfig.GuideOpacity);
                ResetEntry(TrailerConfig.HorizonLine);
                ResetEntry(TrailerConfig.FrameAspectRatio);
                ResetEntry(TrailerConfig.LetterboxOpacity);
                ResetEntry(TrailerConfig.CropToFrame);
            });
            Run("flash", Lights.ResetFlash);
            Run("time of day", TimeOfDay.Revert);
            Run("weather", Weather.Revert);
            Run("game speed", () => SetGameSpeedEnabled(false));
            Run("LOD boost", () => SetLodBoost(false));
            if (clearScene)
            {
                Run("characters", () => { Actors.RemoveAll(); Actors.SetSurroundingHidden(false, _player, _session); });
                Run("lights", Lights.RemoveAll);
                Run("spawned bots", BotSpawns.DespawnSessionBots);
            }

            LastMessage = failed.Count == 0
                ? (clearScene ? "Everything reset to default and the scene cleared." : "Everything reset to default.")
                : "Reset to default, except: " + string.Join(", ", failed) + " (see log).";
            PhotoLog.Info(LastMessage);
        }

        // Puts a config value back to its default. Ez reset.
        private static void ResetEntry<T>(ConfigEntry<T> entry)
        {
            entry.Value = (T)entry.DefaultValue;
        }

        private bool _uiBeforeVideo;

        // Video locks in a fixed time step and hides the UI, both restored when stopping.
        public void ToggleVideo()
        {
            if (State != TrailerState.Active)
            {
                return;
            }
            if (Video.Recording)
            {
                Video.Stop();
                PhotoTime.FixedStep = 0f;
                UiVisible = _uiBeforeVideo;
                LastMessage = "Recording stopped. Finishing the video...";
                return;
            }
            if (!Video.Start(this, out string error))
            {
                LastMessage = "Can't record: " + error;
                return;
            }
            PhotoTime.FixedStep = Video.FrameStep;
            _uiBeforeVideo = UiVisible;
            UiVisible = false;
            LastMessage = $"Recording. Press {TrailerConfig.VideoRecordKey.Value} to stop.";
        }

        // On raid end the video is aborted (gg), otherwise stopped so it can finish writing.
        private void StopVideo(bool raidEnding)
        {
            if (!Video.Recording && !Video.Finishing)
            {
                return;
            }
            if (raidEnding)
            {
                Video.Abort();
            }
            else if (Video.Recording)
            {
                Video.Stop();
            }
            PhotoTime.FixedStep = 0f;
        }

        private const float ExitConfirmSeconds = 5f;
        private float _exitConfirmUntil = -1f;
        private string _exitConfirmReason;

        public bool ExitConfirmOpen => _exitConfirmUntil > 0f && Time.unscaledTime < _exitConfirmUntil;

        // Asks for confirmation first if enabled; a second request while the prompt is open confirms. Double
        // tap.
        public void RequestExit(string reason)
        {
            if (State != TrailerState.Active)
            {
                return;
            }
            if (!TrailerConfig.ConfirmExit.Value || ExitConfirmOpen)
            {
                CancelExitConfirm();
                Exit(reason);
                return;
            }
            _exitConfirmReason = reason;
            _exitConfirmUntil = Time.unscaledTime + ExitConfirmSeconds;
        }

        public void CancelExitConfirm()
        {
            _exitConfirmUntil = -1f;
            _exitConfirmReason = null;
        }

        private bool TickExitConfirm()
        {
            if (_exitConfirmUntil <= 0f)
            {
                return false;
            }
            if (Time.unscaledTime >= _exitConfirmUntil || State != TrailerState.Active)
            {
                CancelExitConfirm();
                return false;
            }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                string reason = _exitConfirmReason ?? "user";
                CancelExitConfirm();
                Exit(reason);
                return true;
            }
            if (Input.GetKeyDown(KeyCode.Backspace))
            {
                CancelExitConfirm();
                return true;
            }
            return false;
        }

        private void DrawExitConfirm()
        {
            if (!ExitConfirmOpen)
            {
                return;
            }
            HudTheme.Ensure();
            float w = 460f;
            float h = 170f;
            var box = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            if (Event.current.type == EventType.Repaint)
            {
                HudTheme.Fill(new Rect(0f, 0f, Screen.width, Screen.height), new Color(0f, 0f, 0f, 0.35f));
                HudTheme.Fill(box, HudTheme.P.TabFill);
                HudTheme.Border(box, HudTheme.P.Highlight, 2f);
            }
            GUI.Label(new Rect(box.x + 20f, box.y + 14f, w - 40f, 34f), Locale.T("Leave Trailer?"), HudTheme.Title);
            string keys = $"{TrailerConfig.UiExit.Value} / {TrailerConfig.ToggleKey.Value} / Enter";
            GUI.Label(new Rect(box.x + 20f, box.y + 52f, w - 40f, 44f),
                Locale.T("The scene unfreezes and every Trailer change is undone. Press the key again or Enter to leave, Backspace to stay.") + "\n" + keys,
                HudTheme.Note);
            float bw = (w - 60f) * 0.5f;
            if (UI.SpawnerWindow.Button(new Rect(box.x + 20f, box.yMax - 50f, bw, 34f), "LEAVE", true))
            {
                string reason = _exitConfirmReason ?? "user";
                CancelExitConfirm();
                Exit(reason);
            }
            else if (UI.SpawnerWindow.Button(new Rect(box.x + 40f + bw, box.yMax - 50f, bw, 34f), "STAY", false))
            {
                CancelExitConfirm();
            }
        }

        public void Exit(string reason)
        {
            if (State != TrailerState.Active)
            {
                return;
            }
            RestoreAll(reason);
        }

        public void ForceExit(string reason)
        {
            if (State == TrailerState.Inactive && _session.PendingCount == 0 && _freezeStack.PendingCount == 0)
            {
                return;
            }
            if (_enterRoutine != null)
            {
                StopCoroutine(_enterRoutine);
                _enterRoutine = null;
            }
            RestoreAll(reason);
        }

        // The one and only teardown path: stop playback, undo freeze then session, reset flags, check
        // snapshot.
        private void RestoreAll(string reason)
        {
            if (State == TrailerState.Restoring)
            {
                return;
            }

            RaidYamlExporter.Flush(this);
            State = TrailerState.Exiting;
            PhotoLog.Info("Leaving Trailer: " + reason);
            if (_dofRoutine != null)
            {
                StopCoroutine(_dofRoutine);
                _dofRoutine = null;
            }
            StopVideo(raidEnding: false);
            DofRender.Abort(Camera, _screenshots);
            Paths.StopAll();
            Recording.StopPlayback();
            Recording.End();
            MovementScript.StopPlayback();
            MovementScript.End();
            Fight.Stop();

            try
            {
                _ui.Spawner.Close();
                _ui.Addons.Close();
                _ui.Gallery.Close();
                _ui.PoseEditor.Close();
                _ui.Timeline.Close();
                BotSpawns.DespawnSessionBots();
            }
            catch (Exception ex)
            {
                PhotoLog.Warn("Bot spawner cleanup failed: " + ex.Message);
            }

            State = TrailerState.Restoring;
            // Freeze layers are undone before the session stack. Order diff.
            LastExitFailures = _freezeStack.UnwindAll();
            LastExitFailures.AddRange(_session.UnwindAll());
            Actors.ResetSession();
            Weapons.ResetSession();
            Frozen = false;
            _gameSpeedOn = false;

            FreezeFlags.ClearAll();
            // Clutch safety net in case a time scale restore was missed.
            if (Time.timeScale != _sessionBaseTimeScale)
            {
                PhotoLog.Warn($"timeScale {Time.timeScale} after restore; forcing {_sessionBaseTimeScale}.");
                Time.timeScale = _sessionBaseTimeScale > 0f ? _sessionBaseTimeScale : 1f;
            }

            try
            {
                // Diff is only meaningful if the raid never ran live during the session, else cooked.
                if (_snapshot != null && !_everLive)
                {
                    LastSnapshotDiff = _snapshot.Diff(_player);
                    if (LastSnapshotDiff.Count > 0)
                    {
                        PhotoLog.Warn("State check found differences: " + string.Join("; ", LastSnapshotDiff));
                    }
                }
            }
            catch (Exception ex)
            {
                PhotoLog.Warn("State check failed: " + ex.Message);
            }

            _snapshot = null;
            _pathVisuals.Destroy();
            LastMessage = LastExitFailures.Count == 0 ? "Trailer exited cleanly." : $"Trailer exited but couldn't undo {LastExitFailures.Count} change(s). See log.";
            State = TrailerState.Inactive;
        }

        // Returns true only when the frame's input was consumed by leaving the session. Alt+Z undoes the last path
        // edit, Alt+Shift+Z redoes it. Both ignored while a path is playing or a field has focus.
        private void HandleUndoKeys()
        {
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (!alt || !Input.GetKeyDown(KeyCode.Z))
            {
                return;
            }
            if (Path.Playing)
            {
                LastMessage = "Stop the path before undoing.";
                return;
            }
            bool redo = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            // Stop following first, or the next frame griefs you by writing the camera pose back over the
            // restored key. Only when there is something to undo, so an empty Alt+Z does not silently end
            // follow mode.
            if ((redo ? PathHistory.RedoCount : PathHistory.UndoCount) > 0)
            {
                Path.FollowKey = -1;
            }
            bool done = redo ? PathHistory.Redo(Path) : PathHistory.Undo(Path);
            LastMessage = done
                ? (redo ? "Redid the last path change." : "Undid the last path change.")
                : (redo ? "Nothing to redo." : "Nothing to undo.");
        }

        private bool HandleHotkeys()
        {
            bool menu = InputContext.MenuActive;
            bool gameBlocked = InputContext.GameKeysBlocked;
            bool aliases = TrailerConfig.WasdAlias.Value && FreezeFlags.InputBlocked && !menu;

            if (TrailerConfig.VideoRecordKey.Value.IsDown())
            {
                ToggleVideo();
                return false;
            }

            // Esc backs out of the topmost open window before it can exit the session. No rage quit.
            if (TrailerConfig.UiExit.Value.IsDown() && _ui.Spawner.Open)
            {
                _ui.Spawner.Back();
                return false;
            }
            if (TrailerConfig.UiExit.Value.IsDown() && _ui.Addons.Open)
            {
                _ui.Addons.Back();
                return false;
            }
            if (TrailerConfig.UiExit.Value.IsDown() && _ui.Gallery.Open)
            {
                _ui.Gallery.Back();
                return false;
            }
            if (TrailerConfig.UiExit.Value.IsDown() && _ui.PoseEditor.Open)
            {
                _ui.PoseEditor.Back();
                return false;
            }
            if (TrailerConfig.TimelineKey.Value.IsDown())
            {
                _ui.Timeline.Toggle();
                UiVisible = true;
                return false;
            }
            if (TrailerConfig.TimelinePlayKey.Value.IsDown() && _ui.Timeline.Open)
            {
                _ui.Timeline.PlayPause();
                return false;
            }
            if (TrailerConfig.PoseEditorKey.Value.IsDown())
            {
                if (_ui.PoseEditor.Open)
                {
                    _ui.PoseEditor.Close();
                }
                else
                {
                    _ui.PoseEditor.Show(null);
                    UiVisible = true;
                }
                return false;
            }
            if (TrailerConfig.PoseModeKey.Value.IsDown())
            {
                if (_ui.PoseEditor.Open && UiVisible)
                {
                    _ui.PoseEditor.Close();
                    LastMessage = "Left Pose Mode.";
                }
                else
                {
                    UiVisible = true;
                    _ui.PoseEditor.Show(null);
                }
                return false;
            }
            if (PoseMode)
            {
                if (TrailerConfig.UiToggleKey.Value.IsDown())
                {
                    UiVisible = false;
                    InputContext.LeaveField();
                    PhotoLog.Info("UI hidden in Pose Mode (" + TrailerConfig.UiToggleKey.Value + ").");
                }
                return false;
            }
            if (TrailerConfig.UiExit.Value.IsDown() && (menu || FreezeFlags.InputBlocked))
            {
                RequestExit("Esc");
                return true;
            }
            bool fullWindow = _ui.Spawner.Open || _ui.Addons.Open || _ui.Gallery.Open;
            if (TrailerConfig.UiToggleKey.Value.IsDown()
                || (TrailerConfig.UiHide.Value.IsDown() && (menu || gameBlocked) && !fullWindow))
            {
                UiVisible = !UiVisible;
                InputContext.LeaveField();
                PhotoLog.Info($"UI {(UiVisible ? "shown" : "hidden")} ({(TrailerConfig.UiToggleKey.Value.IsDown() ? TrailerConfig.UiToggleKey.Value.ToString() : TrailerConfig.UiHide.Value.ToString())}).");
            }
            else if (Input.GetKeyDown(TrailerConfig.UiToggleKey.Value.MainKey))
            {
                PhotoLog.Info($"{TrailerConfig.UiToggleKey.Value} ignored, another key was held.");
            }
            if (TrailerConfig.ScreenshotKey.Value.IsDown() || (menu && TrailerConfig.UiPhoto.Value.IsDown()))
            {
                TakeScreenshot();
            }
            if (TrailerConfig.GalleryKey.Value.IsDown() && !PoseMode && !_ui.PoseEditor.Open && !_ui.Spawner.Open && !_ui.Addons.Open)
            {
                if (_ui.Gallery.Open)
                {
                    _ui.Gallery.Close();
                }
                else
                {
                    UiVisible = true;
                    _ui.Gallery.Show();
                }
            }
            // WASD aliases for orbit and tripod only clock in while input is blocked.
            if (aliases && Input.GetKeyDown(KeyCode.F)) Camera.ToggleOrbit();
            if (aliases && Input.GetKeyDown(KeyCode.T)) Camera.ToggleTripod();

            if (TrailerConfig.CameraMouseKey.Value.IsDown())
            {
                if (Frozen)
                {
                    LastMessage = "The mouse always flies the camera while frozen.";
                }
                else
                {
                    CameraHasMouse = !CameraHasMouse;
                    if (!CameraHasMouse)
                    {
                        EnsurePlayerAnimatorsAlwaysUpdate();
                    }
                    LastMessage = CameraHasMouse ? "Mouse controls the camera." : "Mouse controls your PMC.";
                }
            }
            if (TrailerConfig.ChangeGameSpeedKey.Value.IsDown())
            {
                ToggleGameSpeed();
            }

            if (TrailerConfig.AttachKey.Value.IsDown())
            {
                Camera.Attach(out string message);
                LastMessage = message;
            }
            if (TrailerConfig.DetachKey.Value.IsDown())
            {
                Camera.DetachKeepingPose();
                LastMessage = "Detached.";
            }

            if (TrailerConfig.MemoryAdd.Value.IsDown())
            {
                Memory.Add(Camera.CurrentPose);
                LastMessage = $"Memory position {Memory.Count} stored.";
            }
            if (TrailerConfig.MemoryAdvance.Value.IsDown() && Memory.Advance(out CameraPose memoryPose))
            {
                Camera.Mode = CameraMode.Free;
                Camera.SetPose(memoryPose);
                LastMessage = $"Memory position {Memory.Index + 1}/{Memory.Count}.";
            }
            if (TrailerConfig.MemoryClear.Value.IsDown())
            {
                Memory.Clear();
                LastMessage = "Camera memory cleared.";
            }

            if (TrailerConfig.CreateKeyframe.Value.IsDown()) AddKeyframe();
            if (TrailerConfig.PathDeleteNode.Value.IsDown()) DeleteKeyframe();
            if (TrailerConfig.BeginRecording.Value.IsDown())
            {
                if (Recording.Recording) EndRecording();
                else BeginRecording(false);
            }
            if (TrailerConfig.RecordPlayerMovement.Value.IsDown())
            {
                if (MovementScript.Recording) EndPlayerMovementRecording();
                else BeginPlayerMovementRecording();
            }
            if (TrailerConfig.PlayPlayerMovement.Value.IsDown())
            {
                if (MovementScript.Playing) StopPlayerMovementPlayback();
                else PlayPlayerMovement();
            }
            if (TrailerConfig.ContinueRecording.Value.IsDown()) BeginRecording(true);
            if (TrailerConfig.EndRecording.Value.IsDown()) EndRecording();
            if (TrailerConfig.PlayRecording.Value.IsDown())
            {
                if (Recording.Playing)
                {
                    Recording.StopPlayback();
                    LastMessage = "Recording stopped.";
                }
                else
                {
                    PlayRecording();
                }
            }

            if (TrailerConfig.PathPrevNode.Value.IsDown()) SelectKeyframe(Path.SelectedNode - 1);
            if (TrailerConfig.PathNextNode.Value.IsDown()) SelectKeyframe(Path.SelectedNode + 1);
            if (TrailerConfig.PathFirstNode.Value.IsDown()) SelectKeyframe(0);
            if (TrailerConfig.PathLastNode.Value.IsDown()) SelectKeyframe(Path.Keys.Count - 1);
            if (TrailerConfig.PathReplaceNode.Value.IsDown()) ReplaceKeyframe();
            if (TrailerConfig.PathInsertBefore.Value.IsDown()) InsertKeyframe(before: true);
            if (TrailerConfig.PathInsertAfter.Value.IsDown()) InsertKeyframe(before: false);
            if (TrailerConfig.FrameStepKey.Value.IsDown()) StepFrames(FrameStepCount);

            // Alt+digit cuts between paths during playback (quick swap), otherwise it recalls a bookmark.
            int digit = AltDigitDown();
            if (digit >= 0)
            {
                if (Path.Playing && TrailerConfig.PathCutKeys.Value)
                {
                    if (Paths.CutTo(digit))
                    {
                        LastMessage = "Cut to " + Path.Name;
                    }
                }
                else
                {
                    HandleBookmark(digit);
                }
            }
            return false;
        }

        public bool PoseMode => State == TrailerState.Active && UiVisible && _ui != null && _ui.PoseEditor.Open;

        public bool PointerOverUi => UiVisible && _ui != null && _ui.PointerOverUi;

        private static bool Shift => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        private static bool Ctrl => Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

        // Returns the 0-based digit pressed with Alt held, or -1 if you whiffed.
        private static int AltDigitDown()
        {
            if (!(Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) || Input.GetKey(KeyCode.AltGr)))
            {
                return -1;
            }
            for (int i = 0; i < 9; i++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1 + i))
                {
                    return i;
                }
            }
            return -1;
        }

        public void DeleteKeyframe()
        {
            int selected = Path.SelectedNode;
            if (selected < 0 || selected >= Path.Keys.Count)
            {
                LastMessage = "Select a keyframe first.";
                return;
            }
            Path.RemoveAt(selected);
            LastMessage = $"Keyframe {selected} deleted.";
        }

        public void InsertKeyframe(bool before)
        {
            var key = new PathKeyframe { Position = Camera.Position, Rotation = Camera.Rotation, Fov = Camera.Fov };
            int selected = Path.SelectedNode;
            if (selected < 0 || selected >= Path.Keys.Count)
            {
                Path.Add(key);
                Path.SelectedNode = Path.Keys.Count - 1;
            }
            else
            {
                int index = before ? selected : selected + 1;
                Path.InsertAt(index, key);
                Path.SelectedNode = index;
            }
            LastMessage = $"Keyframe {Path.SelectedNode} inserted.";
        }

        public void ReplaceKeyframe()
        {
            int selected = Path.SelectedNode;
            if (selected < 0 || selected >= Path.Keys.Count)
            {
                LastMessage = "Select a keyframe first.";
                return;
            }
            Path.Replace(selected, new PathKeyframe { Position = Camera.Position, Rotation = Camera.Rotation, Fov = Camera.Fov });
            LastMessage = $"Keyframe {selected} replaced.";
        }

        public int FrameStepCount { get; set; } = 1;
        public bool Stepping { get; private set; }

        public void StepFrames(int frames)
        {
            if (State != TrailerState.Active || !Frozen || Stepping || DofRender.Rendering)
            {
                return;
            }
            StartCoroutine(StepRoutine(Mathf.Clamp(frames, 1, 600)));
        }

        private readonly Dictionary<Animator, float> _heldAnimators = new Dictionary<Animator, float>();

        // Freezes character animation by zeroing animator speed, remembering each old speed. Statue meta.
        private void HoldAnimators(RestoreStack stack)
        {
            _heldAnimators.Clear();
            GameWorld world = GameContext.World;
            if (world?.AllAlivePlayersList == null)
            {
                return;
            }
            foreach (Player p in world.AllAlivePlayersList)
            {
                if (p == null)
                {
                    continue;
                }
                foreach (Animator a in p.GetComponentsInChildren<Animator>(true))
                {
                    if (a != null && !_heldAnimators.ContainsKey(a))
                    {
                        _heldAnimators[a] = a.speed;
                        a.speed = 0f;
                    }
                }
            }
            stack.Push("character animators", () => SetHeldAnimators(release: true));

            HoldWorldPoses();
            stack.Push("character poses", _worldPoses.Clear);
        }

        private readonly PoseHold _worldPoses = new PoseHold(pinRoot: false);

        private void HoldWorldPoses()
        {
            _worldPoses.Clear();
            GameWorld world = GameContext.World;
            if (world?.AllAlivePlayersList == null)
            {
                return;
            }
            foreach (Player p in world.AllAlivePlayersList)
            {
                _worldPoses.Add(p);
            }
        }

        private void SetHeldAnimators(bool release)
        {
            foreach (KeyValuePair<Animator, float> kv in _heldAnimators)
            {
                if (kv.Key != null)
                {
                    kv.Key.speed = release ? kv.Value : 0f;
                }
            }
            if (release)
            {
                _heldAnimators.Clear();
            }
        }

        // Quick peek: briefly unfreezes the world for N frames, then freezes again.
        private IEnumerator StepRoutine(int frames)
        {
            Stepping = true;
            bool posesHeld = _worldPoses.Count > 0;
            _worldPoses.Clear();
            var held = new Dictionary<Animator, float>(_heldAnimators);
            foreach (KeyValuePair<Animator, float> kv in held)
            {
                if (kv.Key != null)
                {
                    kv.Key.speed = kv.Value;
                }
            }
            float scale = _dilation.Active ? _dilation.Scale : (_sessionBaseTimeScale > 0f ? _sessionBaseTimeScale : 1f);
            FreezeFlags.WorldTickFrozen = false;
            Time.timeScale = scale;
            PhysicsExtensions.Simulation.UpdateEnabled = true;
            try
            {
                for (int i = 0; i < frames; i++)
                {
                    yield return null;
                }
            }
            finally
            {
                if (State == TrailerState.Active && Frozen)
                {
                    FreezeFlags.WorldTickFrozen = true;
                    Time.timeScale = 0f;
                    PhysicsExtensions.Simulation.UpdateEnabled = false;
                    if (_heldAnimators.Count > 0)
                    {
                        SetHeldAnimators(release: false);
                    }
                    if (posesHeld)
                    {
                        HoldWorldPoses();
                    }
                }
                Stepping = false;
                LastMessage = $"Stepped {frames} frame(s).";
            }
        }

        private RestoreHandle _lodHandle;
        private float _baseLodBias = 1f;
        private float _lodBoostFactor = 2f;

        public bool LodBoost => _lodHandle != null && !_lodHandle.Done;

        public float LodBoostFactor
        {
            get => _lodBoostFactor;
            set
            {
                _lodBoostFactor = Mathf.Clamp(value, 1f, 8f);
                if (LodBoost)
                {
                    QualitySettings.lodBias = _baseLodBias * _lodBoostFactor;
                }
            }
        }

        // Buffs LOD bias and max LOD so far characters stay detailed; the restore keeps old values.
        public void SetLodBoost(bool on)
        {
            if (on == LodBoost || State != TrailerState.Active)
            {
                return;
            }
            if (!on)
            {
                _lodHandle.Run();
                _lodHandle = null;
                return;
            }
            _baseLodBias = QualitySettings.lodBias;
            int maxLod = QualitySettings.maximumLODLevel;
            float baseBias = _baseLodBias;
            _lodHandle = _session.Push("LOD boost", () =>
            {
                QualitySettings.lodBias = baseBias;
                QualitySettings.maximumLODLevel = maxLod;
            });
            QualitySettings.lodBias = _baseLodBias * _lodBoostFactor;
            QualitySettings.maximumLODLevel = 0;
        }

        // Shift/Ctrl/AltGr with the digit stores a bookmark, plain Alt recalls it. Learn the binds.
        private void HandleBookmark(int i)
        {
            if (!TrailerConfig.BookmarkKeys.Value || i >= CameraBookmarks.Count)
            {
                return;
            }
            if (Shift || Ctrl || Input.GetKey(KeyCode.AltGr))
            {
                Bookmarks.Store(i, Camera.CurrentPose);
                LastMessage = $"Bookmark {i + 1} stored.";
            }
            else if (Bookmarks.TryGet(i, out CameraPose pose))
            {
                Camera.Mode = CameraMode.Free;
                Camera.SetPose(pose);
                LastMessage = $"Bookmark {i + 1} recalled.";
            }
            else
            {
                LastMessage = $"Bookmark {i + 1} is empty (Alt+Shift+{i + 1} stores it).";
            }
        }

        public void ToggleGameSpeed()
        {
            SetGameSpeedEnabled(!_gameSpeedOn);
        }

        public bool GameSpeedOn => _gameSpeedOn;

        public void SetGameSpeedEnabled(bool on)
        {
            if (State != TrailerState.Active)
            {
                return;
            }
            _gameSpeedOn = on;
            if (on)
            {
                _dilation.Set(TrailerConfig.GameSpeedPercent.Value / 100f, _sessionBaseTimeScale, _session);
                LastMessage = $"Game speed {TrailerConfig.GameSpeedPercent.Value}%" + (Frozen ? " (applies when unfrozen)." : ".");
            }
            else
            {
                _dilation.Clear();
                LastMessage = "Game speed 100%.";
            }
        }

        public void AddKeyframe()
        {
            Path.Add(new PathKeyframe { Position = Camera.Position, Rotation = Camera.Rotation, Fov = Camera.Fov });
            Path.SelectedNode = Path.Keys.Count - 1;
            LastMessage = $"Keyframe {Path.Keys.Count - 1} added.";
        }

        // Only while frozen; raycasts from screen centre (crosshair) to a valid ground spot.
        public void TeleportPlayerToAimPoint()
        {
            if (State != TrailerState.Active || !Frozen)
            {
                LastMessage = "Freeze the raid before teleporting your PMC.";
                return;
            }
            if (_player == null || _player.MovementContext == null || Camera.Camera == null)
            {
                LastMessage = "Can't teleport: the PMC or camera isn't available.";
                return;
            }

            Ray ray = Camera.Camera.ScreenPointToRay(new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f));
            if (!Trailer.Spawning.BotSpawnService.TryPlace(ray, out Vector3 position, out string error))
            {
                LastMessage = "Can't teleport PMC: " + error + ". Aim at walkable ground.";
                return;
            }

            _player.MovementContext.TransformPosition = position;
            _player.MovementContext.ResetFlying();
            Physics.SyncTransforms();
            LastMessage = $"PMC moved to {position.x:0.0}, {position.y:0.0}, {position.z:0.0}.";
        }

        public void BeginRecording(bool continueTake)
        {
            Path.Stop();
            if (continueTake)
            {
                Recording.Continue(Camera.Position, Camera.Rotation, Camera.EffectiveFov);
            }
            else
            {
                Recording.Begin(Camera.Position, Camera.Rotation, Camera.EffectiveFov);
            }
            LastMessage = continueTake ? "Recording (continued)..." : "Recording camera...";
        }

        public void EndRecording()
        {
            if (Recording.Recording)
            {
                Recording.End();
                LastMessage = $"Recording ended ({Recording.Duration:F1}s, {Recording.Samples.Count} samples).";
            }
        }

        public void PlayRecording()
        {
            Path.Stop();
            Recording.Play();
            LastMessage = Recording.Playing ? "Playing recording." : "Nothing recorded yet.";
        }

        public void BeginPlayerMovementRecording()
        {
            if (!Live || _player == null || _player.MovementContext == null)
            {
                LastMessage = "Open Trailer live before recording PMC movement.";
                return;
            }

            MovementScript.StopPlayback();
            MovementScript.Begin(_player.Transform.position, _player.Transform.rotation, GameContext.LocationId);
            CameraHasMouse = false;
            UiVisible = false;
            EnsurePlayerAnimatorsAlwaysUpdate();
            LastMessage = "Recording PMC movement. Use the Paths tab or its configured key to stop.";
        }

        public void EndPlayerMovementRecording()
        {
            if (!MovementScript.Recording)
            {
                return;
            }

            MovementScript.End();
            LastMessage = $"PMC movement recorded ({MovementScript.Duration:0.0}s, {MovementScript.SampleCount} samples).";
        }

        public void PlayPlayerMovement()
        {
            if (!Live || _player == null || _player.MovementContext == null)
            {
                LastMessage = "Open Trailer live before playing PMC movement.";
                return;
            }
            if (MovementScript.Recording)
            {
                EndPlayerMovementRecording();
            }
            if (!MovementScript.CanPlay)
            {
                LastMessage = "Record a PMC movement route first.";
                return;
            }
            if (!string.Equals(MovementScript.MapId, GameContext.LocationId, StringComparison.OrdinalIgnoreCase))
            {
                LastMessage = $"This PMC route was recorded on {MovementScript.MapId}, but you're on {GameContext.LocationId}.";
                return;
            }
            if (!MovePlayerToMovementStart())
            {
                return;
            }
            if (!MovementScript.Play())
            {
                LastMessage = "The PMC movement recording is too short to play.";
                return;
            }

            EnsurePlayerAnimatorsAlwaysUpdate();
            UiVisible = false;
            LastMessage = MovementScript.LoopBack
                ? "Playing PMC movement. The PMC returns to the start after each loop."
                : "Playing PMC movement. The PMC returns to the start when playback ends.";
        }

        public void StopPlayerMovementPlayback()
        {
            MovementScript.StopPlayback();
            LastMessage = "PMC movement playback stopped.";
        }

        // Records the player's input axes, or overwrites them to replay a recorded PMC route. Movie magic
        // diff.
        public void ProcessPlayerMovementInput(float[] axes, List<ECommand> commands)
        {
            if (axes == null)
            {
                if (MovementScript.Playing && Live && !UiVisible)
                {
                    commands?.Clear();
                }
                return;
            }

            if (MovementScript.Recording && Live && !CameraHasMouse && !UiVisible && _player != null)
            {
                MovementScript.Record(Time.deltaTime, ActorInput.CapturePmc(_player, axes, commands));
            }

            if (!MovementScript.Playing || !Live || UiVisible || _player == null || _player.MovementContext == null)
            {
                return;
            }

            if (!MovementScript.TryGetPlaybackInput(Time.deltaTime, out PlayerMovementScript.Sample sample, out bool returnToStart))
            {
                return;
            }

            if (returnToStart && !MovePlayerToMovementStart())
            {
                MovementScript.StopPlayback();
                return;
            }

            ActorInput.ApplyPmc(_player, sample, axes, commands);

            if (!MovementScript.Playing && !MovementScript.LoopBack)
            {
                LastMessage = "PMC movement done. Returned to the start.";
            }
        }

        // Snaps the PMC back to where the route was recorded. Ez.
        private bool MovePlayerToMovementStart()
        {
            if (_player == null || _player.MovementContext == null)
            {
                LastMessage = "Can't reset the PMC: its movement isn't available.";
                return false;
            }

            _player.MovementContext.TransformPosition = MovementScript.StartPosition;
            _player.Transform.rotation = MovementScript.StartRotation;
            // The game keeps its own look direction too (sneaky), so reset that to the first recorded aim (or just the
            // heading).
            float startYaw = MovementScript.StartRotation.eulerAngles.y;
            float startPitch = 0f;
            if (MovementScript.Samples.Count > 0 && MovementScript.Samples[0].Has(PlayerMovementScript.Sample.FlagLook))
            {
                startYaw = MovementScript.Samples[0].Yaw;
                startPitch = MovementScript.Samples[0].Pitch;
            }
            _player.MovementContext.Rotation = new Vector2(startYaw, startPitch);
            _player.MovementContext.ResetFlying();
            Physics.SyncTransforms();
            return true;
        }

        /// <summary> One-button "Action!": goes full send on everything that has content (camera path, PMC route,
        /// fight script) together, optionally with MP4 capture. Nothing is started unless the whole shot can run.
        /// </summary>
        // Validates every part first so nothing starts unless the whole shot can run. Ready check.
        public void RunShot(bool recordVideo)
        {
            if (State != TrailerState.Active)
            {
                return;
            }
            bool wantPath = Path.CanPlay;
            bool wantRoute = MovementScript.CanPlay;
            bool wantFight = Fight.Script.Cues.Count > 0;
            if (!wantPath && !wantRoute && !wantFight)
            {
                LastMessage = "Nothing to run: add a camera path, record a PMC route or add fight cues first.";
                return;
            }
            if ((wantRoute || wantFight) && !Live)
            {
                LastMessage = $"Go live ({TrailerConfig.UnsnapKey.Value}) first. The PMC route and fight script need the raid running.";
                return;
            }
            if (wantRoute && !string.Equals(MovementScript.MapId, GameContext.LocationId, StringComparison.OrdinalIgnoreCase))
            {
                LastMessage = $"The PMC route was recorded on {MovementScript.MapId}, but you're on {GameContext.LocationId}.";
                return;
            }
            if (wantFight && !Fight.Play(BotSpawns.Spawned))
            {
                LastMessage = Fight.Status;
                return;
            }
            if (recordVideo && !Video.Recording && !Video.Finishing)
            {
                ToggleVideo();
                if (!Video.Recording)
                {
                    Fight.Stop();
                    return;
                }
            }
            if (wantRoute)
            {
                PlayPlayerMovement();
            }
            if (wantPath)
            {
                PlayPath();
            }
            string parts = string.Join(" + ", new[] { wantPath ? "camera path" : null, wantRoute ? "PMC route" : null, wantFight ? "fight script" : null }.Where(x => x != null));
            LastMessage = "Action! Running " + parts + (Video.Recording ? " while recording." : ".");
        }

        public void CutShot()
        {
            Paths.StopAll();
            Recording.StopPlayback();
            StopPlayerMovementPlayback();
            Fight.Stop();
            LastMessage = "Cut. Everything stopped.";
        }

        public void PlayPath()
        {
            Recording.StopPlayback();
            Path.Play();
            LastMessage = Path.Playing ? "Playing path." : "A path needs at least 2 keyframes.";
        }

        // Goes live, plays the path and makes the staged PMC copy follow the real player like a duo.
        public void StartDollyCam()
        {
            if (!Path.CanPlay)
            {
                LastMessage = "A path needs at least 2 keyframes.";
                return;
            }
            if (State != TrailerState.Active)
            {
                LastMessage = "Open Trailer before starting Dolly Cam.";
                return;
            }

            _ui.Timeline.Close();
            if (Actors.Pmc == null && _player != null && Actors.CanAdd)
            {
                Actors.AddPmc(_player, _session);
            }
            bool preservePhotoActors = Frozen && Actors.Actors.Count > 0;
            if (Frozen)
            {
                SetFrozen(false, preservePhotoActors);
            }
            if (Frozen)
            {
                return;
            }

            PlayPath();
            if (!Path.Playing)
            {
                return;
            }

            EnsurePlayerAnimatorsAlwaysUpdate();
            if (Actors.Pmc != null)
            {
                Actors.Pmc.FollowLivePlayer(_player);
            }
            CameraHasMouse = false;
            UiVisible = false;
            InputContext.LeaveField();
            LastMessage = $"Dolly Cam playing. Your staged PMC copies your movement and animation, even after the path ends. Press {TrailerConfig.UiToggleKey.Value} to show Trailer.";
        }

        // Stops the PMC slacking on animation when off screen; culling modes are restored on exit.
        private void EnsurePlayerAnimatorsAlwaysUpdate()
        {
            if (_player == null)
            {
                return;
            }

            if (!_playerAnimatorCullingRestoreRegistered)
            {
                _session.Push("PMC animator culling", RestorePlayerAnimatorCulling);
                _playerAnimatorCullingRestoreRegistered = true;
            }
            foreach (Animator animator in _player.GetComponentsInChildren<Animator>(true))
            {
                if (animator == null)
                {
                    continue;
                }
                if (!_playerAnimatorCulling.ContainsKey(animator))
                {
                    _playerAnimatorCulling.Add(animator, animator.cullingMode);
                }
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
        }

        private void RestorePlayerAnimatorCulling()
        {
            foreach (KeyValuePair<Animator, AnimatorCullingMode> entry in _playerAnimatorCulling)
            {
                if (entry.Key != null)
                {
                    entry.Key.cullingMode = entry.Value;
                }
            }
            _playerAnimatorCulling.Clear();
            _playerAnimatorCullingRestoreRegistered = false;
        }

        public void SelectKeyframe(int index)
        {
            if (index < 0 || index >= Path.Keys.Count)
            {
                return;
            }
            PathKeyframe k = Path.Keys[index];
            Vector3 e = k.Rotation.eulerAngles;
            Path.Stop();
            Path.SelectedNode = index;
            Camera.Mode = CameraMode.Free;
            Camera.SetPose(new CameraPose { Position = k.Position, Yaw = e.y, Pitch = PhotoCameraController.NormalizePitch(e.x), Roll = PhotoCameraController.NormalizePitch(e.z), Fov = k.Fov });
        }

        // Turning it back on only clears the flag; the pushed restore resets it on exit. Ez.
        public void SetBsgCulling(bool disabled)
        {
            if (disabled == FreezeFlags.BsgCullingDisabled || State != TrailerState.Active)
            {
                return;
            }
            if (disabled)
            {
                CullingManager manager = CullingManager.Instance;
                if (manager == null)
                {
                    LastMessage = "This map has no BSG CullingManager.";
                    return;
                }
                FreezeFlags.BsgCullingDisabled = true;
                manager.ForceEnable(true);
                _session.Push("BSG culling off", () => FreezeFlags.BsgCullingDisabled = false);
                LastMessage = "BSG object culling off. Culled objects now show (costs performance).";
            }
            else
            {
                FreezeFlags.BsgCullingDisabled = false;
                LastMessage = "BSG object culling back on.";
            }
        }

        public void TakeScreenshot()
        {
            if (State == TrailerState.Active && !_screenshots.Capturing)
            {
                StartCoroutine(ScreenshotRoutine());
            }
        }

        // Compares paths before and after to check if a new photo actually got saved. Pics or it didn't
        // happen.
        private IEnumerator ScreenshotRoutine()
        {
            string before = _screenshots.LastPath;
            yield return _screenshots.Capture(Camera, Actors, Overlays, Decor);
            if (_screenshots.LastError != null)
            {
                LastMessage = "Photo failed: " + _screenshots.LastError;
            }
            else if (_screenshots.LastPath != before)
            {
                LastMessage = "Photo saved: " + System.IO.Path.GetFileName(_screenshots.LastPath);
                _ui.Flash();
            }
        }

        public void StartDofRender()
        {
            if (State != TrailerState.Active || DofRender.Rendering || _screenshots.Capturing)
            {
                return;
            }
            if (!Frozen)
            {
                LastMessage = "The DoF render needs a frozen scene (everything must hold still).";
                return;
            }
            Path.Stop();
            Recording.StopPlayback();
            _dofRoutine = StartCoroutine(RunDofRender());
        }

        private IEnumerator RunDofRender()
        {
            yield return DofRender.Render(Camera, Dof, _screenshots, () => Overlays, () => Actors);
            _dofRoutine = null;
            LastMessage = "DoF render: " + DofRender.Status;
        }

        // Stage actors only exist while the scene is frozen. Freeze only.
        private bool CanStageActors()
        {
            if (State != TrailerState.Active)
            {
                return false;
            }
            if (!Frozen)
            {
                LastMessage = "Characters need a frozen scene (" + TrailerConfig.ToggleKey.Value + ").";
                return false;
            }
            return true;
        }

        public void AddPmcActor()
        {
            if (CanStageActors())
            {
                Actors.AddPmc(_player, _session);
            }
        }

        public void AddActorCopy(Player source, bool atCamera, bool hideOriginal)
        {
            if (!CanStageActors())
            {
                return;
            }
            if (source == _player)
            {
                Actors.AddPmc(_player, _session);
                return;
            }
            if (Actors.AddCopy(source, atCamera, Camera.Camera.transform, hideOriginal, _session) == null)
            {
                LastMessage = $"Actor limit ({Actors.Limit}) reached.";
            }
        }

        public void AddSavedActor(string name)
        {
            if (!CanStageActors())
            {
                return;
            }
            SavedActor saved = SavedActors.Load(name, out string error);
            if (saved == null || Actors.AddSaved(saved, Camera.Camera.transform, ActorManager.LayerOf(_player), _session, out error) == null)
            {
                LastMessage = $"Could not add '{name}': {error}";
            }
        }

        // Diagnostics button to test the failure/restore path. Whiff scrim.
        public void SimulateFailure()
        {
            try
            {
                throw new InvalidOperationException("simulated Trailer failure (Diagnostics button)");
            }
            catch (Exception ex)
            {
                PhotoLog.Warn(ex.Message);
                ForceExit("simulated failure");
            }
        }

        private static IEnumerable<string> Describe(Dictionary<string, string> status)
        {
            foreach (KeyValuePair<string, string> kv in status)
            {
                yield return kv.Key + "=" + kv.Value;
            }
        }
    }
}
