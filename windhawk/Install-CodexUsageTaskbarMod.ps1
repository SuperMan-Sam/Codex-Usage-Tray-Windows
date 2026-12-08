<#
.SYNOPSIS
    Compiles codex-usage-taskbar.wh.cpp with Windhawk's own compiler and installs it as a local Windhawk mod
    (what Windhawk's editor does on "Compile mod"), then makes sure Windhawk is running.

.PARAMETER Logging
    Turns on the mod's log (Windhawk > the mod > Advanced > Logs, or DebugView).

.PARAMETER Disable
    Leaves the mod installed but disabled; CodexUsageTray then brings back its floating widget.
#>
[CmdletBinding()]
param(
    [switch]$Logging,
    [switch]$Disable
)

$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot 'codex-usage-taskbar.wh.cpp'
$windhawk = 'C:\Program Files\Windhawk'
$compiler = Join-Path $windhawk 'Compiler'
$appData = Join-Path $env:ProgramData 'Windhawk'
$registry = 'HKLM:\SOFTWARE\Windhawk\Engine\Mods'

if (-not (Test-Path (Join-Path $windhawk 'windhawk.exe'))) {
    throw "Windhawk is not installed in $windhawk."
}

# The engine folder named in windhawk.ini (Engine\<version>).
$ini = Get-Content (Join-Path $windhawk 'windhawk.ini') -Encoding Unicode
$enginePath = ($ini | Where-Object { $_ -match '^EnginePath=' }) -replace '^EnginePath=', ''
$engine = Join-Path $windhawk $enginePath

$text = Get-Content -Raw -Encoding UTF8 $source
function Get-Metadata([string]$name) {
    if ($text -match "(?m)^//[ \t]+@$name[ \t]+(.+?)\s*$") { return $Matches[1] }
    throw "Missing @$name in $source"
}

$id = Get-Metadata 'id'
$version = Get-Metadata 'version'
$compilerOptions = (Get-Metadata 'compilerOptions') -split '\s+' | Where-Object { $_ }
$modId = "local@$id"

# Compile for x86-64 (explorer); the name carries a random suffix, as the editor's does, so a DLL still loaded in
# explorer is never overwritten.
$mods = Join-Path $appData 'Engine\Mods\64'
New-Item -ItemType Directory -Force $mods | Out-Null
$dllName = '{0}_{1}_{2}.dll' -f $modId, $version, (Get-Random -Minimum 100000 -Maximum 999999)
$arguments = @(
    '-std=c++23', '-O2', '-shared', '-DUNICODE', '-D_UNICODE',
    '-DWINVER=0x0A00', '-D_WIN32_WINNT=0x0A00', '-D_WIN32_IE=0x0A00', '-DNTDDI_VERSION=0x0A000008',
    '-D__USE_MINGW_ANSI_STDIO=0', '-DWH_MOD', "-DWH_MOD_ID=L`"$modId`"", "-DWH_MOD_VERSION=L`"$version`"",
    (Join-Path $engine '64\windhawk.lib'), '-x', 'c++', '-', '-include', 'windhawk_api.h',
    '-target', 'x86_64-w64-mingw32', '-Wl,--export-all-symbols', '-o', (Join-Path $mods $dllName)
) + $compilerOptions

Write-Host "Compiling $modId $version ..."
Push-Location $compiler
try {
    $output = $text | & (Join-Path $compiler 'bin\clang++.exe') @arguments 2>&1
    $exitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}

if ($exitCode -ne 0) {
    $output | ForEach-Object { Write-Host $_ }
    throw "Compilation failed ($exitCode)."
}

# Runtime libraries the compiled mods load (Windhawk copies them the same way).
$libraries = Join-Path $compiler 'x86_64-w64-mingw32\bin'
foreach ($pair in @(@('libc++.dll', 'libc++.whl'), @('libunwind.dll', 'libunwind.whl'), @('windhawk-mod-shim.dll', 'windhawk-mod-shim.dll'))) {
    $from = Join-Path $libraries $pair[0]
    $to = Join-Path $mods $pair[1]
    if ((Test-Path $from) -and (-not (Test-Path $to) -or (Get-Item $to).LastWriteTime -ne (Get-Item $from).LastWriteTime)) {
        Copy-Item $from $to -Force
    }
}

# The source as the Windhawk UI keeps it, so the mod shows up there and can be edited.
$modsSource = Join-Path $appData 'ModsSource'
New-Item -ItemType Directory -Force $modsSource | Out-Null
Copy-Item $source (Join-Path $modsSource "$modId.wh.cpp") -Force

$key = Join-Path $registry $modId
New-Item -Path $key -Force | Out-Null
Set-ItemProperty $key -Name LibraryFileName -Value $dllName -Type String
Set-ItemProperty $key -Name Disabled -Value ([int][bool]$Disable) -Type DWord
Set-ItemProperty $key -Name LoggingEnabled -Value ([int][bool]$Logging) -Type DWord
Set-ItemProperty $key -Name Include -Value 'explorer.exe' -Type String
Set-ItemProperty $key -Name Architecture -Value 'x86-64' -Type String
Set-ItemProperty $key -Name Version -Value $version -Type String

# Earlier builds of this mod; one still loaded in explorer stays until next time.
Get-ChildItem $mods -Filter "$modId`_*.dll" | Where-Object Name -ne $dllName | ForEach-Object {
    Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
}

if (-not (Get-Process windhawk -ErrorAction SilentlyContinue)) {
    Start-Process (Join-Path $windhawk 'windhawk.exe') -ArgumentList '-tray-only'
}

Write-Host "Installed $modId $version as $dllName$(if ($Disable) { ' (disabled)' })."
