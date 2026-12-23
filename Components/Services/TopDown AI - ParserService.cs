using System.Text;
using System.Text.RegularExpressions;

namespace StoryGameTools.Components.Services
{
    public class ScriptParserService
    {
        private static readonly Regex CharacterLineRegex = new(@"^(\?\?\?|[A-Za-z0-9_]+):\s*$");  // regex for finding when a character change occurs
        private static readonly Regex EmotionTagRegex = new(@"#\s*(.+)$");  // regex for finding an emotion tag
        private static readonly Regex AutoLineRegex = new(@"^#\s*auto\s+(start|stop|end)\s*$", RegexOptions.IgnoreCase); // regex for finding when text should start/stop auto-continuing without player interaction
        private static readonly Regex ActionTagRegex = new(@"^\s*action\s*:", RegexOptions.IgnoreCase); // regex for finding tags where an action occurs (used to differentiate between character actions and emotion tags)

        private readonly EmotionAnalyserService _emotionAnalyser;

        public ScriptParserService(EmotionAnalyserService lexicon)
        {
            _emotionAnalyser = lexicon;
        }


        // Parses every script file and stores its generated Ink output and warnings.
        public async Task ParseAllAsync(List<ScriptFile> files, CharacterDatabase db)
        {
            // Keep each file's generated content and diagnostics together.
            foreach (var file in files)
            {
                var result = Parse(file.InputText, db);
                file.OutputText = result.InkOutput;
                file.Warnings = result.Warnings;
            }
        }

        // Converts script text into Ink output while collecting validation warnings.
        public ParseResult Parse(string scriptText, CharacterDatabase db)
        {
            var result = new ParseResult();
            // Normalize line endings so line parsing behaves consistently across platforms.
            var lines = scriptText.Replace("\r\n", "\n").Split('\n');
            var output = new StringBuilder();

            // Preserve speaker and tag state across lines while building the output.
            string? currentCharacter = null;
            bool expectingEmotionTag = false;
            string? pendingTag = null;
            bool isFirstCharacterBlock = true;
            int? autoStartLine = null;

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd();
                var lineNum = i + 1;

                var charMatch = CharacterLineRegex.Match(line.Trim());
                if (charMatch.Success)
                {
                    // A speaker change leaves any pending tag unused and requires a tag on the next dialogue.
                    if (pendingTag != null)
                    {
                        result.Warnings.Add($"Line {lineNum}: emotion tag '{pendingTag}' was never applied to a dialogue line before the character changed.");
                        pendingTag = null;
                    }

                    currentCharacter = charMatch.Groups[1].Value;
                    expectingEmotionTag = true;
                    ValidateCharacter(currentCharacter, db, result.Warnings, lineNum);

                    if (!isFirstCharacterBlock)
                        output.AppendLine();
                    isFirstCharacterBlock = false;

                    continue;
                }

                var autoMatch = AutoLineRegex.Match(line.Trim());
                if (autoMatch.Success)
                {
                    // Track the open auto interval to detect duplicate starts and unmatched stops/ends.
                    var directive = autoMatch.Groups[1].Value;
                    bool starting = directive.Equals("start", StringComparison.OrdinalIgnoreCase);
                    if (starting)
                    {
                        if (autoStartLine.HasValue)
                            result.Warnings.Add($"Line {lineNum}: auto start encountered before the auto section from line {autoStartLine.Value} was ended.");
                        else
                            autoStartLine = lineNum;
                    }
                    else
                    {
                        if (!autoStartLine.HasValue)
                            result.Warnings.Add($"Line {lineNum}: auto {directive.ToLowerInvariant()} encountered without a preceding auto start.");
                        else
                            autoStartLine = null;
                    }

                    output.AppendLine($"~autoAdvance = {(starting ? "true" : "false")}");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (currentCharacter == null)
                {
                    result.Warnings.Add($"Line {lineNum}: dialogue found before any character was set.");
                    output.AppendLine(line);
                    continue;
                }

                var tagMatch = EmotionTagRegex.Match(line);
                bool hasTag = tagMatch.Success;
                string dialogueText = hasTag ? line[..tagMatch.Index].TrimEnd() : line;
                string dialogueForAnalysis = dialogueText;
                bool hasDialogueText = !string.IsNullOrWhiteSpace(dialogueText);
                string? inlineTag = null;
                string? trailingComment = null;

                if (hasTag)
                {
                    (inlineTag, trailingComment) = SplitTagAndComment(tagMatch.Groups[1].Value);
                    if (trailingComment != null)
                        dialogueText = hasDialogueText ? $"{dialogueText} {trailingComment}" : trailingComment;
                }

                bool hasEmotionTag = inlineTag != null && IsEmotionTag(inlineTag);
                string? actionTag = inlineTag != null && ActionTagRegex.IsMatch(inlineTag)
                    ? inlineTag.Trim()
                    : null;

                if (!hasEmotionTag)
                    inlineTag = null;

                if (hasTag && !hasDialogueText)
                {
                    if (!hasEmotionTag)
                    {
                        if (actionTag != null)
                            output.AppendLine($"# {actionTag}");
                        if (trailingComment != null)
                            output.AppendLine(trailingComment);
                        continue;
                    }

                    // Tag-only line — defer it to whatever dialogue line comes next.
                    if (pendingTag != null)
                        result.Warnings.Add($"Line {lineNum}: emotion tag '{pendingTag}' was overwritten by a new tag before being applied.");
                    pendingTag = inlineTag;
                    if (trailingComment != null)
                        output.AppendLine(trailingComment);
                    continue;
                }

                string? tagContent;

                if (pendingTag != null)
                {
                    // An inline tag takes precedence when both it and a deferred tag apply.
                    if (hasEmotionTag)
                    {
                        result.Warnings.Add($"Line {lineNum}: a pending tag from an earlier line and an inline tag both apply here; using the inline tag.");
                        tagContent = inlineTag;
                    }
                    else
                    {
                        tagContent = pendingTag;
                    }
                    pendingTag = null;
                }
                else
                {
                    tagContent = inlineTag;
                }

                if (actionTag != null)
                    output.AppendLine($"# {actionTag}");

                if (expectingEmotionTag && tagContent == null)
                {
                    tagContent = "default";
                    result.Warnings.Add($"Line {lineNum}: missing emotion tag on first line after '{currentCharacter}' started talking. Defaulting to 'default'.");
                }

                if (tagContent != null)
                    EmitEmotionCall(currentCharacter, tagContent, db, result.Warnings, lineNum, output);

                if (tagContent != null && dialogueText.Length > 0)
                {
                    // some tags contain multiple emotions as part of a planned feature around emotion swapping mid line
                    // so just get the first emotion (can be updated later to handle multiple emotion tags in one line)
                    var firstEmotionInTag = tagContent.Split(',')[0];  

                    var inferredTone = _emotionAnalyser.InferTone(dialogueForAnalysis);
                    var inferredTagTone = _emotionAnalyser.InferTone(firstEmotionInTag);

                    if (inferredTone != null && inferredTagTone != null && !string.Equals(inferredTone, inferredTagTone, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Warnings.Add(
                            $"Line {lineNum}: dialogue wording suggests the tone is '{inferredTone}' but the tag tone is '{inferredTagTone}'. Emotion tag is '{firstEmotionInTag}'.");
                    }
                }
                                
                expectingEmotionTag = false;
                output.AppendLine(dialogueText);
            }

            // Report an auto interval that remained open at the end of the script.
            if (autoStartLine.HasValue)
                result.Warnings.Add($"Line {autoStartLine.Value}: auto start was never ended with an auto stop or auto end.");

            result.InkOutput = output.ToString();
            return result;
        }

        // returns wether #tag is an emotion or something to be ignored
        private static bool IsEmotionTag(string tagContent)
        {
            if (ActionTagRegex.IsMatch(tagContent))
                return false;

            var letters = tagContent.Where(char.IsLetter).ToList();
            
            return letters.Count > 0 && !letters.All(char.IsUpper);
        }

        private static (string Tag, string? Comment) SplitTagAndComment(string tagContent)
        {
            int commentIndex = tagContent.IndexOf("//", StringComparison.Ordinal);
            return commentIndex < 0
                ? (tagContent.Trim(), null)
                : (tagContent[..commentIndex].TrimEnd(), tagContent[commentIndex..]);
        }

        // Validates an emotion tag and writes its corresponding character-change or emotion-swap call.
        private void EmitEmotionCall(string character, string tagContent, CharacterDatabase db,
            List<string> warnings, int lineNum, StringBuilder output)
        {
            // A single emotion uses the direct character-change call.
            var parts = tagContent.Split(',')
                .Select(CharacterDatabaseService.NormalizeEmotion)
                .Where(p => p.Length > 0)
                .ToList();

            var charKey = character.ToLowerInvariant();

            if (parts.Count == 1)
            {
                ValidateEmotion(character, parts[0], db, warnings, lineNum);
                output.AppendLine($"{{ChangeCharacter(\"{charKey}\", \"{parts[0]}\")}}");
                return;
            }

            if (parts.Count % 2 == 0)
            {
                // Swap tags need an emotion followed by complete duration/emotion pairs.
                warnings.Add($"Line {lineNum}: malformed emotion tag '{tagContent}' — expected an emotion, then alternating duration/emotion pairs.");
                return;
            }

            for (int i = 0; i + 2 < parts.Count; i += 2)
            {
                if (string.Equals(parts[i], parts[i + 2], StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"Line {lineNum}: swap tag '{tagContent}' transitions to the same emotion ('{parts[i + 2]}') twice in a row.");
                }
            }

            var callArgs = new List<string> { $"\"{charKey}\"" };
            for (int i = 0; i < parts.Count; i++)
            {
                // Even positions are emotions; odd positions are transition durations.
                if (i % 2 == 0)
                {
                    ValidateEmotion(character, parts[i], db, warnings, lineNum);
                    callArgs.Add($"\"{parts[i]}\"");
                }
                else
                {
                    if (!double.TryParse(parts[i], out _))
                        warnings.Add($"Line {lineNum}: expected a number for duration but got '{parts[i]}' in tag '{tagContent}'.");
                    callArgs.Add(parts[i]);
                }
            }

            int transitions = (parts.Count - 1) / 2;
            string functionName = transitions == 1 ? "Swap" : $"Swap{transitions}";
            output.AppendLine($"{{{functionName}({string.Join(", ", callArgs)})}}");
        }

        // Adds a warning when the named character is missing from the character database.
        private void ValidateCharacter(string name, CharacterDatabase db, List<string> warnings, int lineNum)
        {
            // Character keys are stored case-insensitively via lowercase normalization.
            if (!db.Characters.ContainsKey(name.ToLowerInvariant()))
                warnings.Add($"Line {lineNum}: character '{name}' not found in character database.");
        }

        // Adds a warning when an emotion is not defined in the database.
        private void ValidateEmotion(string name, string emotion, CharacterDatabase db, List<string> warnings, int lineNum)
        {
            // Skip the emotion lookup if character validation already reported a missing entry.
            var key = name.ToLowerInvariant();
            if (!db.Characters.TryGetValue(key, out var entry)) return; // already warned above
            
            if (!entry.Emotions.ContainsKey(emotion))
                warnings.Add($"Line {lineNum}: emotion '{emotion}' not found for character '{name}'.");
        }



        // Used for BottomUp AI emotion prediction service. Extracts pure dialogue text from a script (along with emotion tags, which are stored seperately)
        public List<(string Text, string Emotion)> ExtractTrainingExamples(string scriptText)
        {
            return ExtractTrainingExamplesWithLineNumbers(scriptText)
                .Select(example => (example.Text, example.Emotion))
                .ToList();
        }

        public List<(int LineNumber, string Text, string Emotion)> ExtractTrainingExamplesWithLineNumbers(string scriptText)
        {
            var examples = new List<(int LineNumber, string Text, string Emotion)>();
            var lines = scriptText.Replace("\r\n", "\n").Split('\n');

            string? pendingTag = null;
            string? currentEmotion = null;
            bool expectingEmotionTag = false;
            bool inCharacterBlock = false;

            for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                var rawLine = lines[lineIndex];
                var line = rawLine.TrimEnd();
                var trimmed = line.Trim();

                if (CharacterLineRegex.IsMatch(trimmed))
                {
                    // A speaker change drops any unused pending tag and resets the carried-forward
                    // emotion — the new character hasn't had one set yet.
                    pendingTag = null;
                    currentEmotion = null;
                    expectingEmotionTag = true;
                    inCharacterBlock = true;
                    continue;
                }

                if (AutoLineRegex.IsMatch(trimmed))
                    continue;

                if (string.IsNullOrWhiteSpace(line) || !inCharacterBlock)
                    continue;

                var tagMatch = EmotionTagRegex.Match(line);
                bool hasTag = tagMatch.Success;
                string dialogueText = hasTag ? line[..tagMatch.Index].TrimEnd() : line;
                string? inlineTag = hasTag ? SplitTagAndComment(tagMatch.Groups[1].Value).Tag : null;
                bool hasEmotionTag = inlineTag != null && IsEmotionTag(inlineTag);
                if (!hasEmotionTag)
                    inlineTag = null;

                if (hasTag && dialogueText.Length == 0)
                {
                    // Tag-only line — defer it to whatever dialogue line comes next.
                    if (hasEmotionTag)
                        pendingTag = inlineTag;
                    continue;
                }

                string? explicitTag = inlineTag ?? pendingTag;
                pendingTag = null;

                if (explicitTag != null)
                {
                    // Swap tags ("happy,2,sad") label the line with the first emotion only for simplicity
                    var firstEmotion = CharacterDatabaseService.NormalizeEmotion(explicitTag.Split(',')[0]);
                    if (firstEmotion.Length > 0)
                        currentEmotion = firstEmotion;
                }
                else if (expectingEmotionTag)
                {
                    // First line after the character started talking with no tag — Parse() defaults
                    // this to "default", so training labels should match what actually gets emitted.
                    currentEmotion = "default";
                }
                // else: no explicit tag and not the first line — currentEmotion carries forward
                // unchanged from whatever the last tagged line set it to.

                expectingEmotionTag = false;

                if (dialogueText.Length > 0 && currentEmotion != null)
                    examples.Add((lineIndex + 1, dialogueText, currentEmotion));
            }

            return examples;
        }
    }
}