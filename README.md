# Tonys Redfin Zillow Image Downloader

An app for Windows and Mac that saves the full-size photos from Redfin and Zillow listings. Both sites open right inside the app, and there is nothing else to install.

**Version 3.0 is completely rebuilt from scratch.** The old Python version is gone. It's now a real Windows and Mac app with its own built-in browser and a new design.

![The app showing a downloaded property](assets/windows-app.png)

### Download:
Get the latest version from the [Releases page](https://github.com/BigTonyTones/Tonys-Redfin-Zillow-Image-Downloader/releases/latest).

- **Windows**: Download the `.exe` file and double-click it. If Windows says it protected your PC, click **More info**, then **Run anyway**.
- **Mac**: Download the Mac `.zip` file, double-click it to unpack the app, then open the app. The first time, macOS will say it can't check the app. Click **Done**, go to **System Settings > Privacy & Security**, and click **Open Anyway**.

### Key Features:
- **Built-in browser**: Look through Redfin and Zillow in the app and download a home's photos with one click.
- **Fast**: Downloads up to 10 photos at a time.
- **Listing details**: Saves the price, beds, baths, square feet and description with the photos.
- **Library**: Search, filter and sort your properties, and flip through the photos full screen.
- **Export and convert**: Export your list for Excel, or convert all WEBP photos to JPG or PNG.

### How to use it:
1.  **Open** `Tonys Image Downloader 3.0.exe` on Windows, or `Tonys Image Downloader.app` on a Mac.
2.  **Paste** a Redfin or Zillow link and press **Download photos**. Or click **Browse listings**, open a home and press **Download these photos**.
3.  **Browse** your properties on the left. Photos are kept in a `House_Images` folder, next to the exe on Windows and in Pictures on a Mac; **Change folder** moves to a different one.

If a site asks you to confirm you're human, do that in the built-in browser and the download carries on.

### Building it yourself:
**Windows**: Install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then run `windows-app\Build-Exe.bat`. The exe lands in this folder.

**Mac**: Install Xcode, then run `mac-app/build-app.sh` in Terminal. The app lands in this folder.

### Requirements:
**Windows**: 64-bit Windows 10 or 11. The app uses Microsoft's WebView2, which Windows 11 already has; if it's missing, the app links you to it.

**Mac**: macOS 13 or later, on Apple silicon or Intel.

---
*Created by Tony*
