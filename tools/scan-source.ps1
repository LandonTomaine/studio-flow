# Run before restoring dependencies in a clean, extracted Windows x64 source tree.
# The pinned scanner runs locally and never validates matches over the network.
$ErrorActionPreference = 'Stop'
$source = Split-Path -Parent $PSScriptRoot
$version = '8.30.1'
$zipHash = 'd29144deff3a68aa93ced33dddf84b7fdc26070add4aa0f4513094c8332afc4e'
$scratch = New-TemporaryFile
$scanner = "$($scratch.FullName).exe"
$extracted = $false

# Only visually reviewed fictional screenshots are excluded from UTF-8 decoding.
$reviewedScreenshots = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'reviewed-screenshots.json') -Raw | ConvertFrom-Json -AsHashtable

# Directory scanners can omit lockfiles by name. Supply the same source as
# strict UTF-8 text too, before dependencies or build output are present.
function Get-SourceText([string]$Folder) {
    foreach ($item in Get-ChildItem -LiteralPath $Folder -Force) {
        if ($Folder -eq $source -and $item.Name -eq '.git') { continue }
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Remove links before scanning $($item.FullName)."
        }
        if ($item.PSIsContainer) {
            if ($item.Name -in '.git', 'node_modules', 'bin', 'obj', 'TestResults') {
                throw "Use a fresh source extraction without $($item.FullName)."
            }
            Get-SourceText $item.FullName
        }
        else {
            $relative = [IO.Path]::GetRelativePath($source, $item.FullName).Replace('\', '/')
            if ($reviewedScreenshots.ContainsKey($relative)) {
                if ((Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $reviewedScreenshots[$relative]) {
                    throw "Review the screenshot contents and update its checked hash: $relative"
                }
                continue
            }
            [IO.File]::ReadAllText($item.FullName, [Text.UTF8Encoding]::new($false, $true))
        }
    }
}

try {
    $uri = "https://github.com/gitleaks/gitleaks/releases/download/v$version/gitleaks_$($version)_windows_x64.zip"
    Invoke-WebRequest -Uri $uri -OutFile $scratch.FullName
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $scratch.FullName).Hash -ne $zipHash) {
        throw 'Gitleaks SHA-256 mismatch. Check the upstream release before running any scanner.'
    }

    $zip = [IO.Compression.ZipFile]::OpenRead($scratch.FullName)
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('gitleaks.exe'), $scanner, $false)
        $extracted = $true
    }
    finally {
        $zip.Dispose()
    }

    $text = Get-SourceText $source
    & $scanner dir $source --redact --ignore-gitleaks-allow --no-banner --no-color
    if ($LASTEXITCODE -ne 0) { throw 'Directory scan failed. Inspect affected files privately. See SECURITY.md.' }
    $text | & $scanner stdin --redact --ignore-gitleaks-allow --no-banner --no-color
    if ($LASTEXITCODE -ne 0) { throw 'Secret scan failed. Inspect affected files privately. See SECURITY.md.' }
}
finally {
    Remove-Item -LiteralPath $scratch.FullName -Force
    if ($extracted) { Remove-Item -LiteralPath $scanner -Force }
}
