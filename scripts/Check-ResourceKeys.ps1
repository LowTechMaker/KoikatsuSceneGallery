#requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$ReportUnused,
    [string]$ReportPath
)

$ErrorActionPreference = "Stop"

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$appRoot = Join-Path $repoRoot "src\KoikatsuSceneGallery"
$languages = @("en-US", "zh-Hans", "zh-Hant")

$entriesByLanguage = [ordered]@{}
foreach ($lang in $languages) {
    $reswPath = Join-Path $appRoot "Strings\$lang\Resources.resw"
    if (-not (Test-Path -LiteralPath $reswPath -PathType Leaf)) {
        throw "Missing resource file: $reswPath"
    }

    [xml]$doc = Get-Content -LiteralPath $reswPath -Raw -Encoding utf8
    $seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $map = [ordered]@{}
    foreach ($node in $doc.SelectNodes("/root/data")) {
        $name = [string]$node.GetAttribute("name")
        $value = [string]$node.SelectSingleNode("value").InnerText
        if ([string]::IsNullOrWhiteSpace($name)) {
            throw "Empty resource key found in $reswPath."
        }
        if (-not $seen.Add($name)) {
            throw "Duplicate resource key '$name' in $reswPath."
        }
        if ([string]::IsNullOrWhiteSpace($value)) {
            throw "Empty resource value for key '$name' in $reswPath."
        }
        $map[$name] = $value
    }
    $entriesByLanguage[$lang] = $map
}

$referenceKeys = [string[]]$entriesByLanguage[$languages[0]].Keys
$referenceSet = [System.Collections.Generic.HashSet[string]]::new($referenceKeys, [StringComparer]::Ordinal)

foreach ($lang in $languages | Select-Object -Skip 1) {
    $keys = [System.Collections.Generic.HashSet[string]]::new([string[]]$entriesByLanguage[$lang].Keys, [StringComparer]::Ordinal)
    $missing = @($referenceKeys | Where-Object { -not $keys.Contains($_) })
    $extra = @($keys | Where-Object { -not $referenceSet.Contains($_) })
    if ($missing.Count -gt 0 -or $extra.Count -gt 0) {
        throw "Resource parity mismatch in '$lang': missing=$($missing.Count) [$($missing -join ', ')]; extra=$($extra.Count) [$($extra -join ', ')]."
    }
}

Write-Host "PASS: Resource parity verified ($($referenceKeys.Count) keys across $($languages -join ', '))."

if ($ReportUnused -or -not [string]::IsNullOrWhiteSpace($ReportPath)) {
    $xamlUids = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $csStringLiterals = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $dynamicPrefixes = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $dynamicExactKeys = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

    $uidRegex = [regex]'x:Uid\s*=\s*"([^"]+)"'
    $literalRegex = [regex]'"([A-Za-z][A-Za-z0-9_.]+)"'
    $interpolatedPrefixRegex = [regex]'\$"([A-Za-z][A-Za-z0-9_]*_)\{'
    $concatPrefixRegex = [regex]'"([A-Za-z][A-Za-z0-9_]*_)"\s*\+'
    $concatSuffixRegex = [regex]'\+\s*"([A-Z][A-Za-z0-9_]*)"'

    $coreRoot = Join-Path $repoRoot "src\KoikatsuSceneGallery.Core"
    $sourceFiles = Get-ChildItem -LiteralPath $appRoot, $coreRoot -Include "*.xaml", "*.cs" -Recurse -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }

    foreach ($file in $sourceFiles) {
        $text = [IO.File]::ReadAllText($file.FullName)
        if ($file.Extension -ieq ".xaml") {
            foreach ($m in $uidRegex.Matches($text)) {
                [void]$xamlUids.Add($m.Groups[1].Value)
            }
        }
        else {
            $fileLiterals = [System.Collections.Generic.List[string]]::new()
            foreach ($m in $literalRegex.Matches($text)) {
                $lit = $m.Groups[1].Value
                [void]$csStringLiterals.Add($lit)
                if ($lit.Contains('_')) {
                    $fileLiterals.Add($lit)
                }
            }
            foreach ($m in $interpolatedPrefixRegex.Matches($text)) {
                [void]$dynamicPrefixes.Add($m.Groups[1].Value)
            }
            foreach ($m in $concatPrefixRegex.Matches($text)) {
                [void]$dynamicPrefixes.Add($m.Groups[1].Value)
            }
            foreach ($m in $concatSuffixRegex.Matches($text)) {
                $suffix = $m.Groups[1].Value
                foreach ($lit in $fileLiterals) {
                    if ($lit.Contains('.') -or $lit.EndsWith("_", [StringComparison]::Ordinal)) { continue }
                    [void]$dynamicExactKeys.Add("$lit$suffix")
                }
            }
        }
    }

    $sortedPrefixes = @($dynamicPrefixes | Sort-Object)
    $staticUsed = [System.Collections.Generic.List[string]]::new()
    $dynamicUsed = [System.Collections.Generic.List[string]]::new()
    $unused = [System.Collections.Generic.List[string]]::new()

    foreach ($key in $referenceKeys) {
        $dotIndex = $key.IndexOf('.')
        $uid = if ($dotIndex -ge 0) { $key.Substring(0, $dotIndex) } else { $key }

        if ($xamlUids.Contains($uid) -or $csStringLiterals.Contains($key) -or ($dotIndex -ge 0 -and $csStringLiterals.Contains($uid))) {
            $staticUsed.Add($key)
            continue
        }

        $matchedDynamic = $dynamicExactKeys.Contains($key)
        if (-not $matchedDynamic) {
            foreach ($prefix in $sortedPrefixes) {
                if ($key.StartsWith($prefix, [StringComparison]::Ordinal)) {
                    $matchedDynamic = $true
                    break
                }
            }
        }
        if ($matchedDynamic) {
            $dynamicUsed.Add($key)
        }
        else {
            $unused.Add($key)
        }
    }

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("Total resource keys: $($referenceKeys.Count)")
    $lines.Add("Static/literal references: $($staticUsed.Count)")
    $lines.Add("Dynamic prefix references: $($dynamicUsed.Count) (prefixes: $($sortedPrefixes -join ', '))")
    $lines.Add("Confirmed unreferenced keys: $($unused.Count)")
    $lines.Add("")
    $lines.Add("By prefix domain:")
    $grouped = $unused | Group-Object {
        $idx = $_.IndexOf('_')
        if ($idx -gt 0) { $_.Substring(0, $idx) } else { "(other)" }
    } | Sort-Object Count -Descending
    foreach ($g in $grouped) {
        $lines.Add(("  {0,-24} {1}" -f $g.Name, $g.Count))
    }
    $lines.Add("")
    $lines.Add("Full unreferenced key list:")
    foreach ($k in ($unused | Sort-Object)) {
        $lines.Add("  $k")
    }

    $reportText = ($lines -join "`r`n") + "`r`n"
    if ($ReportUnused) {
        Write-Host $reportText
    }
    if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
        $dir = Split-Path $ReportPath -Parent
        if ($dir -and -not (Test-Path -LiteralPath $dir)) {
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
        }
        [IO.File]::WriteAllText($ReportPath, $reportText, [Text.UTF8Encoding]::new($false))
        Write-Host "Wrote audit report to: $ReportPath"
    }
}
