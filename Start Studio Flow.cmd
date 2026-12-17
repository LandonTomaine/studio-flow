@echo off
setlocal DisableDelayedExpansion
title Studio Flow
set "sfBackground="
if "%~1"=="--background" set "sfBackground=--background"
cd /d "%~dp0" || goto incomplete
if not exist "StudioFlow.slnx" goto incomplete
if not exist "global.json" goto incomplete
if not exist ".agents\plugins\marketplace.json" goto incomplete
if not exist "plugins\studio-flow\.codex-plugin\plugin.json" goto incomplete
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "sfPin=11.0.101"
set "sfPrivate=%LOCALAPPDATA%\StudioFlowTools\%sfPin%"
for %%D in (dotnet.exe) do set "sfHost=%%~$PATH:D"
if not defined sfHost goto privateSdk
"%sfHost%" --version >nul 2>&1
if not errorlevel 1 goto open

:privateSdk
if not defined LOCALAPPDATA goto missing
if exist "%sfPrivate%\dotnet.exe" goto cached
if /i not "%PROCESSOR_ARCHITECTURE%"=="AMD64" goto missing
if not exist "%SystemRoot%\System32\curl.exe" goto missing
if not exist "%SystemRoot%\System32\tar.exe" goto missing
echo Studio Flow needs Microsoft .NET SDK %sfPin% to start from source.
echo Download a private copy from Microsoft? About 338 MB. Just for your account.
"%SystemRoot%\System32\choice.exe" /C YN /M "Download and verify it now"
if not "%errorlevel%"=="1" goto missing
echo Downloading .NET. Keep this window open.
rem SHA-512 from Microsoft's .NET 11 releases.json for the Windows x64 SDK ZIP.
rem Use Windows tar with a destination directory. PowerShell 5 ZipFile can fail at 260 characters.
set "sfHash=990af75124d50732a6a9455cef83ed6bdccb47e46a0aec558cddebcc7767efb7e2d84e1464dbf14f9343d00fbbee24ab43d3a82be0752e0736103a6be73d788f"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command ^
  "$ErrorActionPreference='Stop'; $folder=[IO.Directory]::CreateDirectory((Join-Path $env:LOCALAPPDATA 'StudioFlowTools'));" ^
  "$temp=Join-Path $folder.FullName ([IO.Path]::GetRandomFileName()); $zip=$temp+'.zip';" ^
  "if ((Test-Path -LiteralPath $temp) -or (Test-Path -LiteralPath $zip)) {exit 1};" ^
  "try { & ($env:SystemRoot+'\System32\curl.exe') --disable --fail --silent --show-error --proto '=https' --output $zip ('https://builds.dotnet.microsoft.com/dotnet/Sdk/'+$env:sfPin+'/dotnet-sdk-'+$env:sfPin+'-win-x64.zip');" ^
  "if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $zip -Algorithm SHA512).Hash -ne $env:sfHash) {throw 'Download or integrity check failed.'};" ^
  "Write-Host 'Verified. Preparing the private SDK...'; [void][IO.Directory]::CreateDirectory($temp);" ^
  "& ($env:SystemRoot+'\System32\tar.exe') -xf $zip -C $temp;" ^
  "if ($LASTEXITCODE -ne 0 -or -not [IO.File]::Exists((Join-Path $temp 'dotnet.exe'))) {throw 'Extraction failed.'};" ^
  "[IO.Directory]::Move($temp,(Join-Path $folder.FullName $env:sfPin))" ^
  "} catch {Write-Host 'The download, safety check or extraction failed. Check your connection and free space.'; exit 1}" ^
  "finally {if (Test-Path -LiteralPath $zip) {Remove-Item -LiteralPath $zip};" ^
  "if ([IO.Directory]::Exists($temp) -and [IO.Path]::GetDirectoryName($temp) -eq $folder.FullName) {Remove-Item -LiteralPath $temp -Recurse -Force}}"
if errorlevel 1 goto missing

:cached
set "sfHost=%sfPrivate%\dotnet.exe"
set "DOTNET_ROOT=%sfPrivate%"
set "DOTNET_ROOT_X64=%sfPrivate%"
set "PATH=%sfPrivate%;%PATH%"
"%sfHost%" --version >nul 2>&1
if errorlevel 1 goto missing

:open
set "sfWeb=%~dp0src\StudioFlow.Web\bin\Release\net11.0\StudioFlow.Web.dll"
set "Logging__LogLevel__Default=Warning"
rem A running host locks its DLLs. Only a matching, ready instance can skip the build.
if not exist "%sfWeb%" goto build
"%sfHost%" "%sfWeb%" --reopen-source %sfBackground%
if "%errorlevel%"=="3" goto build
exit /b %errorlevel%

:build
echo Opening Studio Flow. The first start needs internet and can take a minute.
"%sfHost%" build StudioFlow.slnx -c Release -p:RestoreLockedMode=true -warnaserror --disable-build-servers --nologo -v:q
if errorlevel 1 goto failed
"%sfHost%" "%sfWeb%" --from-source %sfBackground%
exit /b %errorlevel%

:incomplete
echo Extract the complete Studio Flow folder before opening Start Studio Flow.cmd.
goto stop
:missing
echo Get Microsoft .NET SDK %sfPin% from https://dotnet.microsoft.com/download/dotnet/11.0
echo Then reopen Start Studio Flow.cmd.
goto stop
:failed
echo Studio Flow could not build. Check your internet connection and folder permissions.
echo If you updated the files, close the old Studio Flow window before trying again.
:stop
if not defined sfBackground pause
exit /b 2
