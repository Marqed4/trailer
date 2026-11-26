// Static switches shared between the pause controllers and the Harmony patches that read them. Team comms.
namespace Trailer.Pause
{
    // Counters allow stacking overlapping blocks; bools are simple on/off layers.
    internal static class FreezeFlags
    {
        public static int DamageBlocks;
        public static int InputBlocks;
        public static bool BotsFrozen;
        public static bool RaidTimerFrozen;
        // The raid clock is held on its own, while the raid stays live. Not cleared by ClearAll, so it clutches through leaving a
        // session.
        public static bool RaidClockHeld;
        public static bool WorldTickFrozen;
        public static bool CameraOwned;

        public static bool PlayerLookBlocked;

        public static bool PlayerCommandsBlocked;

        public static bool PlayerMoveBlocked;

        public static bool BsgCullingDisabled;

        public static bool BotStatues;

        // Quick-peek convenience checks derived from the counters and flags above.
        public static bool DamageBlocked => DamageBlocks > 0;

        public static bool AnyBotFreeze => BotsFrozen || BotStatues;
        public static bool InputBlocked => InputBlocks > 0;

        public static void ClearAll()
        {
            DamageBlocks = 0;
            InputBlocks = 0;
            BotsFrozen = false;
            RaidTimerFrozen = false;
            WorldTickFrozen = false;
            CameraOwned = false;
            PlayerLookBlocked = false;
            PlayerCommandsBlocked = false;
            PlayerMoveBlocked = false;
            BsgCullingDisabled = false;
        }
    }
}
