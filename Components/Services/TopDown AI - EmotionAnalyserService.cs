using System.Text;
using System.Text.RegularExpressions;

namespace StoryGameTools.Components.Services
{
    public class EmotionAnalyserService
    {
        private static readonly HashSet<string> NegationWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "not", "no", "never", "n't", "cant", "won't", "doesn't", "isn't"
        };

        // hard-coded lexicon: emotion -> trigger words.
        private static readonly Dictionary<string, HashSet<string>> Lexicon = new(StringComparer.OrdinalIgnoreCase)
        {
            ["happy"] = new()
            {
                "happy", "great", "glad", "yay", "love", "awesome", "wonderful", "very happy",
                "fine", "really fine", "absolutely fine", "exciting", "really exciting"
            },

            ["angry"] = new()
            {
                "angry", "furious", "stupid", "hate", "damn", "sick", "mad",
                "guilty",
            },

            ["sad"] = new()
            {
                "sad", "sorry", "miss", "cry", "lonely", "hurt",
                "gloomy"
            },

            ["scared"] = new()
            {
                "scared", "afraid", "terrified", "help", "run", "dangerous",
                "surprised", "strange", 
            },
        };

        private static readonly Regex Tokenizer = new(@"[A-Za-z']+");

        // Returns the highest-scoring emotion, or null if nothing in the lexicon matched.
        public string? InferTone(string dialogueText)
        {
            var tokens = Tokenizer.Matches(dialogueText).Select(m => m.Value.ToLowerInvariant()).ToList();
            var scores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < tokens.Count; i++)
            {
                var word = tokens[i];
                var precededByNegation = i > 0 && NegationWords.Contains(tokens[i - 1]);

                foreach (var (emotion, words) in Lexicon)
                {
                    if (!words.Contains(word)) continue;
                    scores.TryGetValue(emotion, out var current);

                    // negation flips a hit into the opposite direction by just discarding it
                    scores[emotion] = current + (precededByNegation ? -1 : 1);
                }
            }

            var positive = scores.Where(kv => kv.Value > 0).ToList();
            if (positive.Count == 0) return null;

            var maxScore = positive.Max(kv => kv.Value);
            var topScorers = positive.Where(kv => kv.Value == maxScore).ToList();

            // Multiple top scorers means there's a tie which means the wording is ambiguous (so return null if so)         
            return topScorers.Count == 1 ? topScorers[0].Key : null;
        }
    }
}