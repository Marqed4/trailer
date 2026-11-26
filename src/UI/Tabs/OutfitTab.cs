// OUTFIT & GEAR tab: choose a photo character, open the Wardrobe, and show/hide its gear. Drip check.
using System.Linq;
using Trailer.Actors;
using UnityEngine;

namespace Trailer.UI
{
    internal sealed partial class TrailerUI
    {
        private void DrawOutfit()
        {
            ActorManager actors = _c.Actors;
            // Nothing to edit until a character exists, so drop a hint and an Add button for the PMC.
            if (actors.Actors.Count == 0)
            {
                _kit.Note("You change outfits on characters. Add your PMC (or a copy of anyone in the raid) in the CHARACTERS tab.");
                if (actors.CanAdd && _kit.Action("Your PMC", "Add"))
                {
                    _c.AddPmcActor();
                }
                return;
            }

            string[] names = actors.Actors.Select(x => x.Name).ToArray();
            actors.Selected = _kit.Selector("Character", names, Mathf.Clamp(actors.Selected, 0, names.Length - 1));
            PhotoActor a = actors.SelectedActor;
            // Only a fully loaded actor can be edited; otherwise show its status and bail.
            if (a == null || a.Status != ActorStatus.Ready)
            {
                _kit.Value("Status", a == null ? "None" : (a.Status == ActorStatus.Failed ? "Failed: " + a.Error : "Loading..."));
                return;
            }

            if (_kit.Action("Wardrobe", "Open"))
            {
                Spawner.ShowForActor(a);
            }
            _kit.Note("The Wardrobe has every piece of clothing and every item in the game. Pick Head, Upper Body or Lower Body for clothes, or a gear slot for gear. "
                      + "Helmets and other gear with attachment slots (NVGs, mounts, visors) get tabs for those slots at the top. Modded clothing and items appear automatically.");
            _kit.Value("Status", a.Reloading ? "Loading outfit..." : (a.ReloadError != null ? "Failed: " + a.ReloadError : "Ready"));

            DrawGear(a);

            if (a.OriginalCustomization != null && _kit.Action("Reset Clothes", "Reset"))
            {
                a.ChangeCustomization(a.OriginalCustomization);
            }
            if (a.OriginalEquipment != null && _kit.Action("Reset Gear", "Reset"))
            {
                a.ResetGear();
            }
            _kit.Note("Clothes and gear are visual copies, so nobody's real inventory changes. In the Wardrobe's OUTFITS panel, save this look or capture your live PMC's current raid gear to use in later videos.");
        }

        // Per-slot show/hide toggles, only for slots that currently have a model. Drip control.
        private void DrawGear(PhotoActor a)
        {
            _kit.Section("Show / hide gear");
            if (a.Descriptor?.Equipment == null)
            {
                _kit.Note("This character has no gear data.");
                return;
            }
            int toggles = 0;
            foreach (EFT.InventoryLogic.EquipmentSlot slot in GearCatalog.Slots)
            {
                bool hidden = a.IsSlotHidden(slot);
                if (!hidden && !a.SlotHasModel(slot))
                {
                    continue;
                }
                toggles++;
                bool shown = _kit.Toggle(GearCatalog.SlotLabel(slot), !hidden);
                // Toggle value differs from the current state, so lock in the change.
                if (shown == hidden)
                {
                    a.SetSlotHidden(slot, !shown);
                }
            }
            if (toggles == 0)
            {
                _kit.Note("This character shows no gear that can be hidden.");
            }
            bool inHands = _kit.Toggle("Weapon In Hands", a.WeaponVisible);
            if (inHands != a.WeaponVisible)
            {
                a.SetWeaponVisible(inHands);
            }
        }
    }
}
