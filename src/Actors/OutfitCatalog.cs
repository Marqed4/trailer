using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Customization;
using Trailer.Core;

// Builds the head, top and bottom outfit lists from the game's customization data. Drip check.
namespace Trailer.Actors
{
    // How sweaty the side filter is on outfit lists, based on the actor's side.
    internal enum OutfitScope
    {
        MatchingSide,
        AllSides,
        Everything
    }

    // One pickable outfit entry; Apply locks its ids into a customization dictionary.
    internal sealed class OutfitOption
    {
        public string MainId;
        public string Name;
        public string InternalName;
        public Action<Dictionary<EBodyModelPart, MongoID>> Apply;
    }

    internal static class OutfitCatalog
    {
        public static readonly string[] ScopeNames = { "Matching Side", "All Sides", "Everything" };

        // The game's customization solver only exists once it's loaded in.
        public static bool Available => Singleton<CustomizationSolver>.Instantiated;

        // Peeks the solver's private _headTemplates directly; heads without a prefab are skipped.
        public static List<OutfitOption> Heads(EPlayerSide side, OutfitScope scope)
        {
            var list = new List<OutfitOption>();
            if (!Available)
            {
                return list;
            }
            foreach (CustomizationHead head in Singleton<CustomizationSolver>.Instance._headTemplates.Values)
            {
                if (head == null || head.Prefab == null || !InScope(head, side, scope))
                {
                    continue;
                }
                MongoID id = head.Id;
                list.Add(new OutfitOption
                {
                    MainId = id.ToString(),
                    Name = NameOf(head),
                    InternalName = head.Name,
                    Apply = c => c[EBodyModelPart.Head] = id
                });
            }
            return Sorted(list);
        }

        // Suits set body and hands together; used keeps duplicate bodies off the list.
        public static List<OutfitOption> Tops(EPlayerSide side, OutfitScope scope)
        {
            var list = new List<OutfitOption>();
            if (!Available)
            {
                return list;
            }
            var used = new HashSet<string>();
            foreach (UpperBodySuit suite in Singleton<CustomizationSolver>.Instance._customizationSuiteTemplates.Values.OfType<UpperBodySuit>())
            {
                if (!InScope(suite, side, scope) || !used.Add(suite.Body.ToString()))
                {
                    continue;
                }
                MongoID body = suite.Body;
                MongoID hands = suite.Hands;
                list.Add(new OutfitOption
                {
                    MainId = body.ToString(),
                    Name = NameOf(suite),
                    InternalName = suite.Name,
                    Apply = c =>
                    {
                        c[EBodyModelPart.Body] = body;
                        c[EBodyModelPart.Hands] = hands;
                    }
                });
            }
            if (scope == OutfitScope.Everything)
            {
                AddLoosePieces(list, used, EBodyModelPart.Body);
            }
            return Sorted(list);
        }

        // Benches suits flagged for no mannequin unless showing everything.
        public static List<OutfitOption> Lowers(EPlayerSide side, OutfitScope scope)
        {
            var list = new List<OutfitOption>();
            if (!Available)
            {
                return list;
            }
            var used = new HashSet<string>();
            foreach (LowerBodySuit suite in Singleton<CustomizationSolver>.Instance._customizationSuiteTemplates.Values.OfType<LowerBodySuit>())
            {
                if (!InScope(suite, side, scope) || (suite.DisableForMannequin && scope != OutfitScope.Everything) || !used.Add(suite.Feet.ToString()))
                {
                    continue;
                }
                MongoID feet = suite.Feet;
                list.Add(new OutfitOption
                {
                    MainId = feet.ToString(),
                    Name = NameOf(suite),
                    InternalName = suite.Name,
                    Apply = c => c[EBodyModelPart.Feet] = feet
                });
            }
            if (scope == OutfitScope.Everything)
            {
                AddLoosePieces(list, used, EBodyModelPart.Feet);
            }
            return Sorted(list);
        }

        // Entry for what the actor's rocking now, even if the id can't be looked up.
        public static OutfitOption Current(EBodyModelPart part, MongoID id)
        {
            CustomizationClothing item = null;
            try
            {
                item = Available ? Singleton<CustomizationSolver>.Instance.GetAnyCustomizationItem(id) as CustomizationClothing : null;
            }
            catch (Exception)
            {
            }
            return new OutfitOption
            {
                MainId = id.ToString(),
                Name = item != null ? NameOf(item) : "Current (" + id + ")",
                InternalName = item?.Name ?? id.ToString(),
                Apply = c => c[part] = id
            };
        }

        // Adds solo clothing pieces that no suit covers; only used for the Everything scope.
        private static void AddLoosePieces(List<OutfitOption> list, HashSet<string> used, EBodyModelPart part)
        {
            foreach (CustomizationClothing item in Singleton<CustomizationSolver>.Instance._customizationClothingTemplates.Values)
            {
                if (item == null || item is CustomizationHead || item.BodyPart != part || item.Prefab == null || !used.Add(item.Id.ToString()))
                {
                    continue;
                }
                MongoID id = item.Id;
                list.Add(new OutfitOption
                {
                    MainId = id.ToString(),
                    Name = NameOf(item),
                    InternalName = item.Name,
                    Apply = c => c[part] = id
                });
            }
        }

        // An empty side list means the item fits every side. Ez.
        private static bool InScope(BaseCustomizationItem item, EPlayerSide side, OutfitScope scope)
        {
            if (scope != OutfitScope.MatchingSide)
            {
                return true;
            }
            return item.Side == null || item.Side.Length == 0 || item.Side.Contains(side);
        }

        // Goes for the localized name; a result equal to the key means no translation exists.
        public static string NameOf(BaseCustomizationItem item)
        {
            try
            {
                string key = item.NameLocalizationKey;
                string text = key.Localized();
                if (!string.IsNullOrWhiteSpace(text) && text != key)
                {
                    return text.Trim();
                }
            }
            catch (Exception ex)
            {
                PhotoLog.Debug("Outfit name lookup failed: " + ex.Message);
            }
            return string.IsNullOrEmpty(item.Name) ? item.Id.ToString() : item.Name;
        }

        private static List<OutfitOption> Sorted(List<OutfitOption> list)
        {
            return list.OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
