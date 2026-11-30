using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace CoreMod.Services;

/// <summary>Packages and merges translations belonging to a single module.</summary>
public static class ModuleLocalizationService
{
    private const string LocalizationDirectory = "Localization";
    private const string BackendDirectory = "Backend";
    private const string FrontendDirectory = "Frontend";

    public static void Pack(ZipArchive archive, string solutionRoot, string moduleName, string? frontendProjectPath)
    {
        string prefix = GetModuleName(moduleName) + "_";
        string sharePath = Path.Combine(solutionRoot, PathConst.SharePath);
        if (Directory.Exists(sharePath))
        {
            var languageKeys = new List<(string File, HashSet<string> Keys)>();
            foreach (string file in Directory.EnumerateFiles(sharePath, "Localizer*.resx").OrderBy(x => x, StringComparer.Ordinal))
            {
                string filename = Path.GetFileName(file);
                if (!IsResourceFile(filename))
                {
                    continue;
                }
                XDocument doc = XDocument.Load(file, LoadOptions.PreserveWhitespace);
                XElement root = doc.Root ?? throw new InvalidDataException($"Invalid resource file: {file}");
                foreach (XElement element in root.Elements("data").ToArray())
                {
                    if (!((string?)element.Attribute("name") ?? "").StartsWith(prefix, StringComparison.Ordinal))
                    {
                        element.Remove();
                    }
                }
                string[] keys = root.Elements("data").Select(x => (string?)x.Attribute("name") ?? "").ToArray();
                if (keys.Distinct(StringComparer.Ordinal).Count() != keys.Length)
                {
                    throw new InvalidDataException($"Duplicate module resource keys: {file}");
                }
                languageKeys.Add((file, keys.ToHashSet(StringComparer.Ordinal)));
                if (root.Elements("data").Any())
                {
                    using Stream stream = archive.CreateEntry($"{LocalizationDirectory}/{BackendDirectory}/{filename}").Open();
                    doc.Save(stream);
                }
            }
            if (languageKeys.Any(x => x.Keys.Count > 0))
            {
                var expected = languageKeys.First(x => x.Keys.Count > 0).Keys;
                foreach ((string file, HashSet<string> keys) in languageKeys)
                {
                    if (!expected.SetEquals(keys))
                    {
                        throw new InvalidDataException($"Module resource keys differ across languages: {file}");
                    }
                }
            }
        }

        string? frontendI18n = frontendProjectPath is null ? null : Path.Combine(frontendProjectPath, "src", "assets", "i18n");
        string frontendKey = GetModuleName(moduleName).ToLowerInvariant();
        if (frontendI18n is not null && Directory.Exists(frontendI18n))
        {
            var filesMissingModule = new List<string>();
            bool foundModule = false;
            foreach (string file in Directory.EnumerateFiles(frontendI18n, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                JsonObject doc = JsonNode.Parse(File.ReadAllText(file)) as JsonObject
                    ?? throw new InvalidDataException($"Expected a JSON object: {file}");
                if (!doc.TryGetPropertyValue(frontendKey, out JsonNode? value))
                {
                    filesMissingModule.Add(file);
                    continue;
                }
                foundModule = true;
                if (value is not JsonObject)
                {
                    throw new InvalidDataException($"Module translation must be a JSON object: {file}, {frontendKey}");
                }
                var fragment = new JsonObject { [frontendKey] = value.DeepClone() };
                using var writer = new StreamWriter(archive.CreateEntry($"{LocalizationDirectory}/{FrontendDirectory}/{Path.GetFileName(file)}").Open(), new UTF8Encoding(false));
                writer.Write(fragment.ToJsonString());
            }
            if (foundModule && filesMissingModule.Count > 0)
            {
                throw new InvalidDataException($"Module translations missing in: {string.Join(", ", filesMissingModule)}");
            }
        }
    }

    public static void Install(string extractedRoot, string solutionRoot, string moduleName, string? frontendProjectPath)
    {
        string module = GetModuleName(moduleName);
        string prefix = module + "_";
        var writes = new List<(string Path, string Content)>();
        string backendPath = Path.Combine(extractedRoot, LocalizationDirectory, BackendDirectory);
        if (Directory.Exists(backendPath))
        {
            foreach (string file in Directory.EnumerateFiles(backendPath).OrderBy(x => x, StringComparer.Ordinal))
            {
                string filename = Path.GetFileName(file);
                if (!IsResourceFile(filename))
                {
                    throw new InvalidDataException($"Invalid module resource filename: {filename}");
                }
                XDocument incoming = XDocument.Load(file, LoadOptions.PreserveWhitespace);
                XElement source = incoming.Root ?? throw new InvalidDataException($"Invalid resource file: {file}");
                XElement[] items = source.Elements("data").ToArray();
                string?[] names = items.Select(x => (string?)x.Attribute("name")).ToArray();
                if (names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                {
                    throw new InvalidDataException($"Missing or duplicate module resource keys: {file}");
                }
                if (items.Any(x => !((string?)x.Attribute("name") ?? "").StartsWith(prefix, StringComparison.Ordinal)))
                {
                    throw new InvalidDataException($"Resource belongs to another module: {file}");
                }
                string target = Path.Combine(solutionRoot, PathConst.SharePath, filename);
                XDocument result = File.Exists(target) ? XDocument.Load(target, LoadOptions.PreserveWhitespace) : new XDocument(incoming);
                XElement root = result.Root ?? throw new InvalidDataException($"Invalid resource file: {target}");
                string?[] targetNames = root.Elements("data").Select(x => (string?)x.Attribute("name")).ToArray();
                if (targetNames.Any(string.IsNullOrWhiteSpace) || targetNames.Distinct(StringComparer.Ordinal).Count() != targetNames.Length)
                {
                    throw new InvalidDataException($"Missing or duplicate target resource keys: {target}");
                }
                if (File.Exists(target))
                {
                    foreach (XElement item in items)
                    {
                        string name = (string)item.Attribute("name")!;
                        XElement? existing = root.Elements("data").SingleOrDefault(x => (string?)x.Attribute("name") == name);
                        if (existing is null)
                        {
                            root.Add(new XElement(item));
                        }
                        else if (!XNode.DeepEquals(existing, item))
                        {
                            throw new InvalidDataException($"Conflicting resource key '{name}' in {target}");
                        }
                    }
                }
                using var text = new Utf8StringWriter();
                result.Save(text);
                writes.Add((target, text.ToString()));
            }
        }

        string frontendPath = Path.Combine(extractedRoot, LocalizationDirectory, FrontendDirectory);
        if (frontendProjectPath is not null && Directory.Exists(frontendPath))
        {
            string key = module.ToLowerInvariant();
            foreach (string file in Directory.EnumerateFiles(frontendPath).OrderBy(x => x, StringComparer.Ordinal))
            {
                string filename = Path.GetFileName(file);
                if (!filename.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Invalid frontend resource filename: {filename}");
                }
                JsonObject incoming = JsonNode.Parse(File.ReadAllText(file)) as JsonObject
                    ?? throw new InvalidDataException($"Expected JSON object: {file}");
                if (incoming.Count != 1 || incoming[key] is not JsonObject)
                {
                    throw new InvalidDataException($"Invalid module translation: {file}");
                }
                string target = Path.Combine(frontendProjectPath, "src", "assets", "i18n", filename);
                JsonObject result = File.Exists(target)
                    ? JsonNode.Parse(File.ReadAllText(target)) as JsonObject ?? throw new InvalidDataException($"Expected JSON object: {target}")
                    : new JsonObject();
                MergeObjects(result, incoming, target);
                writes.Add((target, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
            }
        }

        // Validate every file before making any changes, so conflicts do not partially merge translations.
        foreach ((string path, string content) in writes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }
    }

    private static void MergeObjects(JsonObject target, JsonObject incoming, string path)
    {
        foreach ((string key, JsonNode? value) in incoming)
        {
            if (!target.TryGetPropertyValue(key, out JsonNode? current))
            {
                target[key] = value?.DeepClone();
            }
            else if (current is JsonObject currentObject && value is JsonObject newObject)
            {
                MergeObjects(currentObject, newObject, path);
            }
            else if (!JsonNode.DeepEquals(current, value))
            {
                throw new InvalidDataException($"Conflicting translation key '{key}' in {path}");
            }
        }
    }

    private static bool IsResourceFile(string name) =>
        name.Equals("Localizer.resx", StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith("Localizer.", StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".resx", StringComparison.OrdinalIgnoreCase));

    private static string GetModuleName(string moduleName)
    {
        if (!moduleName.EndsWith("Mod", StringComparison.Ordinal) || moduleName.Length <= 3
            || moduleName.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
        {
            throw new InvalidDataException($"Invalid module name: {moduleName}");
        }
        return moduleName[..^3];
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}
