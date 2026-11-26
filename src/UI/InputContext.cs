// Tracks whether Trailer menu input is active and whether you're typing in one of its text fields, so camera
// and game keys can be ignored while typing.
using System;
using Trailer.Pause;
using UnityEngine;

namespace Trailer.UI
{
    internal static class InputContext
    {
        // IMGUI control id of the focused text field, only if it's a Trailer field (0 = none).
        private static int _ownFieldId;

        // True when a session is running, the UI is visible and the user isn't typing. Locked in.
        public static bool MenuActive { get; private set; }

        // Game input gets hard blocked by the freeze flags.
        public static bool GameKeysBlocked => FreezeFlags.InputBlocked || FreezeFlags.PlayerCommandsBlocked;

        public static bool Typing => _ownFieldId != 0 && GUIUtility.keyboardControl == _ownFieldId;

        // Checks the focused control name for HudKit.FieldPrefix. Called at the end of TrailerUI.Draw.
        public static void RecordFieldFocus()
        {
            int id = GUIUtility.keyboardControl;
            string name = id != 0 ? GUI.GetNameOfFocusedControl() : null;
            _ownFieldId = name != null && name.StartsWith(HudKit.FieldPrefix, StringComparison.Ordinal) ? id : 0;
        }

        // Drop keyboard focus from our text field. gg.
        public static void LeaveField()
        {
            if (Typing)
            {
                GUIUtility.keyboardControl = 0;
            }
            _ownFieldId = 0;
        }

        public static void Update(bool sessionActive, bool uiVisible)
        {
            if (!uiVisible)
            {
                LeaveField();
            }
            MenuActive = sessionActive && uiVisible && !Typing;
        }

        public static void Reset()
        {
            LeaveField();
            MenuActive = false;
        }
    }
}
