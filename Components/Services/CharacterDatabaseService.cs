using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SkiaSharp;

namespace StoryGameTools.Components.Services
{
    public class CharacterDatabaseService
    {
        private readonly ProjectService _projectService;

        private static readonly Regex EmotionCallRegex =
            new(@"\{(ChangeCharacter|Swap\d*)\(([^)]*)\)\}");
        private static readonly Regex QuotedArgRegex = new(@"""([^""]*)""");
        private static readonly Regex EmotionSeparatorRegex = new(@"[^\p{L}\p{Nd}]+");
        private static readonly Regex SourceEmotionTagRegex =
            new(@"#\s*([^\r\n]+)");
        private static readonly Regex SourceActionTagRegex =
            new(@"^action\s*:", RegexOptions.IgnoreCase);
        private static readonly Regex SourceAutoTagRegex =
            new(@"^auto\s+(?:start|stop|end)\s*$", RegexOptions.IgnoreCase);


        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public CharacterDatabaseService(ProjectService projectService)
        {
            _projectService = projectService;
        }

        public async Task<CharacterDatabase> LoadAsync()
        {
            var path = _projectService.GetProjectPath("characters.json");
            if (path == null || !File.Exists(path))
                return new CharacterDatabase();

            var json = await File.ReadAllTextAsync(path);
            var database = JsonSerializer.Deserialize<CharacterDatabase>(json, JsonOptions) ?? new CharacterDatabase();
            if (await EnsureDefaultAssignmentsAsync(database))
                await SaveAsync(database);
            return database;
        }

        public async Task SaveAsync(CharacterDatabase database)
        {
            var path = _projectService.GetProjectPath("characters.json");
            if (path == null)
                throw new InvalidOperationException("No active project.");

            var json = JsonSerializer.Serialize(database, JsonOptions);
            await File.WriteAllTextAsync(path, json);
        }

        public async Task<CharacterEntry> AddCharacterAsync(string id, string displayName)
        {
            var db = await LoadAsync();
            var key = NormalizeId(id);

            if (db.Characters.ContainsKey(key))
                throw new InvalidOperationException($"Character '{key}' already exists.");

            var entry = new CharacterEntry
            {
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? id : displayName
            };
            db.Characters[key] = entry;
            await EnsureDefaultAssignmentsAsync(db);
            await SaveAsync(db);
            return entry;
        }
        
        public async Task RemoveCharacterAsync(string id)
        {
            var db = await LoadAsync();
            var key = NormalizeId(id);
            if (!db.Characters.ContainsKey(key)) return;

            db.Characters.Remove(key);
            await SaveAsync(db);
        }

        public async Task RenameCharacterAsync(string oldId, string newId, string displayName)
        {
            var db = await LoadAsync();
            var oldKey = NormalizeId(oldId);
            var newKey = NormalizeId(newId);

            if (!db.Characters.TryGetValue(oldKey, out var entry))
                throw new InvalidOperationException($"Character '{oldKey}' not found.");

            if (oldKey != newKey)
            {
                if (db.Characters.ContainsKey(newKey))
                    throw new InvalidOperationException($"Character '{newKey}' already exists.");

                var previousImagePaths = entry.Emotions
                    .Where(emotion => NormalizeEmotion(emotion.Key) != "default")
                    .Select(emotion => NormalizePath(emotion.Value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                db.Characters.Remove(oldKey);
                db.Characters[newKey] = entry;

                var movedImages = new List<(string OldPath, string NewPath)>();
                foreach (var oldImagePath in previousImagePaths)
                {
                    var firstReference = db.Characters
                        .SelectMany(character => character.Value.Emotions
                            .Where(emotion => NormalizePath(emotion.Value) == oldImagePath
                                && NormalizeEmotion(emotion.Key) != "default")
                            .Select(emotion => (
                                CharacterId: character.Key,
                                Emotion: NormalizeEmotion(emotion.Key))))
                        .OrderBy(reference => reference.CharacterId, StringComparer.Ordinal)
                        .ThenBy(reference => reference.Emotion, StringComparer.Ordinal)
                        .First();
                    var newImagePath = GetEmotionImagePath(
                        firstReference.CharacterId, firstReference.Emotion);
                    MoveImageReferences(db, oldImagePath, newImagePath);
                    movedImages.Add((oldImagePath, newImagePath));
                }

                entry.DisplayName = displayName;
                await SaveAsync(db);
                foreach (var (oldImagePath, newImagePath) in movedImages)
                {
                    var oldImageFullPath = ResolveProjectPath(oldImagePath);
                    var newImageFullPath = ResolveProjectPath(newImagePath);
                    if (!IsImageStorePath(oldImagePath)
                        && !string.Equals(oldImageFullPath, newImageFullPath, StringComparison.OrdinalIgnoreCase)
                        && File.Exists(oldImageFullPath))
                        File.Delete(oldImageFullPath);
                }
                return;
            }

            entry.DisplayName = displayName;
            await SaveAsync(db);
        }

        public async Task RenameEmotionAsync(string characterId, string oldEmotion, string newEmotion)
        {
            var db = await LoadAsync();
            var characterKey = NormalizeId(characterId);
            if (!db.Characters.TryGetValue(characterKey, out var entry))
                throw new InvalidOperationException($"Character '{characterKey}' not found.");

            var oldKey = NormalizeEmotion(oldEmotion);
            var newKey = NormalizeEmotion(newEmotion);

            if (string.IsNullOrWhiteSpace(newKey))
                throw new InvalidOperationException("Emotion name is required.");
            if (newKey is "default" or "blank")
                throw new InvalidOperationException($"'{newKey}' is reserved and cannot be used as an emotion name.");
            if (newKey == oldKey) return;
            if (entry.Emotions.Keys.Any(emotion => NormalizeEmotion(emotion) == newKey))
                throw new InvalidOperationException($"'{newKey}' already exists on this character.");

            if (!entry.Emotions.TryGetValue(oldKey, out var imagePath))
                throw new InvalidOperationException($"Emotion '{oldKey}' not found on '{characterKey}'.");

            var fullImagePath = ResolveProjectPath(imagePath);
            if (!File.Exists(fullImagePath) ||
                !Path.GetExtension(fullImagePath).Equals(".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The image for '{oldKey}' is missing or is not a PNG.");

            var usedByAnotherCharacter = db.Characters
                .Where(character => character.Key != characterKey)
                .Any(character => character.Value.Emotions.Keys
                    .Any(emotion => NormalizeEmotion(emotion) == oldKey));

            entry.Emotions[newKey] = imagePath;
            entry.Emotions.Remove(oldKey);
            if (!db.GlobalEmotions.Any(emotion => NormalizeEmotion(emotion) == newKey))
                db.GlobalEmotions.Add(newKey);
            if (!usedByAnotherCharacter)
                db.GlobalEmotions.RemoveAll(emotion => NormalizeEmotion(emotion) == oldKey);

            var canonicalReference = db.Characters
                .SelectMany(character => character.Value.Emotions
                    .Where(emotion => NormalizePath(emotion.Value) == NormalizePath(imagePath)
                        && NormalizeEmotion(emotion.Key) != "default")
                    .Select(emotion => (CharacterId: character.Key, Emotion: NormalizeEmotion(emotion.Key))))
                .OrderBy(reference => reference.CharacterId, StringComparer.Ordinal)
                .ThenBy(reference => reference.Emotion, StringComparer.Ordinal)
                .First();
            var canonicalPath = GetEmotionImagePath(canonicalReference.CharacterId, canonicalReference.Emotion);
            var oldFullPath = ResolveProjectPath(imagePath);
            var newFullPath = ResolveProjectPath(canonicalPath);
            MoveImageReferences(db, imagePath, canonicalPath);
            await SaveAsync(db);
            if (!IsImageStorePath(imagePath)
                && !string.Equals(oldFullPath, newFullPath, StringComparison.OrdinalIgnoreCase)
                && File.Exists(oldFullPath))
                File.Delete(oldFullPath);
        }

        public async Task SetEmotionAsync(string characterId, string emotion, string relativePath)
        {
            var imagePath = ResolveProjectPath(relativePath);
            if (!Path.GetExtension(imagePath).Equals(".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Emotion images must be PNG files.");
            if (!File.Exists(imagePath))
                throw new FileNotFoundException("The selected emotion image does not exist.", imagePath);

            await AssignImageAsync(characterId, emotion, await File.ReadAllBytesAsync(imagePath),
                Path.GetFileName(imagePath));
        }

        public async Task AddGlobalEmotionAsync(string emotion)
        {
            var db = await LoadAsync();
            var key = NormalizeEmotion(emotion);

            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("Emotion name is required.");
            if (db.GlobalEmotions.Any(existing => NormalizeEmotion(existing) == key))
                throw new InvalidOperationException($"Global emotion '{key}' already exists.");

            db.GlobalEmotions.Add(key);
            db.GlobalEmotions = db.GlobalEmotions
                .Select(NormalizeEmotion)
                .Where(existing => existing.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(existing => existing == "default" ? "" : "z_" + existing, StringComparer.Ordinal)
                .ToList();
            await SaveAsync(db);
        }

        public async Task RemoveGlobalEmotionAsync(string emotion)
        {
            var db = await LoadAsync();
            var key = NormalizeEmotion(emotion);

            if (string.IsNullOrWhiteSpace(key) || key is "default" or "blank")
                throw new InvalidOperationException("This is not a removable global emotion.");
            if (!db.GlobalEmotions.Any(existing => NormalizeEmotion(existing) == key))
                throw new InvalidOperationException($"Global emotion '{key}' was not found.");
            if (db.Characters.Any(character =>
                    character.Value.Emotions.Keys.Any(existing => NormalizeEmotion(existing) == key)))
                throw new InvalidOperationException(
                    $"Global emotion '{key}' is assigned to a character and cannot be removed.");
            db.GlobalEmotions.RemoveAll(existing => NormalizeEmotion(existing) == key);
            await SaveAsync(db);
        }

        public async Task RemoveEmotionAsync(string characterId, string emotion)
        {
            var db = await LoadAsync();
            var key = NormalizeId(characterId);

            if (!db.Characters.TryGetValue(key, out var entry))
                throw new InvalidOperationException($"Character '{key}' not found.");

            var emotionKey = NormalizeEmotion(emotion);
            if (emotionKey == "default" || emotionKey == "blank")
                throw new InvalidOperationException($"'{emotionKey}' is reserved and cannot be removed.");
            if (!entry.Emotions.Remove(emotionKey, out var imagePath))
                throw new InvalidOperationException($"Emotion '{emotionKey}' was not found on '{key}'.");

            var stillUsedByCharacter = db.Characters
                .SelectMany(character => character.Value.Emotions)
                .Any(existing => NormalizeEmotion(existing.Key) == emotionKey);
            if (!stillUsedByCharacter)
                db.GlobalEmotions.RemoveAll(existing => NormalizeEmotion(existing) == emotionKey);

            await SaveAsync(db);

            var normalizedImagePath = NormalizePath(imagePath);
            var imageStillReferenced = db.Characters
                .SelectMany(character => character.Value.Emotions.Values)
                .Any(existing => NormalizePath(existing) == normalizedImagePath);
            if (!imageStillReferenced && IsCharacterImagePath(normalizedImagePath, key))
            {
                var fullImagePath = ResolveProjectPath(normalizedImagePath);
                if (File.Exists(fullImagePath))
                    File.Delete(fullImagePath);
            }
        }

        public async Task SetDefaultEmotionAsync(string characterId, string emotion)
        {
            var db = await LoadAsync();
            var key = NormalizeId(characterId);

            if (!db.Characters.TryGetValue(key, out var entry))
                throw new InvalidOperationException($"Character '{key}' not found.");

            var emo = NormalizeEmotion(emotion);
            if (!entry.Emotions.TryGetValue(emo, out var path))
                throw new InvalidOperationException($"Emotion '{emo}' not found on '{key}'.");

            entry.Emotions["default"] = path;
            await SaveAsync(db);
        }

        public HashSet<string> ScanEmotionsFromScripts(string scriptsFolder)
        {
            var found = new HashSet<string>();
            foreach (var file in Directory.GetFiles(scriptsFolder, "*.ink"))
            {
                var text = File.ReadAllText(file);
                foreach (Match call in EmotionCallRegex.Matches(text))
                {
                    var args = QuotedArgRegex.Matches(call.Groups[2].Value)
                                            .Select(m => NormalizeEmotion(m.Groups[1].Value))
                                            .Skip(1); // first quoted arg is the character id
                    foreach (var emo in args)
                        if (emo != "default") found.Add(emo);
                }
            }
            return found;
        }

        public HashSet<string> ScanEmotionsFromScriptTexts(IEnumerable<string> scripts)
        {
            var found = new HashSet<string>();
            foreach (var script in scripts)
            {
                foreach (Match tagMatch in SourceEmotionTagRegex.Matches(script))
                {
                    var tagContent = tagMatch.Groups[1].Value;
                    var nextTagIndex = tagContent.IndexOf('#');
                    if (nextTagIndex >= 0)
                        tagContent = tagContent[..nextTagIndex];
                    var commentIndex = tagContent.IndexOf("//", StringComparison.Ordinal);
                    if (commentIndex >= 0)
                        tagContent = tagContent[..commentIndex];
                    tagContent = tagContent.Trim();
                    tagContent = tagContent.TrimStart('#').TrimStart();

                    if (SourceActionTagRegex.IsMatch(tagContent))
                        continue;
                    if (SourceAutoTagRegex.IsMatch(tagContent))
                        continue;

                    var letters = tagContent.Where(char.IsLetter).ToList();
                    if (letters.Count == 0 || letters.All(char.IsUpper))
                        continue;

                    foreach (var part in tagContent.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var emotion = NormalizeEmotion(part);
                        if (emotion.Length > 0 && emotion != "default"
                            && !double.TryParse(emotion, out _))
                            found.Add(emotion);
                    }
                }
            }
            return found;
        }

        public async Task SyncGlobalEmotionsAsync(IEnumerable<string> scriptEmotions)
        {
            var db = await LoadAsync();
            foreach (var character in db.Characters.Values)
            {
                var normalizedEmotions = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (emotion, imagePath) in character.Emotions)
                {
                    var normalizedEmotion = NormalizeEmotion(emotion);
                    if (normalizedEmotions.ContainsKey(normalizedEmotion))
                        throw new InvalidOperationException(
                            $"Character '{character.DisplayName}' has duplicate emotion names after normalization: '{normalizedEmotion}'.");

                    normalizedEmotions[normalizedEmotion] = NormalizePath(imagePath);
                }

                character.Emotions = normalizedEmotions;
            }

            db.GlobalEmotions = db.GlobalEmotions
                .Concat(scriptEmotions)
                .Concat(db.Characters.Values.SelectMany(c => c.Emotions.Keys))
                .Select(NormalizeEmotion)
                .Where(e => e.Length > 0)
                .Distinct()
                .OrderBy(e => e == "default" ? "" : "z_" + e)
                .ToList();
            await SaveAsync(db);
        }

        public async Task RemoveActionEmotionsAsync()
        {
            var db = await LoadAsync();
            var assignedEmotions = db.Characters.Values
                .SelectMany(character => character.Emotions.Keys)
                .Select(NormalizeEmotion)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            db.GlobalEmotions.RemoveAll(emotion =>
            {
                var normalized = NormalizeEmotion(emotion);
                var isActionEmotion = normalized == "action"
                    || normalized.StartsWith("action_", StringComparison.OrdinalIgnoreCase);
                return isActionEmotion && !assignedEmotions.Contains(normalized);
            });
            await SaveAsync(db);
        }


        public async Task AssignImageAsync(
            string characterId, string emotion, byte[] pngBytes, string? sourceFileName = null)
        {
            var db = await LoadAsync();
            var charKey = NormalizeId(characterId);
            var emoKey = NormalizeEmotion(emotion);

            if (!db.Characters.TryGetValue(charKey, out var entry))
                throw new InvalidOperationException($"Character '{charKey}' not found.");
            if (string.IsNullOrWhiteSpace(emoKey) || emoKey is "default" or "blank")
                throw new InvalidOperationException("A valid non-reserved emotion is required.");
            if (!IsPng(pngBytes))
                throw new InvalidOperationException("The selected image is not a valid PNG.");

            var imageRoot = _projectService.GetProjectPath("images")
                ?? throw new InvalidOperationException("No active project.");
            var sourcePath = FindMatchingProjectImage(imageRoot, sourceFileName, pngBytes);
            var sourceRelativePath = sourcePath == null
                ? null
                : NormalizePath(Path.GetRelativePath(
                    _projectService.ActiveProjectPath!, sourcePath));
            var sourceHasReferences = sourceRelativePath != null && db.Characters
                .SelectMany(character => character.Value.Emotions)
                .Any(emotion => NormalizeEmotion(emotion.Key) != "default"
                    && NormalizePath(emotion.Value) == sourceRelativePath);

            var destinationRelativePath = sourceHasReferences
                ? sourceRelativePath!
                : GetEmotionImagePath(charKey, emoKey);
            var destinationPath = ResolveProjectPath(destinationRelativePath);
            var previousEmotionPath = entry.Emotions.TryGetValue(emoKey, out var previousPath)
                ? NormalizePath(previousPath)
                : null;

            var destinationIsShared = db.Characters.Any(character =>
                character.Value.Emotions.Any(existing =>
                    NormalizePath(existing.Value) == destinationRelativePath
                    && (character.Key != charKey || NormalizeEmotion(existing.Key) != emoKey)
                    && !(character.Key == charKey
                        && NormalizeEmotion(existing.Key) == "default"
                        && entry.Emotions.TryGetValue(emoKey, out var currentPath)
                        && NormalizePath(currentPath) == destinationRelativePath)));
            if (destinationIsShared
                && (!sourceHasReferences || sourceRelativePath != destinationRelativePath))
                throw new InvalidOperationException(
                    $"'{destinationRelativePath}' is shared with another emotion and cannot be replaced.");

            if (sourceHasReferences)
            {
                entry.Emotions[emoKey] = sourceRelativePath!;
                var canonicalReference = db.Characters
                    .SelectMany(character => character.Value.Emotions
                        .Where(existing => NormalizePath(existing.Value) == sourceRelativePath
                            && NormalizeEmotion(existing.Key) != "default")
                        .Select(existing => (CharacterId: character.Key, Emotion: NormalizeEmotion(existing.Key))))
                    .OrderBy(reference => reference.CharacterId, StringComparer.Ordinal)
                    .ThenBy(reference => reference.Emotion, StringComparer.Ordinal)
                    .First();
                destinationRelativePath = GetEmotionImagePath(
                    canonicalReference.CharacterId, canonicalReference.Emotion);
                destinationPath = ResolveProjectPath(destinationRelativePath);
            }

            var destinationHasOtherReferences = db.Characters.Any(character =>
                character.Value.Emotions.Any(existing =>
                    NormalizePath(existing.Value) == destinationRelativePath
                    && NormalizePath(existing.Value) != sourceRelativePath
                    && (character.Key != charKey || NormalizeEmotion(existing.Key) != emoKey)
                    && !(character.Key == charKey
                        && NormalizeEmotion(existing.Key) == "default"
                        && previousEmotionPath == destinationRelativePath)));
            if (destinationHasOtherReferences)
                throw new InvalidOperationException(
                    $"'{destinationRelativePath}' is already used by another emotion.");

            var replacingCurrentImage = previousEmotionPath == destinationRelativePath;
            if (File.Exists(destinationPath) && sourcePath != null
                && !string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath),
                    StringComparison.OrdinalIgnoreCase)
                && !replacingCurrentImage
                && !File.ReadAllBytes(destinationPath).AsSpan().SequenceEqual(pngBytes))
                throw new IOException($"An image already exists at '{destinationRelativePath}'.");

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await File.WriteAllBytesAsync(destinationPath, pngBytes);

            if (sourceHasReferences && sourceRelativePath != destinationRelativePath)
            {
                foreach (var character in db.Characters.Values)
                    foreach (var key in character.Emotions.Keys.ToArray())
                        if (NormalizePath(character.Emotions[key]) == sourceRelativePath)
                            character.Emotions[key] = destinationRelativePath;
            }

            entry.Emotions[emoKey] = destinationRelativePath;
            if (!db.GlobalEmotions.Any(existing => NormalizeEmotion(existing) == emoKey))
                db.GlobalEmotions.Add(emoKey);
            db.GlobalEmotions = db.GlobalEmotions
                .Select(NormalizeEmotion)
                .Where(existing => existing.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(existing => existing == "default" ? "" : "z_" + existing, StringComparer.Ordinal)
                .ToList();
            await SaveAsync(db);

            var sourceStillReferenced = sourceRelativePath != null
                && db.Characters.SelectMany(character => character.Value.Emotions.Values)
                    .Any(existing => NormalizePath(existing) == sourceRelativePath);
            if (sourcePath != null
                && !sourceStillReferenced
                && !IsImageStorePath(sourceRelativePath)
                && !string.Equals(
                    Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath),
                    StringComparison.OrdinalIgnoreCase))
                File.Delete(sourcePath);

            if (previousEmotionPath != null && previousEmotionPath != destinationRelativePath)
            {
                var previousImageStillReferenced = db.Characters
                    .SelectMany(character => character.Value.Emotions.Values)
                    .Any(existing => NormalizePath(existing) == previousEmotionPath);
                if (!previousImageStillReferenced && IsCharacterImagePath(previousEmotionPath, charKey))
                {
                    var previousFullPath = ResolveProjectPath(previousEmotionPath);
                    if (File.Exists(previousFullPath))
                        File.Delete(previousFullPath);
                }
            }
        }

        public static string NormalizeId(string id) =>
            (id ?? "").Trim().ToLowerInvariant().Replace(' ', '_');

        public static string NormalizeEmotion(string emotion) =>
            EmotionSeparatorRegex.Replace((emotion ?? "").Trim().ToLowerInvariant(), "_").Trim('_');

        public static string NormalizePath(string path) =>
            (path ?? "").Replace('\\', '/').TrimStart('/');

        private string ResolveProjectPath(string relativePath)
        {
            var projectRoot = _projectService.ActiveProjectPath
                ?? throw new InvalidOperationException("No active project.");
            var fullPath = Path.GetFullPath(Path.Combine(
                projectRoot, NormalizePath(relativePath).Replace('/', Path.DirectorySeparatorChar)));
            var rootWithSeparator = Path.GetFullPath(projectRoot)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Image paths must remain inside the active project.");

            return fullPath;
        }

        private static string GetEmotionImagePath(string characterId, string emotion)
        {
            var folderName = GetFilesystemCharacterName(characterId);
            return $"images/{folderName}/{folderName}_{NormalizeEmotion(emotion)}.png";
        }

        private static string GetFilesystemCharacterName(string characterId)
        {
            var normalizedId = NormalizeId(characterId);
            var invalidCharacters = Path.GetInvalidFileNameChars();
            var safeId = new StringBuilder(normalizedId.Length);
            foreach (var character in normalizedId)
                safeId.Append(invalidCharacters.Contains(character) || char.IsControl(character)
                    ? '_'
                    : character);

            var result = safeId.ToString().Trim(' ', '.');
            if (string.IsNullOrEmpty(result))
                result = "character";

            if (result.Equals("CON", StringComparison.OrdinalIgnoreCase)
                || result.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || result.Equals("AUX", StringComparison.OrdinalIgnoreCase)
                || result.Equals("NUL", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(result, @"^(COM|LPT)[1-9]$", RegexOptions.IgnoreCase))
                result = "_" + result;

            var needsSuffix = !string.Equals(result, normalizedId, StringComparison.Ordinal);
            if (!needsSuffix)
                return result;

            var hash = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(normalizedId))).ToLowerInvariant()[..8];
            return $"{result}_{hash}";
        }

        private static bool IsImageStorePath(string? relativePath) =>
            NormalizePath(relativePath ?? "").StartsWith(
                "images/imageStore/", StringComparison.OrdinalIgnoreCase);

        private bool IsCharacterImagePath(string relativePath, string characterId)
        {
            if (IsImageStorePath(relativePath))
                return false;

            var fullPath = ResolveProjectPath(relativePath);
            var characterFolder = ResolveProjectPath($"images/{NormalizeId(characterId)}")
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(characterFolder, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPng(byte[] bytes) =>
            bytes.Length >= 8
            && bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71
            && bytes[4] == 13 && bytes[5] == 10 && bytes[6] == 26 && bytes[7] == 10;

        private async Task<bool> EnsureDefaultAssignmentsAsync(CharacterDatabase database)
        {
            var changed = false;
            foreach (var reservedEmotion in new[] { "default", "blank" })
                if (!database.GlobalEmotions.Any(emotion => NormalizeEmotion(emotion) == reservedEmotion))
                {
                    database.GlobalEmotions.Add(reservedEmotion);
                    changed = true;
                }

            var imageStore = _projectService.GetProjectPath("images/imageStore");
            if (imageStore != null)
                Directory.CreateDirectory(imageStore);

            var defaultImagePath = imageStore == null || !Directory.Exists(imageStore)
                ? null
                : Directory.EnumerateFiles(imageStore, "*.png", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(path =>
                        string.Equals(Path.GetFileNameWithoutExtension(path), "default",
                            StringComparison.OrdinalIgnoreCase));

            var blankImagePath = imageStore == null || !Directory.Exists(imageStore)
                ? null
                : Directory.EnumerateFiles(imageStore, "*.png", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(path =>
                        string.Equals(Path.GetFileNameWithoutExtension(path), "blank",
                            StringComparison.OrdinalIgnoreCase));

            byte[]? defaultBytes = null;
            if (defaultImagePath != null)
            {
                var candidate = await File.ReadAllBytesAsync(defaultImagePath);
                if (IsPng(candidate))
                    defaultBytes = candidate;
            }

            byte[] blankBytes;
            if (blankImagePath != null)
            {
                blankBytes = await File.ReadAllBytesAsync(blankImagePath);
                if (!IsPng(blankBytes))
                    blankBytes = await CreateTransparentImageAsync(imageStore!, "blank");
            }
            else
            {
                blankBytes = await CreateTransparentImageAsync(imageStore!, "blank");
                changed = true;
            }

            foreach (var emotion in new[] { "default", "blank" })
            {
                var sourceBytes = emotion == "default" ? defaultBytes : blankBytes;
                if (sourceBytes == null)
                {
                    foreach (var entry in database.Characters.Values)
                        if (entry.Emotions.Remove(emotion))
                            changed = true;
                    continue;
                }

                foreach (var (characterId, entry) in database.Characters)
                {
                    var destinationRelativePath = GetEmotionImagePath(characterId, emotion);
                    var destinationPath = ResolveProjectPath(destinationRelativePath);
                    var destinationDirectory = Path.GetDirectoryName(destinationPath);
                    if (string.IsNullOrWhiteSpace(destinationDirectory))
                        throw new InvalidOperationException(
                            $"Could not determine the {emotion} image folder for character '{characterId}'.");

                    Directory.CreateDirectory(destinationDirectory);

                    var destinationNeedsUpdate = !File.Exists(destinationPath)
                        || !File.ReadAllBytes(destinationPath).AsSpan().SequenceEqual(sourceBytes);
                    if (destinationNeedsUpdate)
                    {
                        await File.WriteAllBytesAsync(destinationPath, sourceBytes);
                        changed = true;
                    }

                    if (!entry.Emotions.TryGetValue(emotion, out var assignedPath)
                        || NormalizePath(assignedPath) != destinationRelativePath)
                    {
                        entry.Emotions[emotion] = destinationRelativePath;
                        changed = true;
                    }
                }
            }

            return changed;
        }

        private static async Task<byte[]> CreateTransparentImageAsync(string imageStore, string fileName)
        {
            var path = Path.Combine(imageStore, $"{fileName}.png");
            using var image = new SKBitmap(1, 1);
            image.Erase(SKColors.Transparent);
            using var encoded = SKImage.FromBitmap(image).Encode(SKEncodedImageFormat.Png, 100);
            await using var stream = File.Create(path);
            encoded.SaveTo(stream);
            return await File.ReadAllBytesAsync(path);
        }

        private static string? FindMatchingProjectImage(string imageRoot, string? fileName, byte[] bytes)
        {
            if (string.IsNullOrWhiteSpace(fileName) || !Directory.Exists(imageRoot))
                return null;

            var matchingFiles = Directory.EnumerateFiles(imageRoot, "*.png", SearchOption.AllDirectories)
                .Where(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase));
            foreach (var path in matchingFiles)
                if (File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                    return path;

            return null;
        }

        private void MoveImageReferences(CharacterDatabase database, string oldRelativePath, string newRelativePath)
        {
            oldRelativePath = NormalizePath(oldRelativePath);
            newRelativePath = NormalizePath(newRelativePath);
            if (oldRelativePath == newRelativePath)
                return;

            var oldPath = ResolveProjectPath(oldRelativePath);
            var newPath = ResolveProjectPath(newRelativePath);
            if (!File.Exists(oldPath))
                throw new FileNotFoundException("The emotion image could not be found.", oldPath);

            Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
            if (File.Exists(newPath))
            {
                if (!File.ReadAllBytes(oldPath).AsSpan().SequenceEqual(File.ReadAllBytes(newPath)))
                    throw new IOException($"An image already exists at '{newRelativePath}'.");
            }
            else
            {
                File.Copy(oldPath, newPath);
            }
            foreach (var entry in database.Characters.Values)
                foreach (var emotion in entry.Emotions.Keys.ToArray())
                    if (NormalizePath(entry.Emotions[emotion]) == oldRelativePath)
                        entry.Emotions[emotion] = newRelativePath;
        }
    }
}