@echo off
rem Builds the Hearth Windows client with the .NET 2.0 compiler that ships with
rem Windows, so the output runs on the oldest runtime we target (C# 2.0 language).
rem Output: %OUTDIR%\hearth.exe and %OUTDIR%\hearth.exe.config, the whole distribution.
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework\v2.0.50727\csc.exe
if not exist "%CSC%" (
  echo .NET 2.0 compiler not found at %CSC%
  exit /b 1
)
cd /d "%~dp0"
if not defined OUTDIR set OUTDIR=dist
if not defined VERSIONFILE set VERSIONFILE=assets\version.txt
if not exist %OUTDIR% mkdir %OUTDIR%
set ICON=
set RES=
if exist assets\hearth.ico set ICON=/win32icon:assets\hearth.ico
if exist assets\hearth.ico set RES=/resource:assets\hearth.ico,Hearth.hearth.ico
rem The real Luna bitmaps (private Microsoft assets, never published): python tools\pack-luna.py makes assets\luna.pak from the extracted tools\luna\out folder.
set LUNA=
if exist assets\luna.pak set LUNA=/resource:assets\luna.pak,Hearth.luna.pak
if not exist assets\luna.pak echo note: assets\luna.pak missing, building with the hand-drawn Luna look
rem Pictures and the nudge sound taken from Windows Live Messenger (not ours to hand out): each is used when present. Without them the
rem client draws a plain picture frame and default picture and synthesises the nudge.
set EXTRA=
if exist assets\pp.png set EXTRA=%EXTRA% /resource:assets\pp.png,Hearth.pp.png
if exist assets\border-wlm.png set EXTRA=%EXTRA% /resource:assets\border-wlm.png,Hearth.border-wlm.png
if exist assets\border-wlm@2x.png set EXTRA=%EXTRA% /resource:assets\border-wlm@2x.png,Hearth.border-wlm@2x.png
if exist assets\nudge.wav set EXTRA=%EXTRA% /resource:assets\nudge.wav,Hearth.nudge.wav
"%CSC%" /nologo /unsafe /target:winexe /out:%OUTDIR%\hearth.exe %ICON% /debug- /optimize+ ^
  /r:System.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll ^
  %RES% %EXTRA% %LUNA% /resource:%VERSIONFILE%,Hearth.version.txt ^
  /recurse:*.cs
if errorlevel 1 exit /b %ERRORLEVEL%
rem updater.exe: swaps a downloaded, verified update into place after hearth.exe exits (the source is .cs.txt so the main build does not pick it up)
"%CSC%" /nologo /target:winexe /out:%OUTDIR%\updater.exe /debug- /optimize+ /r:System.dll tools\updater\Updater.cs.txt
if errorlevel 1 exit /b %ERRORLEVEL%
copy /y app.config %OUTDIR%\hearth.exe.config >nul
if exist assets\emoji (
  if not exist %OUTDIR%\emoji mkdir %OUTDIR%\emoji
  xcopy /y /q /d assets\emoji\* %OUTDIR%\emoji\ >nul
)
rem The optional call component (LiveKit's native SDK, Windows 10 x64): %OUTDIR%\call\livekit_ffi.dll
if exist vendor\livekit-ffi\livekit_ffi.dll (
  if not exist %OUTDIR%\call mkdir %OUTDIR%\call
  xcopy /y /q /d vendor\livekit-ffi\* %OUTDIR%\call\ >nul
)
echo built %OUTDIR%\hearth.exe
exit /b 0
