using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Trailer.Core;
using Trailer.Lighting;

// Saves and loads user filter presets (filter + effect values) as JSON files in the Filters folder.
namespace Trailer.Rendering
{
    // On-disk format of a preset.
    internal sealed class CustomFilterFile
    {
        public int Version = 1;
        public string Filter;
        public Dictionary<string, float> Effects = new Dictionary<string, float>();
    }

    internal static class CustomFilters
    {
        public static string Directory => Path.Combine(TrailerPlugin.DataRoot, "Filters");

        private static string[] _cache;

        // Lists preset names, cached until Refresh; if the listing fails it returns an empty list.
        public static string[] List()
        {
            if (_cache != null)
            {
                return _cache;
            }
            try
            {
                _cache = System.IO.Directory.Exists(Directory)
                    ? ContentPacks.List(Directory)
                    : Array.Empty<string>();
            }
            catch (Exception ex)
            {
                PhotoLog.WarnOnce("customfilters", "Custom filters could not be listed: " + ex.Message);
                _cache = Array.Empty<string>();
            }
            return _cache;
        }

        public static void Refresh()
        {
            _cache = null;
            ContentPacks.Invalidate(Directory);
        }

        // Saves the current effect values to a preset file and returns its name (pack/name if in a pack).
        public static string Save(PhotoEffects fx, string name, string pack = null)
        {
            name = LightRigs.Sanitize(string.IsNullOrWhiteSpace(name) ? "My Filter" : name.Trim());
            var file = new CustomFilterFile
            {
                Filter = fx.FilterAvailable ? fx.Filter.ToString() : null,
                Effects = fx.SnapshotValues()
            };
            File.WriteAllText(ContentPacks.SaveFile(Directory, pack, name), JsonConvert.SerializeObject(file, Formatting.Indented));
            Refresh();
            return pack == null ? name : pack + "/" + name;
        }

        // Returns null on success or an error message for the UI to show.
        public static string Apply(PhotoEffects fx, string name)
        {
            try
            {
                CustomFilterFile file = JsonConvert.DeserializeObject<CustomFilterFile>(File.ReadAllText(ContentPacks.FileOf(Directory, name)));
                if (file == null)
                {
                    return "empty file";
                }
                fx.RestoreValues(file.Effects, file.Filter);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public static bool Delete(string name)
        {
            try
            {
                File.Delete(ContentPacks.FileOf(Directory, name));
                Refresh();
                return true;
            }
            catch (Exception ex)
            {
                PhotoLog.Warn($"Custom filter '{name}' could not be deleted: " + ex.Message);
                return false;
            }
        }
    }
}
