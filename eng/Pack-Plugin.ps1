#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$PluginDir = ".",
    [Parameter(Mandatory)]
    [string]$Version,
    [string]$VerifyScript = "eng/Verify-Plugin.ps1",
    [string]$Tfm = "",
    [string]$OutputDir = "",
    [switch]$SkipVerify,
    [string]$GitHubOutput = ""
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

$resolvedPluginDir = [IO.Path]::GetFullPath($PluginDir)
if (-not (Test-Path -LiteralPath $resolvedPluginDir -PathType Container)) {
    throw "Plugin directory does not exist: $resolvedPluginDir"
}

$rawVersion = $Version.Trim()
$normalizedVersion = if ($rawVersion.StartsWith("v", [StringComparison]::OrdinalIgnoreCase)) {
    $rawVersion.Substring(1)
}
else {
    $rawVersion
}

$semVerPattern = '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$'
if ($normalizedVersion -notmatch $semVerPattern) {
    throw "Invalid SemVer version '$Version': expected e.g. 0.1.1 or v0.1.1."
}

$resolvedOutputDir = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    Join-Path $resolvedPluginDir "artifacts\release-packages"
}
else {
    [IO.Path]::GetFullPath($OutputDir)
}

Push-Location $resolvedPluginDir
try {
    if (-not $SkipVerify) {
        $verifyRel = if ([string]::IsNullOrWhiteSpace($VerifyScript)) { "eng/Verify-Plugin.ps1" } else { $VerifyScript.Trim() }
        $verifyFull = [IO.Path]::GetFullPath((Join-Path $resolvedPluginDir $verifyRel))
        if (-not (Test-Path -LiteralPath $verifyFull -PathType Leaf)) {
            throw "Verification script not found: $verifyFull"
        }
        & pwsh -NoProfile -File $verifyFull -Version $normalizedVersion
        if ($LASTEXITCODE -ne 0) {
            throw "Plugin verification script '$verifyRel' failed with exit code $LASTEXITCODE."
        }
    }

    $trimmedTfm = $Tfm.Trim()
    if (-not [string]::IsNullOrWhiteSpace($trimmedTfm)) {
        $manifestCandidates = @(Get-Item -LiteralPath (Join-Path "bin/Release/$trimmedTfm" "plugin.json") -ErrorAction SilentlyContinue)
    }
    else {
        $manifestCandidates = @(Get-ChildItem -LiteralPath "bin/Release" -Filter "plugin.json" -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Directory.Parent.Name -ieq "Release" })
    }

    if ($manifestCandidates.Count -ne 1) {
        $foundPaths = ($manifestCandidates | ForEach-Object FullName) -join ", "
        throw "Expected exactly one Release plugin.json under bin/Release/<tfm>/; found $($manifestCandidates.Count) [$foundPaths]."
    }

    $manifestFile = $manifestCandidates[0]
    $binOutputDir = $manifestFile.Directory.FullName
    $manifest = Get-Content -LiteralPath $manifestFile.FullName -Raw -Encoding utf8 | ConvertFrom-Json

    $id = [string]$manifest.id
    $assembly = [string]$manifest.assembly
    $manifestVersion = [string]$manifest.version
    if ([string]::IsNullOrWhiteSpace($id) -or [string]::IsNullOrWhiteSpace($assembly)) {
        throw "plugin.json must define non-empty 'id' and 'assembly'."
    }
    if ($id -match '[/\\]' -or $id -match '\.\.') {
        throw "Unsafe plugin id '$id' in plugin.json."
    }
    if ($manifestVersion -ne $normalizedVersion) {
        throw "plugin.json version '$manifestVersion' does not match requested version '$normalizedVersion'."
    }

    $assemblyBase = [IO.Path]::GetFileNameWithoutExtension($assembly)
    if ($assemblyBase.EndsWith("-$normalizedVersion", [StringComparison]::OrdinalIgnoreCase)) {
        throw "Plugin assembly filename '$assembly' must not include a version suffix."
    }

    $assemblySource = Join-Path $binOutputDir $assembly
    if (-not (Test-Path -LiteralPath $assemblySource -PathType Leaf)) {
        throw "Declared plugin assembly '$assembly' is missing from '$binOutputDir'."
    }

    New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null
    $stageRoot = Join-Path $resolvedOutputDir ("_stage-" + [Guid]::NewGuid().ToString("N"))
    $pluginStageDir = Join-Path $stageRoot $id
    $zipName = "$assemblyBase-v$normalizedVersion.zip"
    $zipPath = Join-Path $resolvedOutputDir $zipName
    $shaPath = Join-Path $resolvedOutputDir "SHA256SUMS.txt"

    try {
        New-Item -ItemType Directory -Path $pluginStageDir -Force | Out-Null
        Copy-Item -LiteralPath $manifestFile.FullName -Destination (Join-Path $pluginStageDir "plugin.json")
        Copy-Item -LiteralPath $assemblySource -Destination (Join-Path $pluginStageDir $assembly)

        $forbiddenDlls = @(
            "SceneGallery.PluginSdk.dll",
            "SceneGallery.PluginCore.dll",
            "SceneGallery.PluginCommon.dll",
            "SceneGallery.PluginCommon.Secrets.dll",
            "Microsoft.Web.WebView2.Core.dll",
            "KoikatsuSceneGallery.Core.dll",
            "NetArchTest.Rules.dll",
            "Mono.Cecil.dll"
        )
        foreach ($forbidden in $forbiddenDlls) {
            if (Get-ChildItem -LiteralPath $pluginStageDir -Filter $forbidden -Recurse -File -ErrorAction SilentlyContinue) {
                throw "Forbidden DLL found in staged plugin output: $forbidden"
            }
        }

        if (Test-Path -LiteralPath $zipPath) {
            Remove-Item -LiteralPath $zipPath -Force
        }
        Compress-Archive -Path $pluginStageDir -DestinationPath $zipPath

        $expectedManifestEntry = "$id/plugin.json"
        $expectedAssemblyEntry = "$id/$assembly"
        $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            $entries = @($zip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' })
            if ($entries -notcontains $expectedManifestEntry) {
                throw "Zip archive is missing '$expectedManifestEntry'. Entries: $($entries -join ', ')"
            }
            if ($entries -notcontains $expectedAssemblyEntry) {
                throw "Zip archive is missing '$expectedAssemblyEntry'. Entries: $($entries -join ', ')"
            }
            foreach ($forbidden in $forbiddenDlls) {
                if ($entries | Where-Object { $_ -imatch "(^|/)$([regex]::Escape($forbidden))$" }) {
                    throw "Zip archive contains forbidden DLL '$forbidden'."
                }
            }
        }
        finally {
            $zip.Dispose()
        }

        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath).Hash.ToLowerInvariant()
        $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
        [System.IO.File]::WriteAllText($shaPath, "$hash  $zipName`n", $utf8NoBom)

        if (-not [string]::IsNullOrWhiteSpace($GitHubOutput)) {
            [System.IO.File]::AppendAllText($GitHubOutput, "zip=$zipPath`nsha=$shaPath`n", $utf8NoBom)
        }

        Write-Host "PASS: Packaged $zipPath"
        Write-Host "SHA256: $shaPath ($hash)"
    }
    finally {
        if (Test-Path -LiteralPath $stageRoot) {
            Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
finally {
    Pop-Location
}
