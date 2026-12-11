#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PublishDir,
    [string]$Configuration = "Release",
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$coreProject = Join-Path $repoRoot "src\SceneGallery.PluginCore\SceneGallery.PluginCore.csproj"
if (-not (Test-Path -LiteralPath $coreProject -PathType Leaf)) {
    throw "SceneGallery.PluginCore project not found: $coreProject"
}

$buildArgs = @(
    "build", $coreProject,
    "-c", $Configuration,
    "-nr:false",
    "-p:UseSharedCompilation=false"
)
if ($NoRestore) {
    $buildArgs += "--no-restore"
}

& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "Building SceneGallery.PluginCore failed with exit code $LASTEXITCODE."
}

$targetDirOutput = & dotnet msbuild $coreProject "-p:Configuration=$Configuration" "-getProperty:TargetDir" -nr:false
if ($LASTEXITCODE -ne 0) {
    throw "Failed to resolve TargetDir for SceneGallery.PluginCore."
}

$targetDir = ($targetDirOutput -join "`n").Trim()
$coreDll = Join-Path $targetDir "SceneGallery.PluginCore.dll"
$coreDeps = Join-Path $targetDir "SceneGallery.PluginCore.deps.json"
if (-not (Test-Path -LiteralPath $coreDll -PathType Leaf)) {
    throw "Built SceneGallery.PluginCore.dll not found at: $coreDll"
}

$destination = Join-Path $PublishDir "Plugins\SceneGallery.PluginCore"
if (Test-Path -LiteralPath $destination) {
    Remove-Item -LiteralPath $destination -Recurse -Force
}
New-Item -ItemType Directory -Path $destination -Force | Out-Null

Copy-Item -LiteralPath $coreDll -Destination $destination
if (Test-Path -LiteralPath $coreDeps -PathType Leaf) {
    Copy-Item -LiteralPath $coreDeps -Destination $destination
}

Write-Host "Staged SceneGallery.PluginCore -> $destination"
