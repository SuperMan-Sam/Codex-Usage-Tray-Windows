[CmdletBinding()]
param([switch]$ValidateOnly, [switch]$NoLaunch, [switch]$Rollback)

$ErrorActionPreference = 'Stop'
$packageName = '15FA8D5C-9A8A-444E-823D-C71E45662FCD'
$stateDirectory = Join-Path $env:LOCALAPPDATA 'CodexUsageTray'
$rollbackFile = Join-Path $stateDirectory 'last-upgrade.json'

function Start-Tray {
    $registered = Get-AppxPackage -Name $packageName | Select-Object -First 1
    if ($null -eq $registered) { throw 'The registered application was not found.' }
    Start-Process "shell:AppsFolder\$($registered.PackageFamilyName)!App"
}

function Stop-InstalledTray {
    $installed = Get-AppxPackage -Name $packageName | Select-Object -First 1
    if ($null -eq $installed) { return }
    $executable = Join-Path $installed.InstallLocation 'CodexUsageTray.exe'
    $running = @(Get-Process -Name CodexUsageTray -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $executable })
    # Closing the main window normally hides it to the tray. End only this validated installation.
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}

function Assert-RegisteredBuild([string]$expectedLayout, [version]$expectedVersion) {
    $registered = Get-AppxPackage -Name $packageName | Select-Object -First 1
    if ($null -eq $registered -or [version]$registered.Version -ne $expectedVersion) { throw 'Registered version does not match the requested build.' }
    foreach ($file in @('CodexUsageTray.exe', 'CodexUsageTray.dll', 'CodexUsageTray.Core.dll', 'resources.pri')) {
        $expected = Get-FileHash -LiteralPath (Join-Path $expectedLayout $file) -Algorithm SHA256
        $actual = Get-FileHash -LiteralPath (Join-Path $registered.InstallLocation $file) -Algorithm SHA256
        if ($expected.Hash -ne $actual.Hash) { throw "Windows is still using another build of $file. Install a release with a newer package version." }
    }
}

if ($Rollback) {
    if ($ValidateOnly) { throw 'Choose either -Rollback or -ValidateOnly.' }
    if (-not (Test-Path -LiteralPath $rollbackFile -PathType Leaf)) { throw 'No previous installation was saved.' }
    $saved = Get-Content -LiteralPath $rollbackFile -Raw | ConvertFrom-Json
    $rollbackRoot = [IO.Path]::GetFullPath((Join-Path $stateDirectory 'Rollbacks')) + [IO.Path]::DirectorySeparatorChar
    $manifestPath = [IO.Path]::GetFullPath($saved.BackupManifest)
    if (-not $manifestPath.StartsWith($rollbackRoot, [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw 'The saved rollback layout is unavailable.'
    }
    Stop-InstalledTray
    Add-AppxPackage -Register $manifestPath -ForceApplicationShutdown -ForceUpdateFromAnyVersion
    Assert-RegisteredBuild (Split-Path -Parent $manifestPath) ([version]$saved.PreviousVersion)
    if (-not $NoLaunch) { Start-Tray }
    Write-Host 'Previous version restored. Settings and local history were retained.'
    return
}

# Complete all preflight checks before closing or changing the installed application.
$appDirectory = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'app'))
$manifestPath = Join-Path $appDirectory 'AppxManifest.xml'
$hashFile = Join-Path $PSScriptRoot 'checksums.json'
foreach ($required in @('AppxManifest.xml', 'CodexUsageTray.exe', 'CodexUsageTray.dll', 'CodexUsageTray.Core.dll', 'resources.pri', 'MainPage.xbf')) {
    if (-not (Test-Path -LiteralPath (Join-Path $appDirectory $required) -PathType Leaf)) { throw "Incomplete release: missing app\$required" }
}
if (-not (Test-Path -LiteralPath $hashFile -PathType Leaf)) { throw 'Release checksums.json is missing.' }
[xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw
if ($manifest.Package.Identity.Name -ne $packageName) { throw 'Unexpected application identity.' }
$targetVersion = [version]$manifest.Package.Identity.Version
$architecture = [string]$manifest.Package.Identity.ProcessorArchitecture
$hostArchitecture = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
if ($architecture -eq 'arm64' -and $hostArchitecture -ne 'ARM64') { throw 'This release requires Windows on ARM64.' }
if ($architecture -eq 'x64' -and $hostArchitecture -notin @('AMD64', 'ARM64')) { throw 'This release requires 64-bit Windows.' }
$minimumVersion = @($manifest.Package.Dependencies.TargetDeviceFamily | ForEach-Object { [version]$_.MinVersion } | Sort-Object -Descending)[0]
if ([Environment]::OSVersion.Version -lt $minimumVersion) { throw "This release requires Windows $minimumVersion or later." }
$checksums = @(Get-Content -LiteralPath $hashFile -Raw | ConvertFrom-Json)
$knownFiles = @{}
$appPrefix = $appDirectory + [IO.Path]::DirectorySeparatorChar
foreach ($item in $checksums) {
    $file = [IO.Path]::GetFullPath((Join-Path $appDirectory $item.Path))
    if (-not $file.StartsWith($appPrefix, [StringComparison]::OrdinalIgnoreCase) -or $knownFiles.ContainsKey($file)) { throw 'Invalid release checksum path.' }
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing release file: $($item.Path)" }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $item.SHA256) { throw "Release checksum mismatch: $($item.Path)" }
    $knownFiles[$file] = $true
}
$releaseFiles = @(Get-ChildItem -LiteralPath $appDirectory -Recurse -Force)
foreach ($file in $releaseFiles) {
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Release layouts must not contain links.' }
    if (-not $file.PSIsContainer -and -not $knownFiles.ContainsKey($file.FullName)) { throw "Unexpected release file: $($file.Name)" }
}
$existing = Get-AppxPackage -Name $packageName | Select-Object -First 1
if ($existing -and [version]$existing.Version -gt $targetVersion) { throw 'A newer version is installed. Use -Rollback to restore the saved version.' }
if ($ValidateOnly) { Write-Host "Validated Codex Usage Tray $targetVersion ($architecture), $($knownFiles.Count) files."; return }
if ($existing -and [version]$existing.Version -eq $targetVersion) {
    # Windows can silently retain another loose layout with the same package identity.
    Assert-RegisteredBuild $appDirectory $targetVersion
    if (-not $NoLaunch) { Start-Tray }
    Write-Host "Codex Usage Tray $targetVersion is already installed."
    return
}

$backupManifest = $null
if ($existing -and (Test-Path -LiteralPath (Join-Path $existing.InstallLocation 'AppxManifest.xml'))) {
    $backupDirectory = Join-Path $stateDirectory ('Rollbacks\' + $existing.Version + '-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff'))
    New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
    Get-ChildItem -LiteralPath $existing.InstallLocation -Force | Copy-Item -Destination $backupDirectory -Recurse -Force
    $backupManifest = Join-Path $backupDirectory 'AppxManifest.xml'
    @{ BackupManifest = $backupManifest; PreviousVersion = [string]$existing.Version; TargetVersion = [string]$targetVersion } |
        ConvertTo-Json | Set-Content -LiteralPath ($rollbackFile + '.tmp') -Encoding UTF8
    Move-Item -LiteralPath ($rollbackFile + '.tmp') -Destination $rollbackFile -Force
}
try {
    # Register upgrades in place. Never uninstall the old package first.
    Stop-InstalledTray
    Add-AppxPackage -Register $manifestPath -ForceApplicationShutdown
    Assert-RegisteredBuild $appDirectory $targetVersion
}
catch {
    $installFailure = $_
    if ($backupManifest) {
        try {
            Add-AppxPackage -Register $backupManifest -ForceApplicationShutdown -ForceUpdateFromAnyVersion
            Assert-RegisteredBuild (Split-Path -Parent $backupManifest) ([version]$existing.Version)
        }
        catch { Write-Warning 'Automatic restore failed; the previous layout remains in the Rollbacks folder.' }
    }
    throw $installFailure
}
if (-not $NoLaunch) { Start-Tray }
Write-Host "Codex Usage Tray $targetVersion installed."
