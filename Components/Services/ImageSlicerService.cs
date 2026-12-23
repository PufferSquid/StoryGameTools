using SkiaSharp;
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

        public async Task<List<string>> SliceAndSaveAsync(SKBitmap source, int sliceSize, bool skipDuplicates)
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

                    var cell = new SKBitmap(w, h);
                    using (var canvas = new SKCanvas(cell))
                    {
                        canvas.DrawBitmap(source,
                            new SKRectI(x, y, x + w, y + h),
                            new SKRect(0, 0, w, h));
                    }

                    if (!HasOpaquePixels(cell))
                    {
                        cell.Dispose();
                        continue;
                    }

                    if (skipDuplicates)
                    {
                        var hash = ComputeHash(cell);
                        if (hashIndex.ContainsKey(hash))
                        {
                            skipped++;
                            cell.Dispose();
                            continue;
                        }

                        var newName = $"slice_{Guid.NewGuid():N}.png";
                        await SavePngAsync(cell, Path.Combine(imageStoreFolder, newName));
                        hashIndex[hash] = newName;
                        saved.Add(newName);
                    }
                    else
                    {
                        var newName = $"slice_{Guid.NewGuid():N}.png";
                        await SavePngAsync(cell, Path.Combine(imageStoreFolder, newName));
                        saved.Add(newName);
                    }
                    cell.Dispose();
                }
            }

            if (skipDuplicates)
                await SaveHashIndexAsync(imageStoreFolder, hashIndex);

            _logger.LogInformation($"Image slicer produced {saved.Count} non-empty slice(s).");
            return saved;
        }

        private static bool HasOpaquePixels(SKBitmap cell)
        {
            for (int y = 0; y < cell.Height; y++)
            {
                for (int x = 0; x < cell.Width; x++)
                {
                    if (cell.GetPixel(x, y).Alpha > 0)
                        return true;
                }
            }
            return false;
        }


        private static string ComputeHash(SKBitmap image)
        {
            using var sha = SHA256.Create();
            using var cryptoStream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);

            // Width/height go into the hash so a reshuffled-but-same-bytes image can't collide.
            var dims = BitConverter.GetBytes(image.Width).Concat(BitConverter.GetBytes(image.Height)).ToArray();
            cryptoStream.Write(dims);

            var pixels = new byte[4];
            for (int y = 0; y < image.Height; y++)
            {
                for (int x = 0; x < image.Width; x++)
                {
                    var color = image.GetPixel(x, y);
                    pixels[0] = color.Red;
                    pixels[1] = color.Green;
                    pixels[2] = color.Blue;
                    pixels[3] = color.Alpha;
                    cryptoStream.Write(pixels);
                }
            }

            cryptoStream.FlushFinalBlock();
            return Convert.ToHexString(sha.Hash!);
        }

        private static async Task SavePngAsync(SKBitmap image, string path)
        {
            using var encoded = SKImage.FromBitmap(image).Encode(SKEncodedImageFormat.Png, 100);
            await using var stream = File.Create(path);
            encoded.SaveTo(stream);
            await stream.FlushAsync();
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

                using var existing = SKBitmap.Decode(file);
                if (existing == null)
                    continue;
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