using System;
using System.IO;
using System.Linq;
using Trailer.Core;
using EFT;
using Newtonsoft.Json;

// Saves, loads and deletes outfit files (a character's drip) in the Trailer data folder.
namespace Trailer.Actors
{
    // On-disk outfit: the descriptor is stored as a JSON string cooked up by the game's converters.
    internal sealed class OutfitFile
    {
        public string Name;
        public string Side;
        public string DescriptorJson;
        public string SavedAt;
    }

    internal static class Outfits
    {
        public static string Directory => Path.Combine(TrailerPlugin.DataRoot, "Outfits");

        public static string[] List() => System.IO.Directory.Exists(Directory) ? ContentPacks.List(Directory) : Array.Empty<string>();

        // Nukes characters that are invalid in file names and caps the length at 40.
        public static string Clean(string name)
        {
            string clean = new string((name ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim();
            return clean.Length > 40 ? clean.Substring(0, 40).Trim() : clean;
        }

        public static string Save(PhotoActor actor, string key)
        {
            if (actor?.Descriptor == null)
            {
                throw new InvalidOperationException("this character's look can't be read.");
            }
            return Save(actor.Descriptor, key);
        }

        // Builds the look from the live raid equipment, since the profile's stored one can be stale.
        public static string SaveRaidPmc(Player pmc, string key)
        {
            if (pmc?.Profile == null)
            {
                throw new InvalidOperationException("the live PMC isn't available.");
            }
            if (pmc.Equipment == null)
            {
                throw new InvalidOperationException("the live PMC's raid equipment isn't available.");
            }

            PlayerVisualRepresentation appearance = pmc.Profile.GetVisualEquipmentState(true);
            if (appearance == null)
            {
                throw new InvalidOperationException("the live PMC's appearance couldn't be read.");
            }
            var liveAppearance = new PlayerVisualRepresentation(appearance.Info, appearance.Customization, pmc.Equipment);
            return Save(new PlayerVisualRepresentationDescriptor(liveAppearance), key);
        }

        // Writes the file under an optional pack folder and returns the final key. Secured.
        private static string Save(PlayerVisualRepresentationDescriptor descriptor, string key)
        {
            string pack = ContentPacks.PackOf(key);
            string name = Clean(ContentPacks.NameOf(key));
            if (name.Length == 0)
            {
                throw new InvalidOperationException("Type an outfit name first.");
            }
            string finalKey = pack == null ? name : pack + "/" + name;
            var file = new OutfitFile
            {
                Name = name,
                Side = descriptor.Info != null ? descriptor.Info.Side.ToString() : null,
                DescriptorJson = descriptor.ToJson(EftJsonConverters.Converters),
                SavedAt = DateTime.Now.ToString("o")
            };
            string path = ContentPacks.FileOf(Directory, finalKey);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonConvert.SerializeObject(file, Formatting.Indented));
            ContentPacks.Invalidate(Directory);
            return finalKey;
        }

        // Returns an error message, or null/empty on success, so the UI can call it out.
        public static string Apply(PhotoActor actor, string key)
        {
            try
            {
                OutfitFile file = JsonConvert.DeserializeObject<OutfitFile>(File.ReadAllText(ContentPacks.FileOf(Directory, key)));
                if (file == null || string.IsNullOrEmpty(file.DescriptorJson))
                {
                    return "the outfit file is empty";
                }
                PlayerVisualRepresentationDescriptor look = file.DescriptorJson.ParseJsonTo<PlayerVisualRepresentationDescriptor>(EftJsonConverters.Converters);
                actor.ApplyLook(look.Customization, look.Equipment);
                return actor.ReloadError;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public static void Delete(string key)
        {
            string path = ContentPacks.FileOf(Directory, key);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            ContentPacks.Invalidate(Directory);
        }
    }
}
