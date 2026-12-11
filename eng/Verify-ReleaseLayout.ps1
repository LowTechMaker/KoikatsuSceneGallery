#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PublishDir,
    [string[]]$RequiredLanguages = @("en-US", "zh-Hant", "zh-Hans")
)

$ErrorActionPreference = "Stop"

$resolvedPublishDir = [IO.Path]::GetFullPath($PublishDir)
if (-not (Test-Path -LiteralPath $resolvedPublishDir -PathType Container)) {
    throw "PublishDir does not exist: $resolvedPublishDir"
}

# 1. Host executable, SDK contract, and PRI resource file.
foreach ($requiredFile in @("KoikatsuSceneGallery.exe", "SceneGallery.PluginSdk.dll")) {
    $path = Join-Path $resolvedPublishDir $requiredFile
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required release file is missing: $path"
    }
}

$priPath = Join-Path $resolvedPublishDir "KoikatsuSceneGallery.pri"
if (-not (Test-Path -LiteralPath $priPath -PathType Leaf)) {
    $fallbackPri = Join-Path $resolvedPublishDir "resources.pri"
    if (Test-Path -LiteralPath $fallbackPri -PathType Leaf) {
        $priPath = $fallbackPri
    }
    else {
        throw "Required PRI resource file is missing from publish output (expected KoikatsuSceneGallery.pri or resources.pri): $resolvedPublishDir"
    }
}

# 2. Shared PluginCore runtime under Plugins\SceneGallery.PluginCore\.
$pluginsDir = Join-Path $resolvedPublishDir "Plugins"
$coreDll = Join-Path $pluginsDir "SceneGallery.PluginCore\SceneGallery.PluginCore.dll"
if (-not (Test-Path -LiteralPath $coreDll -PathType Leaf)) {
    throw "Required shared plugin Core is missing: $coreDll"
}

# 3. No loose DLLs directly inside Plugins\.
$looseDlls = @(Get-ChildItem -LiteralPath $pluginsDir -Filter "*.dll" -File -ErrorAction SilentlyContinue)
if ($looseDlls.Count -gt 0) {
    $names = ($looseDlls | ForEach-Object Name) -join ", "
    throw "Unexpected loose DLL(s) directly inside Plugins\: $names"
}

# 4. Validate every plugin folder (if any plugins were staged alongside the app).
$forbiddenPluginDlls = @(
    "SceneGallery.PluginSdk.dll",
    "SceneGallery.PluginCore.dll",
    "SceneGallery.PluginCommon.dll",
    "SceneGallery.PluginCommon.Secrets.dll",
    "Microsoft.Web.WebView2.Core.dll",
    "KoikatsuSceneGallery.Core.dll"
)

foreach ($dir in Get-ChildItem -LiteralPath $pluginsDir -Directory) {
    if ($dir.Name -ieq "SceneGallery.PluginCore") {
        continue
    }

    $manifestPath = Join-Path $dir.FullName "plugin.json"
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw "Plugin folder '$($dir.Name)' is missing plugin.json."
    }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json
    foreach ($field in @("id", "name", "version", "assembly", "entryType")) {
        if ([string]::IsNullOrWhiteSpace([string]$manifest.$field)) {
            throw "Plugin manifest '$manifestPath' is missing required field '$field'."
        }
    }

    $assemblyPath = Join-Path $dir.FullName ([string]$manifest.assembly)
    if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
        throw "Plugin folder '$($dir.Name)' is missing assembly '$($manifest.assembly)' declared by plugin.json."
    }

    foreach ($forbidden in $forbiddenPluginDlls) {
        if (Get-ChildItem -LiteralPath $dir.FullName -Filter $forbidden -Recurse -File -ErrorAction SilentlyContinue) {
            throw "Plugin folder '$($dir.Name)' contains forbidden shared/host DLL '$forbidden'."
        }
    }
}

# 5. Inspect PRI to confirm all required localization resources are compiled in.
$kitsRoot = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
$makepri = Get-ChildItem -LiteralPath $kitsRoot -Filter "makepri.exe" -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\' } |
    Sort-Object FullName |
    Select-Object -Last 1
if ($null -eq $makepri) {
    throw "makepri.exe not found under $kitsRoot; cannot verify PRI localization resources."
}

$dumpPath = Join-Path ([IO.Path]::GetTempPath()) ("sg-pri-verify-" + [Guid]::NewGuid().ToString("N") + ".xml")
try {
    & $makepri.FullName dump /if $priPath /of $dumpPath /dt basic /o | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $dumpPath -PathType Leaf)) {
        throw "makepri.exe dump failed for '$priPath' (exit code $LASTEXITCODE)."
    }

    [xml]$priXml = Get-Content -LiteralPath $dumpPath -Raw -Encoding utf8
    $metaNode = $priXml.SelectSingleNode("//NamedResource[@name='Meta_LanguageTag']")
    if ($null -eq $metaNode) {
        throw "Meta_LanguageTag resource is missing from '$priPath'."
    }

    $candidateQualifiers = @($metaNode.Candidate | ForEach-Object { [string]$_.qualifiers })
    foreach ($lang in $RequiredLanguages) {
        $expectedQualifier = "Language-$($lang.ToUpperInvariant())"
        if (-not ($candidateQualifiers | Where-Object { $_ -imatch "(^|\s|_)$([regex]::Escape($expectedQualifier))(\s|$|_)" })) {
            throw "Required language '$lang' ($expectedQualifier) is missing from '$priPath'. Found: $($candidateQualifiers -join ', ')"
        }
    }
}
finally {
    if (Test-Path -LiteralPath $dumpPath -PathType Leaf) {
        Remove-Item -LiteralPath $dumpPath -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "PASS: Release layout and PRI resources verified for '$resolvedPublishDir' (PRI=$(Split-Path $priPath -Leaf), Languages=$($RequiredLanguages -join ', '))."
