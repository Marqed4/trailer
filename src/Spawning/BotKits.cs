using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Trailer.Core;

// Saved bot loadouts (role, slot items, ammo settings) stored as JSON files in the Kits folder.
namespace Trailer.Spawning
{
    // One saved kit; Pack and SourceFile are not serialized, they get filled in when loading.
    internal sealed class BotKit
    {
        public string Name = "Kit";
        public bool Favorite;
        public int Role;
        public string RoleName;
        public Dictionary<string, string> Slots = new Dictionary<string, string>();
        public bool InfiniteAmmo = true;
        public int SpareMags = 3;
        public bool SessionOnly;
        [JsonIgnore]
        public string Pack;
        [JsonIgnore]
        public string SourceFile;
    }

    internal static class BotKits
    {
        public const string None = "none";

        public static string Dir => Path.Combine(TrailerPlugin.DataRoot, "Kits");

        // Bad files get skipped with a warning so one broken kit doesn't hide the rest.
        public static List<BotKit> LoadAll()
        {
            var list = new List<BotKit>();
            try
            {
                foreach (string file in ContentPacks.Scan(Dir, "*.json"))
                {
                    try
                    {
                        BotKit kit = JsonConvert.DeserializeObject<BotKit>(File.ReadAllText(file));
                        if (kit != null)
                        {
                            kit.Slots = kit.Slots ?? new Dictionary<string, string>();
                            kit.Pack = ContentPacks.PackOf(ContentPacks.KeyOf(Dir, file));
                            kit.SourceFile = file;
                            list.Add(kit);
                        }
                    }
                    catch (Exception ex)
                    {
                        PhotoLog.Warn($"Kit {Path.GetFileName(file)} could not be read: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                PhotoLog.Warn("Kits folder could not be read: " + ex.Message);
            }
            return list.OrderByDescending(k => k.Favorite).ThenBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static string Save(BotKit kit)
        {
            Directory.CreateDirectory(Dir);
            // Kits from a content pack save back to their own file instead of a new one.
            string path = kit.Pack != null && kit.SourceFile != null ? kit.SourceFile : Path.Combine(Dir, Sanitize(kit.Name) + ".json");
            File.WriteAllText(path, JsonConvert.SerializeObject(kit, Formatting.Indented));
            return path;
        }

        public static void Delete(BotKit kit)
        {
            string path = kit.Pack != null && kit.SourceFile != null ? kit.SourceFile : Path.Combine(Dir, Sanitize(kit.Name) + ".json");
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        // Kit names become file names, so invalid filename chars get swapped for underscores.
        public static string Sanitize(string name)
        {
            string clean = new string((name ?? "Kit").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            return string.IsNullOrEmpty(clean) ? "Kit" : clean;
        }
    }
}
