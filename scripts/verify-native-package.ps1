[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,

    [Parameter(Mandatory = $true)]
    [string]$ZipPath,

    [Parameter(Mandatory = $true)]
    [string]$ShaFile
)

$ErrorActionPreference = "Stop"

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class NativeIconCheck {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint count, uint flags);
    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr icon);
}
"@

$Version = $Version.Trim().TrimStart('v')
if ($Version -notmatch '^(\d+\.\d+\.\d+)([-+][0-9A-Za-z.-]+)?$') {
    throw "Invalid version: $Version"
}
$baseVersion = $Matches[1]

$zipPath = (Resolve-Path -LiteralPath $ZipPath).Path
$shaFile = (Resolve-Path -LiteralPath $ShaFile).Path

$shaText = Get-Content -LiteralPath $shaFile -Raw
$shaMatch = [regex]::Match($shaText, '(?im)^([0-9a-f]{64})\s+\*?(.+?)\s*$')
if (-not $shaMatch.Success) {
    throw "SHA256SUMS file has no valid entry: $shaFile"
}

$expectedHash = $shaMatch.Groups[1].Value.ToLowerInvariant()
$listedName = $shaMatch.Groups[2].Value.Trim()
$zipName = [IO.Path]::GetFileName($zipPath)
if ($listedName -ne $zipName) {
    throw "SHA256SUMS names '$listedName' but archive is '$zipName'"
}

$actualHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualHash -ne $expectedHash) {
    throw "ZIP SHA256 mismatch: expected $expectedHash, actual $actualHash"
}

function Get-PeMachine([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        try {
            $stream.Position = 0x3C
            $peOffset = $reader.ReadInt32()
            if ($peOffset -lt 0 -or $peOffset -gt ($stream.Length - 6)) {
                throw "Invalid PE offset: $Path"
            }
            $stream.Position = $peOffset
            if ($reader.ReadUInt32() -ne 0x00004550) {
                throw "Invalid PE signature: $Path"
            }
            return [int]$reader.ReadUInt16()
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ("bili-native-verify-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    Expand-Archive -LiteralPath $zipPath -DestinationPath $tempRoot -Force

    $root = $tempRoot
    if (-not (Test-Path -LiteralPath (Join-Path $root 'BiliExtractor.Desktop.exe'))) {
        $directories = @(Get-ChildItem -LiteralPath $root -Directory)
        if ($directories.Count -eq 1) {
            $root = $directories[0].FullName
        }
    }

    $required = @(
        'BiliExtractor.Desktop.exe',
        'BiliExtractor.Desktop.dll',
        'BiliExtractor.Core.dll',
        'BiliExtractor.Desktop.runtimeconfig.json',
        'BiliExtractor.Desktop.deps.json',
        'hostfxr.dll',
        'hostpolicy.dll',
        'coreclr.dll',
        'clrjit.dll',
        'System.Private.CoreLib.dll',
        'Avalonia.dll',
        'Avalonia.Desktop.dll',
        'CommunityToolkit.Mvvm.dll',
        'SkiaSharp.dll',
        'QRCoder.dll',
        'tools\ffmpeg\win-x64\ffmpeg.exe',
        'updater\BiliExtractor.Updater.exe'
    )

    foreach ($relative in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $root $relative))) {
            throw "Package is missing required file: $relative"
        }
    }

    $exePath = Join-Path $root 'BiliExtractor.Desktop.exe'
    $ffmpegPath = Join-Path $root 'tools\ffmpeg\win-x64\ffmpeg.exe'
    $updaterPath = Join-Path $root 'updater\BiliExtractor.Updater.exe'

    if ((Get-PeMachine $exePath) -ne 0x8664) {
        throw "BiliExtractor.Desktop.exe is not an x64 PE image"
    }
    foreach ($size in @(16, 32, 256)) {
        $icons = New-Object IntPtr[] 1
        $ids = New-Object int[] 1
        $count = [NativeIconCheck]::PrivateExtractIcons($exePath, 0, $size, $size, $icons, $ids, 1, 0)
        if ($count -lt 1 -or $icons[0] -eq [IntPtr]::Zero) {
            throw "BiliExtractor.Desktop.exe is missing the ${size}px application icon"
        }
        [NativeIconCheck]::DestroyIcon($icons[0]) | Out-Null
    }
    if ((Get-PeMachine $ffmpegPath) -ne 0x8664) {
        throw "Bundled FFmpeg is not an x64 PE image"
    }
    if ((Get-PeMachine $updaterPath) -ne 0x8664) {
        throw "Updater is not an x64 PE image"
    }

    $ffmpegOutput = & $ffmpegPath -version 2>&1
    $ffmpegExitCode = $LASTEXITCODE
    $ffmpegLine = $ffmpegOutput | Select-Object -First 1
    if ($ffmpegExitCode -ne 0 -or $ffmpegLine -notmatch '^ffmpeg version ') {
        throw "Bundled FFmpeg cannot be executed"
    }

    $versionInfo = (Get-Item -LiteralPath $exePath).VersionInfo
    $fileVersion = [string]$versionInfo.FileVersion
    $productVersion = [string]$versionInfo.ProductVersion
    if (-not $fileVersion.StartsWith($baseVersion) -and -not $productVersion.StartsWith($baseVersion)) {
        throw "EXE version metadata does not match Tag version $baseVersion (file=$fileVersion product=$productVersion)"
    }

    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File)
    $directories = @(Get-ChildItem -LiteralPath $root -Recurse -Directory)

    $forbiddenFiles = @($files | Where-Object {
            $_.Extension -in @('.pdb', '.tmp', '.part', '.partial', '.asar') -or
            $_.Name -ieq 'node' -or
            $_.Name -ieq 'node.exe' -or
            $_.Name -ieq 'node.dll' -or
            $_.Name -ieq 'libnode.dll' -or
            $_.Name -ieq 'electron' -or
            $_.Name -like 'electron*.exe' -or
            $_.Name -like 'electron*.dll'
        })
    $forbiddenDirectories = @($directories | Where-Object { $_.Name -ieq 'node_modules' })

    if ($forbiddenFiles.Count -gt 0) {
        throw "Package contains forbidden files: $($forbiddenFiles.FullName -join ', ')"
    }
    if ($forbiddenDirectories.Count -gt 0) {
        throw "Package contains forbidden directories: $($forbiddenDirectories.FullName -join ', ')"
    }

    $managedDllCount = @($files | Where-Object { $_.Extension -eq '.dll' }).Count
    if ($managedDllCount -lt 40) {
        throw "Package dependency set looks incomplete: only $managedDllCount DLL files"
    }

    Write-Host "Native package verification passed."
    Write-Host "Version: $Version (base $baseVersion)"
    Write-Host "ZIP SHA256: $actualHash"
    Write-Host "Files: $($files.Count); DLLs: $managedDllCount"
    Write-Host "EXE version: file=$fileVersion product=$productVersion"
    Write-Host "FFmpeg: $ffmpegLine"
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}