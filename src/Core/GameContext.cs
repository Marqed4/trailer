using System.Collections.Generic;
using Comfort.Common;
using EFT;

// Lil static helpers for reading the current GameWorld, player, game status and map name.
namespace Trailer.Core
{
    // Wraps Singleton lookups so callers get null instead of getting one-tapped by an exception outside a
    // raid.
    internal static class GameContext
    {
        // Internal location ids mapped to the map names players call out.
        private static readonly Dictionary<string, string> _mapNames = new Dictionary<string, string>
        {
            { "bigmap", "Customs" },
            { "woods", "Woods" },
            { "interchange", "Interchange" },
            { "rezervbase", "Reserve" },
            { "tarkovstreets", "Streets" },
            { "sandbox", "GroundZero" },
            { "sandbox_high", "GroundZero" },
            { "shoreline", "Shoreline" },
            { "factory4_day", "Factory" },
            { "factory4_night", "Factory" },
            { "laboratory", "Labs" },
            { "lighthouse", "Lighthouse" },
            { "labyrinth", "Labyrinth" },
        };

        public static GameWorld World => Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;

        public static Player MainPlayer => World?.MainPlayer;

        public static AbstractGame Game => Singleton<AbstractGame>.Instantiated ? Singleton<AbstractGame>.Instance : null;

        // True only when the game has started and the main player is still alive. No ghosts.
        public static bool RaidRunning
        {
            get
            {
                Player player = MainPlayer;
                AbstractGame game = Game;
                return player != null && game != null && game.Status == GameStatus.Started
                       && player.HealthController != null && player.HealthController.IsAlive;
            }
        }

        public static string LocationId => World?.LocationId ?? MainPlayer?.Location ?? "unknown";

        public static string MapDisplayName
        {
            get
            {
                string id = LocationId ?? "unknown";
                // Unknown maps fall back to the raw id. No callout.
                return _mapNames.TryGetValue(id.ToLowerInvariant(), out string name) ? name : id;
            }
        }
    }
}
