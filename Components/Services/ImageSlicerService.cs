using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System.Security.Cryptography;
using System.Text.Json;


namespace StoryGameTools.Components.Services
{
    public record SliceGridInfo(int ImageWidth, int ImageHeight, int SliceSize, int Columns, int Rows);

    public class ImageSlicerService
    {
        private const string IndexFileName = ".hashindex.json";
        private readonly ProjectService _projectService;
        private readonly ILoggerService _logger;

        public ImageSlicerService(ProjectService projectService, ILoggerService logger)
        {
            _projectService = projectService;
            _logger = logger;
        }

        public SliceGridInfo BuildGridInfo(int width, int height, int sliceSize)
        {
            int cols = (int)Math.Ceiling(width / (double)sliceSize);
            int rows = (int)Math.Ceiling(height / (double)sliceSize);
            return new SliceGridInfo(width, height, sliceSize, cols, rows);
        }

        public async Task<List<string>> SliceAndSaveAsync(Image<Rgba32> source, int sliceSize, bool skipDuplicates)
        {
            var imageStoreFolder = _projectService.GetProjectPath("images/imageStore")
                ?? throw new InvalidOperationException("No active project.");
            Directory.CreateDirectory(imageStoreFolder);

            var hashIndex = skipDuplicates
                ? await LoadHashIndexAsync(imageStoreFolder)
                : new Dictionary<string, string>();

            var saved = new List<string>();
            int skipped = 0;
            int cols = (int)Math.Ceiling(source.Width / (double)sliceSize);
            int rows = (int)Math.Ceiling(source.Height / (double)sliceSize);

            for (int row = 0; row < rows; row++)
            {
                for (int col = 0; col < cols; col++)
                {
                    int x = col * sliceSize;
                    int y = row * sliceSize;
                    int w = Math.Min(sliceSize, source.Width - x);
                    int h = Math.Min(sliceSize, source.Height - y);

                    using var cell = source.Clone(ctx => ctx.Crop(new Rectangle(x, y, w, h)));
                    if (!HasOpaquePixels(cell))
                        continue;

                    if (skipDuplicates)
                    {
                        var hash = ComputeHash(cell);
                        if (hashIndex.ContainsKey(hash))
                        {
                            skipped++;
                            continue;
                        }

                        var newName = $"slice_{Guid.NewGuid():N}.png";
                        await cell.SaveAsPngAsync(Path.Combine(imageStoreFolder, newName));
                        hashIndex[hash] = newName;
                        saved.Add(newName);
                    }
                    else
                    {
                        var newName = $"slice_{Guid.NewGuid():N}.png";
                        await cell.SaveAsPngAsync(Path.Combine(imageStoreFolder, newName));
                        saved.Add(newName);
                    }
                }
            }

            if (skipDuplicates)
                await SaveHashIndexAsync(imageStoreFolder, hashIndex);

            _logger.LogInformation($"Image slicer produced {saved.Count} non-empty slice(s).");
            return saved;
        }

        private static bool HasOpaquePixels(Image<Rgba32> cell)
        {
            bool found = false;
            cell.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < accessor.Height && !found; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        if (row[x].A > 0) { found = true; break; }
                    }
                }
            });
            return found;
        }


        private static string ComputeHash(Image<Rgba32> image)
        {
            using var sha = SHA256.Create();
            using var cryptoStream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);

            // Width/height go into the hash so a reshuffled-but-same-bytes image can't collide.
            var dims = BitConverter.GetBytes(image.Width).Concat(BitConverter.GetBytes(image.Height)).ToArray();
            cryptoStream.Write(dims);

            image.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < accessor.Height; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(row);
                    cryptoStream.Write(bytes);
                }
            });

            cryptoStream.FlushFinalBlock();
            return Convert.ToHexString(sha.Hash!);
        }

        // hash -> filename, scoped to the imageStore folder
        private async Task<Dictionary<string, string>> LoadHashIndexAsync(string imageStoreFolder)
        {
            var indexPath = Path.Combine(imageStoreFolder, IndexFileName);
            var index = new Dictionary<string, string>();

            if (File.Exists(indexPath))
            {
                var json = await File.ReadAllTextAsync(indexPath);
                index = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
            }

            // Drop entries for files that no longer exist — if the user has moved a slice
            // out of imageStore/ into a character's folder, it's no longer "in the folder"
            // and shouldn't block a genuine re-slice of the same art later.
            var stale = index.Where(kv => !File.Exists(Path.Combine(imageStoreFolder, kv.Value))).Select(kv => kv.Key).ToList();
            foreach (var key in stale) index.Remove(key);

            // Hash any existing files the index doesn't know about yet (first run, or files
            // dropped into the folder by hand). One-time decode cost per file.
            var indexedFiles = index.Values.ToHashSet();
            foreach (var file in Directory.GetFiles(imageStoreFolder, "*.png"))
            {
                var name = Path.GetFileName(file);
                if (indexedFiles.Contains(name)) continue;

                using var existing = await SixLabors.ImageSharp.Image.LoadAsync<Rgba32>(file);
                index[ComputeHash(existing)] = name;
            }

            return index;
        }

        private async Task SaveHashIndexAsync(string imageStoreFolder, Dictionary<string, string> index)
        {
            var indexPath = Path.Combine(imageStoreFolder, IndexFileName);
            await File.WriteAllTextAsync(indexPath, JsonSerializer.Serialize(index));
        }
    }
}