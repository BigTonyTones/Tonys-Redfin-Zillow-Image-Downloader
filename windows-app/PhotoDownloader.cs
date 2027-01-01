using System.Text.RegularExpressions;

namespace TonysImageDownloader;

internal static class PhotoDownloader
{
    private const int Parallel = 10;
    private const int SmallestRealPhoto = 1000;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static PhotoDownloader() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("TonysImageDownloader/3.0");

    /// <summary>Saves the photos as 001_name.webp and so on. Returns how many are in the folder afterwards.</summary>
    public static async Task<int> SaveAsync(IReadOnlyList<Photo> photos, string folder, Action<int> progress, CancellationToken stop)
    {
        // Photos from an earlier download count as done, even if they were converted since.
        var existing = Directory.EnumerateFiles(folder)
            .Select(f => Regex.Replace(Path.GetFileNameWithoutExtension(f), @"^\d+_", ""))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int saved = 0, finished = 0;
        try
        {
            await System.Threading.Tasks.Parallel.ForEachAsync(
                photos.Select((photo, i) => (photo, number: i + 1)),
                new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = stop },
                async (item, token) =>
                {
                    if (existing.Contains(item.photo.Name) || await SaveOneAsync(item.photo, item.number, folder, token))
                        Interlocked.Increment(ref saved);
                    progress(Interlocked.Increment(ref finished));
                });
        }
        finally
        {
            // Stopping can leave half-written files behind.
            foreach (var part in Directory.EnumerateFiles(folder, "*.part")) File.Delete(part);
        }
        return saved;
    }

    private static async Task<bool> SaveOneAsync(Photo photo, int number, string folder, CancellationToken stop)
    {
        foreach (var url in photo.Urls)
        {
            try
            {
                using var response = await Http.GetAsync(url, stop);
                if (!response.IsSuccessStatusCode) continue;
                if (response.Content.Headers.ContentType?.MediaType?.StartsWith("image/") == false) continue;
                var bytes = await response.Content.ReadAsByteArrayAsync(stop);
                if (bytes.Length <= SmallestRealPhoto) continue;

                var path = Path.Combine(folder, $"{number:000}_{photo.Name}{Path.GetExtension(url)}");
                await File.WriteAllBytesAsync(path + ".part", bytes, stop);
                File.Move(path + ".part", path, overwrite: true);
                return true;
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { } // this one timed out
        }
        return false;
    }
}
