using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TonysImageDownloader;

/// <summary>
/// The window holds two embedded browsers: one draws the app's own interface (the files in ui/),
/// the other sits on top of it and shows the real Redfin or Zillow site.
/// </summary>
internal sealed class MainForm : Form
{
    private const string AppHost = "https://app.example/";
    private const string PhotoHost = "photos.example";
    private const string Repo = "BigTonyTones/Tonys-Redfin-Zillow-Image-Downloader";
    private static readonly TimeSpan HelpAfter = TimeSpan.FromSeconds(12);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _dataFolder;
    private readonly string _settingsFile;
    private readonly WebView2 _ui = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x2b, 0x2d, 0x31) };
    private readonly WebView2 _browser = new() { Visible = false };
    private Library _library;
    private CancellationTokenSource? _job;
    private Uri? _lastFullPage; // the address whose HTML the browser really loaded, not one the site swapped in by script
    private bool _pageLoading;

    public MainForm(string dataFolder, string? libraryFolder)
    {
        _dataFolder = dataFolder;
        _settingsFile = Path.Combine(dataFolder, "settings.json");
        _library = new Library(libraryFolder ?? SavedLibraryFolder() ?? DefaultLibraryFolder());

        Text = "Tonys Image Downloader " + ShownVersion;
        Icon = new Icon(Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico")!); // every size, so Windows can pick
        BackColor = Color.FromArgb(0x2b, 0x2d, 0x31);
        ClientSize = new Size(1400, 900);
        MinimumSize = new Size(1000, 640);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        Controls.Add(_browser);
        Controls.Add(_ui);
        Load += async (_, _) => await Guard(StartAsync);
        FormClosing += (_, _) => _job?.Cancel();
    }

    /// <summary>The version as people see it: 3.0, or 3.0.1 for a small fix.</summary>
    private static string ShownVersion => Version.EndsWith(".0") ? Version[..^2] : Version;

    private static string Version => Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);

    // ---- Start-up -------------------------------------------------------------------------

    private async Task StartAsync()
    {
        Directory.CreateDirectory(_library.Root);
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_dataFolder, "Browser"));
        await _ui.EnsureCoreWebView2Async(environment);
        await _browser.EnsureCoreWebView2Async(environment);

        var ui = _ui.CoreWebView2;
        ui.Settings.AreDefaultContextMenusEnabled = true;
        ui.Settings.IsZoomControlEnabled = false;
        ui.Settings.IsStatusBarEnabled = false;
        ui.Settings.AreBrowserAcceleratorKeysEnabled = false;
        ui.AddWebResourceRequestedFilter(AppHost + "*", CoreWebView2WebResourceContext.All);
        ui.WebResourceRequested += ServeUiFile;
        ui.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(AppHost, StringComparison.Ordinal);
        ui.NewWindowRequested += (_, e) => e.Handled = true;
        ui.WebMessageReceived += OnUiMessage;
        MapPhotos();

        var site = _browser.CoreWebView2;
        site.Settings.IsWebMessageEnabled = false; // web pages get no line into the app
        site.Settings.AreHostObjectsAllowed = false;
        site.NewWindowRequested += (_, e) => { e.Handled = true; Browse(e.Uri); };
        site.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) && e.Uri != "about:blank") e.Cancel = true;
            else _pageLoading = true;
            SendBrowserState();
        };
        site.DOMContentLoaded += (_, _) => _lastFullPage = _browser.Source;
        site.NavigationCompleted += (_, _) => { _pageLoading = false; SendBrowserState(); };
        site.SourceChanged += (_, _) => SendBrowserState();
        site.HistoryChanged += (_, _) => SendBrowserState();
        site.DocumentTitleChanged += (_, _) => SendBrowserState();

        ui.Navigate(AppHost + "index.html");
    }

    private void MapPhotos() => _ui.CoreWebView2.SetVirtualHostNameToFolderMapping(
        PhotoHost, _library.Root, CoreWebView2HostResourceAccessKind.DenyCors);

    private void ServeUiFile(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui/" + name);
        var type = Path.GetExtension(name) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            _ => "application/octet-stream"
        };
        e.Response = stream is null
            ? _ui.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
            : _ui.CoreWebView2.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: " + type);
    }

    // ---- Messages between the interface and this class ---------------------------------------

    private void Send(object message)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { try { BeginInvoke(() => Send(message)); } catch (InvalidOperationException) { } return; }
        _ui.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
    }

    private void Status(string state, string text, int done = 0, int total = 0) =>
        Send(new { type = "status", state, text, done, total });

    private void Toast(string kind, string text) => Send(new { type = "toast", kind, text });

    private async void OnUiMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        var m = message.RootElement.Clone();
        await Guard(() => HandleAsync(m));
    }

    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            if (_ui.CoreWebView2 is null)
            {
                MessageBox.Show(this, ex.Message, "Could not start", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
            else Toast("error", ex.Message);
        }
    }

    private async Task HandleAsync(JsonElement m)
    {
        string Str(string key) => m.GetProperty(key).GetString() ?? "";

        switch (Str("type"))
        {
            case "ready":
                Send(new { type = "init", version = ShownVersion, photoHost = $"https://{PhotoHost}/" });
                SendLibrary();
                await CheckForUpdatesAsync(quiet: true);
                break;
            case "refresh": SendLibrary(); break;
            case "browserBounds": PlaceBrowser(m); break;
            case "browse": Browse(Str("url")); break;
            case "back": _browser.CoreWebView2.GoBack(); break;
            case "forward": _browser.CoreWebView2.GoForward(); break;
            case "reload": _browser.CoreWebView2.Reload(); break;
            case "download": await DownloadAsync(Str("url")); break;
            case "downloadCurrent": await DownloadAsync(_browser.Source?.ToString() ?? ""); break;
            case "stop": _job?.Cancel(); break;
            case "openFolder": Shell.Open(_library.FolderFor(Str("name"))); break;
            case "delete":
                var name = Str("name");
                _library.MoveToRecycleBin(name);
                SendLibrary();
                Toast("ok", $"Moved {name} to the Recycle Bin.");
                break;
            case "changeLibrary": ChangeLibrary(); break;
            case "exportCsv": ExportCsv(); break;
            case "convert": await ConvertAsync(Str("format") == "png", m.GetProperty("deleteOriginals").GetBoolean()); break;
            case "checkUpdates": await CheckForUpdatesAsync(quiet: false); break;
            case "openReleases": Shell.Open($"https://github.com/{Repo}/releases/latest"); break;
            case "openGitHub": Shell.Open($"https://github.com/{Repo}"); break;
        }
    }

    // ---- The embedded listing browser ----------------------------------------------------------

    private void PlaceBrowser(JsonElement m)
    {
        var visible = m.GetProperty("visible").GetBoolean();
        if (visible)
        {
            var scale = m.GetProperty("scale").GetDouble();
            int Px(string key) => (int)Math.Round(m.GetProperty(key).GetDouble() * scale);
            _browser.Bounds = new Rectangle(Px("x"), Px("y"), Px("width"), Px("height"));
            _browser.BringToFront();
        }
        _browser.Visible = visible;
    }

    private void Browse(string address)
    {
        address = address.Trim();
        if (address.Length == 0) return;
        if (!address.Contains("://")) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new InvalidOperationException("That is not a web address.");
        _browser.CoreWebView2.Navigate(uri.ToString());
    }

    private void SendBrowserState()
    {
        var core = _browser.CoreWebView2;
        Send(new
        {
            type = "browser",
            url = core.Source,
            loading = _pageLoading,
            canGoBack = core.CanGoBack,
            canGoForward = core.CanGoForward,
            isListing = ListingParser.ListingId(_browser.Source) is not null
        });
    }

    // ---- Downloading ---------------------------------------------------------------------------

    private async Task DownloadAsync(string address)
    {
        address = address.Trim();
        if (!address.Contains("://")) address = "https://" + address;
        Uri.TryCreate(address, UriKind.Absolute, out var uri);
        if (!ListingParser.IsSupportedSite(uri))
            throw new InvalidOperationException("Paste a Redfin or Zillow link.");
        var id = ListingParser.ListingId(uri)
            ?? throw new InvalidOperationException("Open a single home first. That link is not one listing's page.");

        await RunJobAsync(async stop =>
        {
            Send(new { type = "showBrowser" });
            if (_lastFullPage is null || ListingParser.ListingId(_lastFullPage) != id || _lastFullPage.Host != uri!.Host)
            {
                // Also taken when the site swapped listings by script: a fresh load gives a page holding only this home.
                _lastFullPage = null;
                _browser.CoreWebView2.Navigate(uri!.ToString());
            }
            Status("busy", "Opening the listing…");
            await SaveListingAsync(await WaitForListingAsync(id, stop), stop);
        });
    }

    /// <summary>
    /// Waits until the browser shows the listing with its photos. If the site asks the person to prove
    /// they are human, this keeps waiting while they do that themselves in the browser.
    /// </summary>
    private async Task<Listing> WaitForListingAsync(string id, CancellationToken stop)
    {
        var started = DateTime.UtcNow;
        var lastCount = 0;
        while (true)
        {
            await Task.Delay(1000, stop);
            if (_lastFullPage is not null && ListingParser.ListingId(_browser.Source) == id)
            {
                var url = new Uri(_browser.Source.GetLeftPart(UriPartial.Path));
                var script = await _browser.CoreWebView2.ExecuteScriptAsync("document.documentElement.outerHTML");
                var html = JsonSerializer.Deserialize<string>(script) ?? "";
                var listing = await Task.Run(() => ListingParser.Parse(html, url), stop);
                // Two equal counts in a row mean the page has finished filling in.
                if (listing.Photos.Count > 0 && listing.Photos.Count == lastCount) return listing;
                lastCount = listing.Photos.Count;
            }
            if (DateTime.UtcNow - started > HelpAfter)
                Status("attention", "Waiting for the listing. If the site is asking you to confirm you're human, " +
                                    "do that in the browser and the download will carry on by itself.");
        }
    }

    private async Task SaveListingAsync(Listing listing, CancellationToken stop)
    {
        var (details, photos) = (listing.Details, listing.Photos);
        if (photos.Count == 0) throw new InvalidOperationException("No listing photos were found on that page.");
        if (details.address.Length == 0) throw new InvalidOperationException("The page does not show an address, so nothing was saved.");

        var folder = _library.FolderFor(details.address);
        Directory.CreateDirectory(folder);
        _library.SaveDetails(folder, details);

        int saved;
        try
        {
            saved = await PhotoDownloader.SaveAsync(photos, folder,
                done => Status("busy", $"Downloading photo {done} of {photos.Count}", done, photos.Count), stop);
        }
        finally
        {
            SendLibrary(details.address);
        }

        if (saved == 0) throw new InvalidOperationException("The photos could not be downloaded. Check your connection and try again.");
        var missed = photos.Count - saved;
        Status("done", missed == 0 ? $"Saved {saved} photos" : $"Saved {saved} of {photos.Count} photos");
        Toast(missed == 0 ? "ok" : "error", missed == 0
            ? $"Saved {saved} photos of {details.address}."
            : $"{missed} photos of {details.address} did not download. Download it again to retry them.");
        Send(new { type = "showProperty", name = details.address });
    }

    /// <summary>Runs one download or conversion at a time, with Stop wired up.</summary>
    private async Task RunJobAsync(Func<CancellationToken, Task> work)
    {
        if (_job is not null) throw new InvalidOperationException("Something is already running. Stop it first.");
        using var job = _job = new CancellationTokenSource();
        try
        {
            await work(job.Token);
        }
        catch (OperationCanceledException)
        {
            Status("idle", "Stopped");
        }
        catch
        {
            Status("idle", "Ready");
            throw;
        }
        finally
        {
            _job = null;
        }
    }

    // ---- Library -------------------------------------------------------------------------------

    private void SendLibrary(string? select = null) =>
        Send(new { type = "library", root = _library.Root, properties = _library.Load(), select });

    private string? SavedLibraryFolder()
    {
        try
        {
            using var settings = JsonDocument.Parse(File.ReadAllText(_settingsFile));
            var folder = settings.RootElement.GetProperty("library").GetString();
            return Directory.Exists(folder) ? folder : null;
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>House_Images next to the exe, or in Pictures if that place is read-only.</summary>
    private static string DefaultLibraryFolder()
    {
        var beside = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!, "House_Images");
        try
        {
            Directory.CreateDirectory(beside);
            return beside;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "House_Images");
        }
    }

    private void ChangeLibrary()
    {
        if (_job is not null) throw new InvalidOperationException("Wait for the current job to finish first.");
        using var dialog = new FolderBrowserDialog { Description = "Choose where house photos are kept", UseDescriptionForTitle = true, InitialDirectory = _library.Root };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _library = new Library(dialog.SelectedPath);
        File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new { library = _library.Root }));
        _ui.CoreWebView2.ClearVirtualHostNameToFolderMapping(PhotoHost);
        MapPhotos();
        SendLibrary();
    }

    private void ExportCsv()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export for Excel", Filter = "CSV for Excel (*.csv)|*.csv", FileName = "House_Properties_Export.csv"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Toast("ok", $"Exported {_library.ExportCsv(dialog.FileName)} properties to {dialog.FileName}.");
    }

    private Task ConvertAsync(bool toPng, bool deleteOriginals) => RunJobAsync(async _ =>
    {
        Status("busy", "Converting photos…");
        var (converted, skipped, failed) = await Task.Run(() => _library.ConvertWebp(toPng, deleteOriginals,
            (done, total) => Status("busy", $"Converting photo {done} of {total}", done, total)));
        SendLibrary();
        Status("done", $"Converted {converted} photos");
        var text = converted + skipped + failed == 0 ? "There are no WEBP photos to convert." : $"Converted {converted} photos.";
        if (skipped > 0) text += $" Skipped {skipped} that were already converted.";
        if (failed > 0) text += $" {failed} could not be read and were left alone.";
        Toast(failed > 0 ? "error" : "ok", text);
    });

    // ---- Updates -------------------------------------------------------------------------------

    private async Task CheckForUpdatesAsync(bool quiet)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TonysImageDownloader/" + Version);
            using var release = JsonDocument.Parse(
                await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
            var tag = release.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v', 'V');
            if (System.Version.TryParse(tag, out var latest) && latest > System.Version.Parse(Version))
                Send(new { type = "update", version = tag });
            else if (!quiet)
                Toast("ok", $"You have the latest version ({ShownVersion}).");
        }
        catch (Exception) when (quiet) { }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            throw new InvalidOperationException("Could not reach GitHub to check for updates.");
        }
    }
}
