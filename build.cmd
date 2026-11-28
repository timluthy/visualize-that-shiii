@echo off
setlocal EnableDelayedExpansion
cd /d "%~dp0"
title Spotify Visualizer - Build

set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" set "FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%FW%\csc.exe" (
    echo C# compiler not found. .NET Framework 4.x is required.
    pause
    exit /b 1
)
set "WM=%WINDIR%\System32\WinMetadata"
if not exist "%WM%\Windows.Media.winmd" set "WM=%WINDIR%\Sysnative\WinMetadata"

set "REFS=/r:System.dll /r:System.Core.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll"
set "REFS=!REFS! /r:"%FW%\WPF\PresentationFramework.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\WindowsBase.dll""
set "REFS=!REFS! /r:"%WM%\Windows.Foundation.winmd" /r:"%WM%\Windows.Media.winmd" /r:"%WM%\Windows.Storage.winmd""
for %%F in (System.Runtime.dll System.Runtime.InteropServices.WindowsRuntime.dll System.Threading.Tasks.dll System.IO.dll System.ObjectModel.dll) do (
    if exist "%FW%\%%F" set "REFS=!REFS! /r:"%FW%\%%F""
)

echo Building SpotifyVisualizer.exe ...
"%FW%\csc.exe" /nologo /nowarn:618,219,169,414 /target:winexe /optimize+ /platform:anycpu /win32icon:icon.ico /out:SpotifyVisualizer.exe !REFS! SpotifyVisualizer.cs
if errorlevel 1 (
    echo.
    echo Build failed. Please send a screenshot of the errors above.
    pause
    exit /b 1
)
echo.
echo Done: %~dp0SpotifyVisualizer.exe
echo You can copy SpotifyVisualizer.exe to any Windows 10 (2004+) / 11 PC.
start "" "%~dp0SpotifyVisualizer.exe"
timeout /t 3 >nul
