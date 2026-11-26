using EFT.UI;
using Trailer.Core;
using UnityEngine;

// Hides the game's battle HUD while taking photos and restores it afterwards. Montage mode.
namespace Trailer.Rendering
{
    internal static class HudController
    {
        public static string Status { get; private set; } = "not changed";

        // Remembers whether the HUD was active so the restore does not grief by turning on something that was
        // off.
        public static void Hide(RestoreStack stack)
        {
            CommonUI ui = MonoBehaviourSingleton<CommonUI>.Instance;
            GameObject hud = ui != null && ui.EftBattleUIScreen != null ? ui.EftBattleUIScreen.gameObject : null;
            if (hud == null)
            {
                Status = "UNAVAILABLE (EftBattleUIScreen not found)";
                PhotoLog.Warn("Battle HUD not found.");
                return;
            }

            bool wasActive = hud.activeSelf;
            stack.Push("battle HUD", () =>
            {
                if (hud != null)
                {
                    hud.SetActive(wasActive);
                }
                Status = "restored";
            });
            hud.SetActive(false);
            Status = "hidden";
        }
    }
}
