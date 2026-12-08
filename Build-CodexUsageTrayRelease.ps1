[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$taskPlatform = if ($env:PROCESSOR_ARCHITECTURE -eq 'AMD64') { 'x64' } else { $env:PROCESSOR_ARCHITECTURE }
$project = Join-Path $PSScriptRoot 'CodexUsageTray\CodexUsageTray.csproj'
[xml]$projectXml = Get-Content -LiteralPath $project -Raw
[xml]$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'CodexUsageTray\Package.appxmanifest') -Raw
$version = [string]$manifest.Package.Identity.Version
$tfm = [string]@($projectXml.Project.PropertyGroup.TargetFramework | Where-Object { $_ })[0]
$rid = 'win-' + $taskPlatform.ToLowerInvariant()
$name = "CodexUsageTray-v$version-$rid"
$destination = Join-Path $PSScriptRoot ('BundleArtifacts\' + $name + '-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss'))
$layout = Join-Path $destination 'zip-root'
$app = Join-Path $layout 'app'
if (Test-Path -LiteralPath $destination) { throw 'The release destination already exists.' }
New-Item -ItemType Directory -Path $app -Force | Out-Null
dotnet test (Join-Path $PSScriptRoot 'CodexUsageTray.Tests\CodexUsageTray.Tests.csproj') -c Release "-p:Platform=$taskPlatform"
if ($LASTEXITCODE -ne 0) { throw 'Release tests failed.' }
dotnet publish $project -c Release "-p:Platform=$taskPlatform" "-r:$rid" --self-contained true '-p:WindowsAppSDKSelfContained=true' '-p:GenerateAppxPackageOnBuild=false' -o $app
if ($LASTEXITCODE -ne 0) { throw 'Release publish failed.' }
$build = Join-Path $PSScriptRoot "CodexUsageTray\bin\$taskPlatform\Release\$tfm\$rid"
Copy-Item -LiteralPath (Join-Path $build 'AppxManifest.xml') -Destination (Join-Path $app 'AppxManifest.xml') -Force
Get-ChildItem -LiteralPath $build -Filter '*.xbf' -File | Copy-Item -Destination $app -Force
Copy-Item -LiteralPath (Join-Path $build 'Controls') -Destination $app -Recurse -Force
# Only allowlisted source documents and published binaries enter the release.
foreach ($file in @('Install-CodexUsageTray.cmd', 'Install-CodexUsageTray.ps1', 'README.md', 'CHANGELOG.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $layout
}
$hashes = @(Get-ChildItem -LiteralPath $app -File -Recurse | Sort-Object FullName | ForEach-Object {
    @{ Path = $_.FullName.Substring($app.Length + 1); SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$hashes | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $layout 'checksums.json') -Encoding UTF8
@{ Version = $version; Platform = $taskPlatform; BuiltAt = [DateTimeOffset]::Now.ToString('o'); Sdk = (dotnet --version) } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $layout 'release.json') -Encoding UTF8
& (Join-Path $layout 'Install-CodexUsageTray.ps1') -ValidateOnly
$zip = Join-Path $destination ($name + '.zip')
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($layout, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
Get-FileHash -LiteralPath $zip -Algorithm SHA256 | Format-List
Write-Host "Release: $zip"
