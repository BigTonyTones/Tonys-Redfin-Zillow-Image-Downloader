using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using SkiaSharp;

namespace TonysImageDownloader;

/// <summary>Matches the property_details.json files the older Python version saved, so those libraries still open.</summary>
internal sealed record PropertyDetails(
    string address, string url, string price, string beds, string baths, string sqft, string description);

internal sealed record PropertyEntry(string Name, PropertyDetails? Details, string[] Images);

/// <summary>The folder of downloaded properties: one subfolder per address.</summary>
internal sealed class Library(string root)
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public string Root { get; } = Path.GetFullPath(root);

    public List<PropertyEntry> Load()
    {
        Directory.CreateDirectory(Root);
        return new DirectoryInfo(Root).EnumerateDirectories()
            .Select(d => new PropertyEntry(d.Name, ReadDetails(d.FullName), ImageNames(d.FullName)))
            .OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Resolves a property name to its folder, refusing anything that is not a direct child of the library.</summary>
    public string FolderFor(string name)
    {
        var full = Path.GetFullPath(Path.Combine(Root, name));
        if (!string.Equals(Path.GetDirectoryName(full), Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("That is not a folder in the library.");
        return full;
    }

    public void SaveDetails(string folder, PropertyDetails details) =>
        File.WriteAllText(Path.Combine(folder, "property_details.json"), JsonSerializer.Serialize(details, Indented));

    public void MoveToRecycleBin(string name) =>
        FileSystem.DeleteDirectory(FolderFor(name), UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);

    public int ExportCsv(string path)
    {
        var entries = Load();
        // The BOM makes Excel read the file as UTF-8.
        using var writer = new StreamWriter(path, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.WriteLine("Address / Folder Name,Price,Beds,Baths,Sq Ft,Images Downloaded,Listing URL,Description");
        foreach (var p in entries)
        {
            var d = p.Details;
            writer.WriteLine(string.Join(",", new[]
            {
                p.Name, d?.price ?? "—", d?.beds ?? "—", d?.baths ?? "—", d?.sqft ?? "—",
                p.Images.Length.ToString(), d?.url ?? "", d?.description ?? ""
            }.Select(CsvField)));
        }
        return entries.Count;
    }

    /// <summary>Converts every WEBP photo in the library.</summary>
    public (int Converted, int Skipped, int Failed) ConvertWebp(bool toPng, bool deleteOriginals, Action<int, int> progress)
    {
        var files = new DirectoryInfo(Root).EnumerateDirectories()
            .SelectMany(d => d.EnumerateFiles("*.webp")).Select(f => f.FullName).ToList();
        int converted = 0, skipped = 0, failed = 0, done = 0;

        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, file =>
        {
            var target = Path.ChangeExtension(file, toPng ? ".png" : ".jpg");
            try
            {
                if (File.Exists(target))
                {
                    Interlocked.Increment(ref skipped);
                }
                else
                {
                    ConvertOne(file, target, toPng);
                    if (deleteOriginals) File.Delete(file);
                    Interlocked.Increment(ref converted);
                }
            }
            catch (Exception)
            {
                Interlocked.Increment(ref failed);
            }
            progress(Interlocked.Increment(ref done), files.Count);
        });
        return (converted, skipped, failed);
    }

    private static void ConvertOne(string source, string target, bool toPng)
    {
        using var bitmap = SKBitmap.Decode(source) ?? throw new InvalidDataException("Not a readable image.");
        using var surface = SKSurface.Create(new SKImageInfo(bitmap.Width, bitmap.Height));
        surface.Canvas.Clear(toPng ? SKColors.Transparent : SKColors.White);
        using (var original = SKImage.FromBitmap(bitmap)) surface.Canvas.DrawImage(original, 0, 0, SKSamplingOptions.Default);
        using var image = surface.Snapshot();
        using var data = image.Encode(toPng ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 92);
        var temp = target + ".part";
        using (var stream = File.Create(temp)) data.SaveTo(stream);
        File.Move(temp, target);
    }

    private static string[] ImageNames(string folder) =>
        Directory.EnumerateFiles(folder)
            .Where(f => ImageExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Select(f => Path.GetFileName(f))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static PropertyDetails? ReadDetails(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize<PropertyDetails>(
                File.ReadAllText(Path.Combine(folder, "property_details.json")));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string CsvField(string value)
    {
        // Listing text comes from the web; a leading = + - @ would be run by Excel as a formula.
        if (value.Length > 0 && "=+-@".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
