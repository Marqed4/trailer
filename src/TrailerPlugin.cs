using System;
using BepInEx;
using EFT;
using Trailer.Core;
using Trailer.Patches;

// BepInEx plugin entry point: loads config and patches, tracks raids for YAML export, and drops the
// TrailerController onto the GameWorld once a player exists.
namespace Trailer
{
    // Plugin shell; TrailerController is the carry doing the real work.
    [BepInPlugin(Guid, Name, Version)]
    public sealed class TrailerPlugin : BaseUnityPlugin
    {
        public const string Guid = "com.marqed.trailer";
        public const string Name = "Trailer";

        // User data directory for saved content. Loot stays yours.
        public static string DataRoot => System.IO.Path.Combine(BepInEx.Paths.GameRootPath, "Trailer");
        public const string Version = "1.0.0";

        private string _startupError;
        private bool _startupErrorShown;
        private GameWorld _raidWorld;
        private string _raidLocation;
        private bool _trackingRaid;

        // Config failure is stored and called out later as an in-game notification, since the UI is not ready
        // yet.
        private void Awake()
        {
            PhotoLog.Init(Logger);
            try
            {
                TrailerConfig.Bind(Config);
            }
            catch (Exception ex)
            {
                _startupError = ex.Message;
                Logger.LogError($"{Name} failed to start (config): {ex}");
                return;
            }
            PhotoLog.Level = TrailerConfig.LogLevel.Value;
            TrailerConfig.LogLevel.SettingChanged += (_, __) => PhotoLog.Level = TrailerConfig.LogLevel.Value;
            Core.Locale.Load(TrailerConfig.Language.Value);
            TrailerConfig.Language.SettingChanged += (_, __) => Core.Locale.Load(TrailerConfig.Language.Value);

            // Patch failures are caught so one bad target does not cook the whole mod.
            PatchRegistry.Init(Guid);
            try
            {
                FreezePatches.Bind();
            }
            catch (Exception ex)
            {
                PhotoLog.Error("Patch binding aborted: " + ex);
            }

            PhotoLog.Info($"{Name} {Version} loaded. Toggle: {TrailerConfig.ToggleKey.Value}.");
        }

        // Per-frame grind: show startup error, drive the raid YAML exporter, and make sure the controller
        // exists.
        private void Update()
        {
            if (_startupError != null)
            {
                if (!_startupErrorShown && GameContext.World != null)
                {
                    _startupErrorShown = true;
                    try
                    {
                        EFT.Communications.NotificationManager.DisplayMessageNotification($"{Name} failed to start: {_startupError} (see BepInEx/LogOutput.log)");
                    }
                    catch (Exception)
                    {
                    }
                }
                return;
            }
            UI.MenuGallery.Tick();
            GameWorld world = GameContext.World;
            // Start a new export when the world or map changes, finish the old one first. Close out the
            // round.
            bool raidReady = world != null && world.MainPlayer != null && GameContext.RaidRunning;
            if (raidReady)
            {
                string location = world.LocationId ?? "unknown";
                if (!_trackingRaid || !ReferenceEquals(world, _raidWorld) || !string.Equals(location, _raidLocation, StringComparison.OrdinalIgnoreCase))
                {
                    if (_trackingRaid)
                    {
                        RaidYamlExporter.Finish(TrailerController.Instance);
                    }
                    _raidWorld = world;
                    _raidLocation = location;
                    _trackingRaid = true;
                    RaidYamlExporter.BeginRaid();
                }
                else if (TrailerConfig.AutoExportRaidYaml.Value && !RaidYamlExporter.IsActiveFor(location))
                {
                    RaidYamlExporter.BeginRaid();
                }
                RaidYamlExporter.Tick(TrailerController.Instance);
            }
            else if (_trackingRaid)
            {
                RaidYamlExporter.Finish(TrailerController.Instance);
                _raidWorld = null;
                _raidLocation = null;
                _trackingRaid = false;
            }

            if (TrailerController.Instance != null)
            {
                return;
            }
            if (world != null && world.MainPlayer != null)
            {
                // Controller lives on the GameWorld object so it dies with the raid. Ride or die.
                world.gameObject.AddComponent<TrailerController>();
                PhotoLog.Verbose("Trailer controller attached to GameWorld.");
            }
        }

        private void OnGUI()
        {
            UI.MenuGallery.Draw();
        }

        private void OnDestroy()
        {
            // Make sure any camera session is undone before patches are removed. No skips, chat.
            TrailerController.Instance?.ForceExit("plugin destroyed");
            RaidYamlExporter.Finish(TrailerController.Instance);
            PatchRegistry.UnpatchAll();
        }
    }
}
