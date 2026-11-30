using System.Text;
using System.Text.RegularExpressions;

namespace StoryGameTools.Components.Services
{
    // Trains a TF-IDF + softmax-regression model on your existing script files and
    // predicts the emotion tag for a new line of dialogue text, no character info used.
    public class EmotionPredictorService
    {
        private readonly TfidfVectorizer _vectorizer = new();
        private readonly SoftmaxClassifier _classifier = new();
        private bool _isTrained;

        public int ExampleCount { get; private set; }
        public IReadOnlyList<string> Classes => _classifier.Classes;

        // Pulls (text, emotion) pairs out of every file via ScriptParserService, then fits
        // the vectorizer and classifier on that combined set.
        public void Train(List<ScriptFile> files, ScriptParserService parser)
        {
            var examples = new List<(string Text, string Emotion)>();
            foreach (var file in files)
                examples.AddRange(parser.ExtractTrainingExamples(file.InputText));

            if (examples.Count == 0)
                throw new InvalidOperationException("No (text, emotion) examples could be extracted from the supplied files.");

            _vectorizer.Fit(examples.Select(e => e.Text));

            var featureVectors = examples.Select(e => _vectorizer.Transform(e.Text)).ToArray();
            var labels = examples.Select(e => e.Emotion).ToArray();

            _classifier.Train(featureVectors, labels);

            ExampleCount = examples.Count;
            _isTrained = true;
        }

        public (string Emotion, double Confidence) Predict(string dialogueText)
        {
            RequireTrained();
            var vector = _vectorizer.Transform(dialogueText);
            return _classifier.Predict(vector);
        }

        public IReadOnlyDictionary<string, double> PredictDistribution(string dialogueText)
        {
            RequireTrained();
            var vector = _vectorizer.Transform(dialogueText);
            return _classifier.PredictDistribution(vector);
        }

        private void RequireTrained()
        {
            if (!_isTrained)
                throw new InvalidOperationException("Call Train before Predict.");
        }

        // Builds a fixed vocabulary from a training corpus and converts text into
        // L2-normalized TF-IDF vectors against that vocabulary. Implementation detail of
        // EmotionPredictorService — nothing outside this file needs it directly.
        private class TfidfVectorizer
        {
            private static readonly Regex TokenRegex = new(@"[A-Za-z']+", RegexOptions.Compiled);

            private readonly Dictionary<string, int> _vocabulary = new();
            private double[] _idf = Array.Empty<double>();

            public int VocabularySize => _vocabulary.Count;

            public List<string> Tokenize(string text)
            {
                return TokenRegex.Matches(text.ToLowerInvariant())
                    .Select(m => m.Value)
                    .Where(t => t.Length > 1) // drop single letters and stray apostrophes
                    .ToList();
            }

            // Learns the vocabulary and per-term IDF weights from the training documents.
            public void Fit(IEnumerable<string> documents)
            {
                var documentFrequency = new Dictionary<string, int>();
                int documentCount = 0;

                foreach (var document in documents)
                {
                    documentCount++;
                    foreach (var token in Tokenize(document).Distinct())
                    {
                        documentFrequency[token] = documentFrequency.GetValueOrDefault(token) + 1;
                    }
                }

                _vocabulary.Clear();
                foreach (var token in documentFrequency.Keys.OrderBy(t => t, StringComparer.Ordinal))
                    _vocabulary[token] = _vocabulary.Count;

                _idf = new double[_vocabulary.Count];
                foreach (var (token, index) in _vocabulary)
                {
                    // Smoothed IDF (log((n+1)/(df+1)) + 1) keeps every weight positive and avoids
                    // divide-by-zero behavior for terms seen in every document.
                    _idf[index] = Math.Log((double)(documentCount + 1) / (documentFrequency[token] + 1)) + 1.0;
                }
            }

            // Converts a single piece of text into a TF-IDF vector using the fitted vocabulary.
            // Tokens not seen during Fit are ignored — they contribute no signal at inference time.
            public double[] Transform(string document)
            {
                var vector = new double[_vocabulary.Count];
                var tokens = Tokenize(document);
                if (tokens.Count == 0)
                    return vector;

                var termCounts = new Dictionary<int, int>();
                foreach (var token in tokens)
                {
                    if (_vocabulary.TryGetValue(token, out var index))
                        termCounts[index] = termCounts.GetValueOrDefault(index) + 1;
                }

                foreach (var (index, count) in termCounts)
                {
                    double termFrequency = (double)count / tokens.Count;
                    vector[index] = termFrequency * _idf[index];
                }

                // L2-normalize so short and long lines are comparable to the classifier.
                double norm = Math.Sqrt(vector.Sum(v => v * v));
                if (norm > 0)
                {
                    for (int i = 0; i < vector.Length; i++)
                        vector[i] /= norm;
                }

                return vector;
            }
        }

        // Multinomial logistic regression (softmax over a linear score per class), trained
        // with plain per-example SGD. One weight vector per emotion label, same length as
        // the TF-IDF feature vector. Implementation detail of EmotionPredictorService.
        private class SoftmaxClassifier
        {
            private double[][] _weights = Array.Empty<double[]>(); // [classIndex][featureIndex]
            private double[] _bias = Array.Empty<double>();
            private List<string> _classes = new();

            public IReadOnlyList<string> Classes => _classes;

            public void Train(double[][] features, string[] labels, int epochs = 200, double learningRate = 0.1, double l2 = 0.0001)
            {
                if (features.Length == 0)
                    throw new ArgumentException("No training examples provided.");
                if (features.Length != labels.Length)
                    throw new ArgumentException("Feature and label counts must match.");

                _classes = labels.Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList();
                int classCount = _classes.Count;
                int featureCount = features[0].Length;
                var classIndex = _classes.Select((label, i) => (label, i)).ToDictionary(x => x.label, x => x.i);

                _weights = new double[classCount][];
                for (int c = 0; c < classCount; c++)
                    _weights[c] = new double[featureCount];
                _bias = new double[classCount];

                int exampleCount = features.Length;
                var order = Enumerable.Range(0, exampleCount).ToArray();
                var rng = new Random(42); // fixed seed: training is reproducible run to run

                for (int epoch = 0; epoch < epochs; epoch++)
                {
                    Shuffle(order, rng);

                    foreach (var i in order)
                    {
                        var x = features[i];
                        int trueClass = classIndex[labels[i]];
                        var probabilities = Softmax(x);

                        for (int c = 0; c < classCount; c++)
                        {
                            // Gradient of cross-entropy loss w.r.t. this class's score:
                            // predicted probability minus 1 for the true class, minus 0 otherwise.
                            double gradCoefficient = probabilities[c] - (c == trueClass ? 1.0 : 0.0);
                            var weights = _weights[c];

                            for (int f = 0; f < featureCount; f++)
                            {
                                double gradient = gradCoefficient * x[f] + l2 * weights[f];
                                weights[f] -= learningRate * gradient;
                            }

                            _bias[c] -= learningRate * gradCoefficient;
                        }
                    }
                }
            }

            public (string Label, double Confidence) Predict(double[] features)
            {
                var probabilities = Softmax(features);
                int best = 0;
                for (int c = 1; c < probabilities.Length; c++)
                {
                    if (probabilities[c] > probabilities[best])
                        best = c;
                }

                return (_classes[best], probabilities[best]);
            }

            public IReadOnlyDictionary<string, double> PredictDistribution(double[] features)
            {
                var probabilities = Softmax(features);
                var result = new Dictionary<string, double>();
                for (int c = 0; c < _classes.Count; c++)
                    result[_classes[c]] = probabilities[c];
                return result;
            }

            private double[] Softmax(double[] x)
            {
                int classCount = _weights.Length;
                var scores = new double[classCount];

                for (int c = 0; c < classCount; c++)
                {
                    double score = _bias[c];
                    var weights = _weights[c];
                    for (int f = 0; f < x.Length; f++)
                        score += weights[f] * x[f];
                    scores[c] = score;
                }

                // Subtract the max score before exponentiating — standard trick to avoid
                // overflow when scores get large.
                double max = scores.Max();
                var exp = scores.Select(s => Math.Exp(s - max)).ToArray();
                double sum = exp.Sum();
                return exp.Select(e => e / sum).ToArray();
            }

            private static void Shuffle(int[] array, Random rng)
            {
                for (int i = array.Length - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (array[i], array[j]) = (array[j], array[i]);
                }
            }
        }
    }
}


































