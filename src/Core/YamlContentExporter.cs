using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// YAML export of saved json content plus a pocket-size YAML parser used by the raid snapshot importer.

namespace Trailer.Core
{
    internal sealed class YamlContentExportResult
    {
        public string OutputDirectory { get; set; }
        public int Exported { get; set; }
        public List<string> Errors { get; } = new List<string>();
    }

    // Converts saved json content to YAML and back using a lil hand written reader and writer for the JSON shapes we produce.
    internal static class YamlContentExporter
    {
        // Media folders get skipped; the Exports folder itself is skipped separately in the loop.
        private static readonly string[] ExcludedFolders = { "Screenshots", "Videos" };

        public static string OutputDirectory => Path.Combine(TrailerPlugin.DataRoot, "Exports", "YAML");

        // Mirrors every json file under the data folder into Exports as yaml; one bad file is logged and the rest stay in
        // the fight.
        public static YamlContentExportResult ExportSavedContent()
        {
            string sourceRoot = Path.GetFullPath(TrailerPlugin.DataRoot);
            string sourcePrefix = sourceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string outputRoot = Path.GetFullPath(OutputDirectory);
            string outputPrefix = outputRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(outputRoot);

            var result = new YamlContentExportResult { OutputDirectory = outputRoot };
            foreach (string file in Directory.GetFiles(sourceRoot, "*.json", SearchOption.AllDirectories))
            {
                string fullPath = Path.GetFullPath(file);
                if (fullPath.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string relative = fullPath.Substring(sourcePrefix.Length);
                string topFolder = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                if (ExcludedFolders.Any(folder => string.Equals(folder, topFolder, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string destination = Path.Combine(outputRoot, Path.ChangeExtension(relative, ".yaml"));
                try
                {
                    string yaml = ToYaml(File.ReadAllText(fullPath));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    File.WriteAllText(destination, yaml, new UTF8Encoding(false));
                    result.Exported++;
                }
                catch (Exception ex)
                {
                    string error = relative + ": " + ex.Message;
                    result.Errors.Add(error);
                    PhotoLog.Error("YAML export failed for " + error);
                }
            }

            return result;
        }

        // Scalars are written as JSON text, so strings are always quoted and keys are quoted too. No
        // exceptions.
        internal static string ToYaml(string json)
        {
            JToken root;
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
            {
                root = JToken.Load(reader);
            }
            var output = new StringBuilder("---\n");
            WriteNode(output, root, 0);
            return output.ToString();
        }

        // Strict aim: only reads what ToYaml writes: spaces only, 2-space nesting, JSON style scalars and a mapping
        // at the root.
        internal static JObject FromYaml(string yaml)
        {
            if (yaml == null)
            {
                throw new ArgumentNullException(nameof(yaml));
            }

            var lines = new List<YamlLine>();
            string[] source = yaml.TrimStart('\uFEFF').Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int lineNumber = 0; lineNumber < source.Length; lineNumber++)
            {
                string line = source[lineNumber].TrimEnd();
                if (string.IsNullOrWhiteSpace(line) || line.Trim() == "---" || line.Trim() == "...")
                {
                    continue;
                }

                int indent = line.Length - line.TrimStart(' ').Length;
                if (line.Take(indent).Any(c => c != ' '))
                {
                    throw new InvalidDataException($"Unsupported indentation at YAML line {lineNumber + 1}.");
                }
                lines.Add(new YamlLine(indent, line.Substring(indent), lineNumber + 1));
            }

            if (lines.Count == 0)
            {
                throw new InvalidDataException("The YAML file is empty.");
            }

            int index = 0;
            JToken root = ParseBlock(lines, ref index, lines[0].Indent);
            if (index != lines.Count || !(root is JObject obj))
            {
                throw new InvalidDataException("The YAML file must hold keys and values.");
            }
            return obj;
        }

        private sealed class YamlLine
        {
            public readonly int Indent;
            public readonly string Content;
            public readonly int Number;

            public YamlLine(int indent, string content, int number)
            {
                Indent = indent;
                Content = content;
                Number = number;
            }
        }

        // Calls list vs mapping off the first line at this indent.
        private static JToken ParseBlock(List<YamlLine> lines, ref int index, int indent)
        {
            if (index >= lines.Count || lines[index].Indent != indent)
            {
                throw new InvalidDataException("Invalid YAML block indentation.");
            }
            return IsSequenceLine(lines[index].Content) ? ParseSequence(lines, ref index, indent) : ParseMapping(lines, ref index, indent);
        }

        private static JObject ParseMapping(List<YamlLine> lines, ref int index, int indent)
        {
            var result = new JObject();
            while (index < lines.Count && lines[index].Indent == indent && !IsSequenceLine(lines[index].Content))
            {
                YamlLine line = lines[index++];
                int colon = FindMappingColon(line.Content);
                if (colon < 0)
                {
                    throw new InvalidDataException($"Expected a key and value at YAML line {line.Number}.");
                }

                JToken keyToken = ParseScalar(line.Content.Substring(0, colon).Trim(), line.Number);
                if (keyToken.Type != JTokenType.String)
                {
                    throw new InvalidDataException($"Expected a key in quotes at YAML line {line.Number}.");
                }

                string value = line.Content.Substring(colon + 1).Trim();
                JToken parsed;
                if (value.Length > 0)
                {
                    parsed = ParseScalar(value, line.Number);
                }
                else if (index < lines.Count && lines[index].Indent > indent)
                {
                    if (lines[index].Indent != indent + 2)
                    {
                        throw new InvalidDataException($"Unexpected indentation at YAML line {lines[index].Number}.");
                    }
                    parsed = ParseBlock(lines, ref index, indent + 2);
                }
                else
                {
                    parsed = JValue.CreateNull();
                }

                result.Add((string)keyToken, parsed);
            }
            return result;
        }

        private static JArray ParseSequence(List<YamlLine> lines, ref int index, int indent)
        {
            var result = new JArray();
            while (index < lines.Count && lines[index].Indent == indent && IsSequenceLine(lines[index].Content))
            {
                YamlLine line = lines[index++];
                string value = line.Content.Length == 1 ? "" : line.Content.Substring(1).Trim();
                if (value.Length > 0)
                {
                    result.Add(ParseScalar(value, line.Number));
                }
                else if (index < lines.Count && lines[index].Indent > indent)
                {
                    if (lines[index].Indent != indent + 2)
                    {
                        throw new InvalidDataException($"Unexpected indentation at YAML line {lines[index].Number}.");
                    }
                    result.Add(ParseBlock(lines, ref index, indent + 2));
                }
                else
                {
                    result.Add(JValue.CreateNull());
                }
            }
            return result;
        }

        private static bool IsSequenceLine(string content)
        {
            return content == "-" || (content.Length > 1 && content[0] == '-' && char.IsWhiteSpace(content[1]));
        }

        // Finds the first ':' outside quotes so keys and values with colons still split correctly. Clean cut.
        private static int FindMappingColon(string content)
        {
            bool quoted = false;
            bool escaped = false;
            for (int i = 0; i < content.Length; i++)
            {
                char c = content[i];
                if (escaped)
                {
                    escaped = false;
                    continue;
                }
                if (quoted && c == '\\')
                {
                    escaped = true;
                    continue;
                }
                if (c == '"')
                {
                    quoted = !quoted;
                }
                else if (!quoted && c == ':')
                {
                    return i;
                }
            }
            return -1;
        }

        private static JToken ParseScalar(string value, int lineNumber)
        {
            try
            {
                return JToken.Parse(value);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Can't read the YAML value at line {lineNumber}: {ex.Message}", ex);
            }
        }

        // Empty objects and arrays are written inline as {} and []. Quick and ez.
        private static void WriteNode(StringBuilder output, JToken token, int indent)
        {
            if (token is JObject obj)
            {
                if (!obj.Properties().Any())
                {
                    Indent(output, indent);
                    output.Append("{}\n");
                    return;
                }

                foreach (JProperty property in obj.Properties())
                {
                    Indent(output, indent);
                    output.Append(JsonConvert.ToString(property.Name)).Append(':');
                    WriteChild(output, property.Value, indent);
                }
                return;
            }

            if (token is JArray array)
            {
                if (array.Count == 0)
                {
                    Indent(output, indent);
                    output.Append("[]\n");
                    return;
                }

                foreach (JToken item in array)
                {
                    Indent(output, indent);
                    output.Append('-');
                    if (IsNonEmptyContainer(item))
                    {
                        output.Append('\n');
                        WriteNode(output, item, indent + 2);
                    }
                    else
                    {
                        output.Append(' ');
                        WriteInline(output, item);
                        output.Append('\n');
                    }
                }
                return;
            }

            Indent(output, indent);
            WriteInline(output, token);
            output.Append('\n');
        }

        private static void WriteChild(StringBuilder output, JToken child, int indent)
        {
            if (IsNonEmptyContainer(child))
            {
                output.Append('\n');
                WriteNode(output, child, indent + 2);
                return;
            }

            output.Append(' ');
            WriteInline(output, child);
            output.Append('\n');
        }

        private static bool IsNonEmptyContainer(JToken token)
        {
            return (token is JObject obj && obj.Properties().Any())
                   || (token is JArray array && array.Count > 0);
        }

        private static void WriteInline(StringBuilder output, JToken token)
        {
            if (token is JObject)
            {
                output.Append("{}");
                return;
            }
            if (token is JArray)
            {
                output.Append("[]");
                return;
            }

            switch (token.Type)
            {
                case JTokenType.Null:
                case JTokenType.Undefined:
                    output.Append("null");
                    break;
                case JTokenType.String:
                    output.Append(JsonConvert.ToString((string)token));
                    break;
                case JTokenType.Boolean:
                    output.Append((bool)token ? "true" : "false");
                    break;
                case JTokenType.Integer:
                case JTokenType.Float:
                    output.Append(Convert.ToString(((JValue)token).Value, CultureInfo.InvariantCulture));
                    break;
                default:
                    output.Append(JsonConvert.ToString(token.ToString(Formatting.None)));
                    break;
            }
        }

        private static void Indent(StringBuilder output, int indent)
        {
            output.Append(' ', indent);
        }
    }
}
