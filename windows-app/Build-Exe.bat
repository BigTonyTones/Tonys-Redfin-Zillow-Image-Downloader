@echo off
REM Builds the "Tonys Image Downloader" exe into the main project folder.
REM Needs the .NET 10 SDK: https://dotnet.microsoft.com/download
cd /d "%~dp0"
if exist publish rmdir /s /q publish
dotnet publish -c Release -o publish
if errorlevel 1 exit /b 1
copy /y "publish\Tonys Image Downloader*.exe" "..\" >nul
if errorlevel 1 (
    echo Could not replace the exe. Close the app and run this again.
    exit /b 1
)
echo Done. The exe is in the main project folder.
