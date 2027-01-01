using Microsoft.Web.WebView2.Core;

namespace TonysImageDownloader;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        try
        {
            CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var answer = MessageBox.Show(
                "This app needs the Microsoft Edge WebView2 Runtime, which is not installed on this PC.\n\n" +
                "Open Microsoft's download page now?",
                "WebView2 is missing", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer == DialogResult.Yes)
                Shell.Open("https://developer.microsoft.com/microsoft-edge/webview2/");
            return;
        }

        // --data and --library let a second copy run without touching the normal settings.
        string? Option(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        var dataFolder = Option("--data") ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TonysImageDownloader");
        Directory.CreateDirectory(dataFolder);

        Application.Run(new MainForm(dataFolder, Option("--library")));
    }
}

internal static class Shell
{
    public static void Open(string target) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
}
