using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryGameTools.Components.Services
{
    // Trains a TF-IDF + softmax-regression model on your existing script files and
    // predicts the emotion tag for a new line of dialogue text, no character info used.
    public class EmotionPredictorService
    {
        private const int ModelVersion = 1;
        private const string ModelFileName = "emotion-predictor-model.json";
        private readonly ProjectService _projectService;
        private readonly string _legacyAppDataModelPath = Path.Combine(FileSystem.AppDataDirectory, ModelFileName);
        private readonly string? _legacyApplicationModelPath = ResolveLegacyApplicationModelPath();
        private readonly string _migrationMarkerPath = Path.Combine(FileSystem.AppDataDirectory, "emotion-predictor-model-migrated");
        private readonly TfidfVectorizer _vectorizer = new();
        private readonly SoftmaxClassifier _classifier = new();
        private bool _isTrained;

        public EmotionPredictorService(ProjectService projectService)
        {
            _projectService = projectService;
        }

        public int ExampleCount { get; private set; }
        public int TrainingFileCount { get; private set; }
        public bool IsTrained => _isTrained;
        public IReadOnlyList<string> Classes => _classifier.Classes;

        public bool LoadSavedModel()
        {
            ResetModel();
            var projectModelPath = GetActiveProjectModelPath();
            if (projectModelPath is null)
                return false;

            var sourcePath = File.Exists(projectModelPath)
                ? projectModelPath
                : GetLegacyModelPath();
            if (sourcePath is null)
                return false;

            var json = File.ReadAllText(sourcePath);
            var model = JsonSerializer.Deserialize<PersistedModel>(json)
                ?? throw new InvalidDataException("The saved emotion model is empty or invalid.");

            ValidateModel(model);
            if (!string.Equals(sourcePath, projectModelPath, StringComparison.OrdinalIgnoreCase))
            {
                SaveModelAtPath(projectModelPath, JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true }));
                File.WriteAllText(_migrationMarkerPath, Path.GetFullPath(projectModelPath));
            }
            else if (GetLegacyModelPath() is not null)
            {
                File.WriteAllText(_migrationMarkerPath, Path.GetFullPath(projectModelPath));
            }

            _vectorizer.Load(model.Vocabulary!, model.Idf!);
            _classifier.Load(model.Classes!, model.Weights!, model.Bias!);
            ExampleCount = model.ExampleCount;
            TrainingFileCount = model.TrainingFileCount;
            _isTrained = true;

            return true;
        }

        // Pulls (text, emotion) pairs out of every file via ScriptParserService, then fits
        // the vectorizer and classifier on that combined set, replacing any previous model.
        public void Train(List<ScriptFile> files, ScriptParserService parser)
        {
            if (GetActiveProjectModelPath() is null)
                throw new InvalidOperationException("Open or create a project before training so the model can be saved with it.");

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
            TrainingFileCount = files.Count;
            _isTrained = true;
            SaveModel();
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

        private void SaveModel()
        {
            var modelPath = GetActiveProjectModelPath()
                ?? throw new InvalidOperationException("Open or create a project before saving an emotion model.");
            var model = new PersistedModel
            {
                Version = ModelVersion,
                ExampleCount = ExampleCount,
                TrainingFileCount = TrainingFileCount,
                Vocabulary = _vectorizer.ExportVocabulary(),
                Idf = _vectorizer.ExportIdf(),
                Classes = _classifier.ExportClasses(),
                Weights = _classifier.ExportWeights(),
                Bias = _classifier.ExportBias()
            };
            var json = JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true });
            SaveModelAtPath(modelPath, json);
        }

        private static void SaveModelAtPath(string modelPath, string json)
        {
            var modelDirectory = Path.GetDirectoryName(modelPath)
                ?? throw new InvalidOperationException("The emotion model path has no parent directory.");
            Directory.CreateDirectory(modelDirectory);
            var temporaryPath = $"{modelPath}.{Guid.NewGuid():N}.tmp";

            try
            {
                File.WriteAllText(temporaryPath, json);
                File.Move(temporaryPath, modelPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }

        private string? GetActiveProjectModelPath()
        {
            return _projectService.GetProjectPath(ModelFileName);
        }

        private string? GetLegacyModelPath()
        {
            if (File.Exists(_migrationMarkerPath))
                return null;

            if (File.Exists(_legacyAppDataModelPath))
                return _legacyAppDataModelPath;

            return _legacyApplicationModelPath is not null && File.Exists(_legacyApplicationModelPath)
                ? _legacyApplicationModelPath
                : null;
        }

        private static string? ResolveLegacyApplicationModelPath()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
                 directory is not null;
                 directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "StoryGameTools.csproj")))
                    return Path.Combine(directory.FullName, "Data", ModelFileName);
            }

            return null;
        }

        private void ResetModel()
        {
            _vectorizer.Reset();
            _classifier.Reset();
            ExampleCount = 0;
            TrainingFileCount = 0;
            _isTrained = false;
        }

        private static void ValidateModel(PersistedModel model)
        {
            if (model.Version != ModelVersion)
                throw new InvalidDataException($"Unsupported saved emotion model version: {model.Version}.");

            if (model.ExampleCount <= 0 || model.TrainingFileCount <= 0
                || model.Vocabulary is null || model.Idf is null
                || model.Classes is null || model.Classes.Count == 0
                || model.Weights is null || model.Bias is null)
                throw new InvalidDataException("The saved emotion model is incomplete.");

            var featureCount = model.Vocabulary.Count;
            if (model.Vocabulary.Values.Distinct().Count() != featureCount
                || model.Vocabulary.Values.Any(index => index < 0 || index >= featureCount)
                || model.Idf.Length != featureCount
                || model.Idf.Any(value => !double.IsFinite(value))
                || model.Classes.Any(string.IsNullOrWhiteSpace)
                || model.Classes.Distinct(StringComparer.Ordinal).Count() != model.Classes.Count
                || model.Weights.Length != model.Classes.Count
                || model.Weights.Any(weights => weights is null
                    || weights.Length != featureCount
                    || weights.Any(value => !double.IsFinite(value)))
                || model.Bias.Length != model.Classes.Count
                || model.Bias.Any(value => !double.IsFinite(value)))
                throw new InvalidDataException("The saved emotion model contains inconsistent data.");
        }

        private sealed class PersistedModel
        {
            public PersistedModel()
            {
            }

            public int Version { get; set; }
            public int ExampleCount { get; set; }
            public int TrainingFileCount { get; set; }
            public Dictionary<string, int>? Vocabulary { get; set; }
            public double[]? Idf { get; set; }
            public List<string>? Classes { get; set; }
            public double[][]? Weights { get; set; }
            public double[]? Bias { get; set; }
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

            public Dictionary<string, int> ExportVocabulary() => new(_vocabulary);
            public double[] ExportIdf() => _idf.ToArray();

            public void Reset()
            {
                _vocabulary.Clear();
                _idf = Array.Empty<double>();
            }

            public void Load(Dictionary<string, int> vocabulary, double[] idf)
            {
                _vocabulary.Clear();
                foreach (var (token, index) in vocabulary)
                    _vocabulary[token] = index;
                _idf = idf.ToArray();
            }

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

            public List<string> ExportClasses() => _classes.ToList();
            public double[][] ExportWeights() => _weights.Select(weights => weights.ToArray()).ToArray();
            public double[] ExportBias() => _bias.ToArray();

            public void Reset()
            {
                _classes.Clear();
                _weights = Array.Empty<double[]>();
                _bias = Array.Empty<double>();
            }

            public void Load(List<string> classes, double[][] weights, double[] bias)
            {
                _classes = classes.ToList();
                _weights = weights.Select(row => row.ToArray()).ToArray();
                _bias = bias.ToArray();
            }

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


































