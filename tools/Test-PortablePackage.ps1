#Requires -Version 7.4
using namespace System.Collections.Generic
using namespace System.IO
using namespace System.IO.Compression
using namespace System.Security.Cryptography

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?\z')]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$ArtifactsDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# This is a consistency check on the actual ZIP delivered to users. The signed
# update manifest and the release attestations establish separate trust checks.
$root = (Get-Item -LiteralPath $ArtifactsDirectory).FullName
$stem = "BackdropForCodex-v$Version"
$zipPath = Join-Path $root "$stem-win-x64.zip"
$sbomPath = Join-Path $root "$stem-win-x64.spdx.json"
$checksums = @(Get-Content -LiteralPath (Join-Path $root "$stem-SHA256SUMS.txt") -Encoding ascii)
if ($checksums.Count -ne 2) { throw 'Expected the ZIP and SBOM in the checksum file.' }
foreach ($file in @($zipPath, $sbomPath)) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($checksums -cnotcontains "$hash *$([Path]::GetFileName($file))") {
        throw "Missing or incorrect checksum for $file."
    }
}

$sbom = Get-Content -LiteralPath $sbomPath -Raw -Encoding utf8 | ConvertFrom-Json -Depth 64
$package = @($sbom.packages | Where-Object SPDXID -CEQ 'SPDXRef-RootPackage')
if ($sbom.spdxVersion -cne 'SPDX-2.2' -or $package.Count -ne 1 -or
    $package[0].name -cne 'Backdrop for Codex' -or $package[0].versionInfo -cne $Version -or
    $package[0].supplier -cne 'Organization: TogawaSakiko-desuwa') {
    throw 'Unexpected package identity or version in the SPDX document.'
}

$files = [Dictionary[string,string]]::new([StringComparer]::Ordinal)
$uniqueNames = [HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$expected = 'BackdropForCodex.exe', 'LICENSE', 'NOTICE', 'PRIVACY.md', 'README.md', 'THIRD_PARTY_NOTICES.md'
foreach ($item in $sbom.files) {
    $name = ([string]$item.fileName).Replace('\', '/')
    if (-not $name.StartsWith('./', [StringComparison]::Ordinal)) { throw 'Expected relative SPDX file names.' }
    $name = $name.Substring(2)
    if ($expected -cnotcontains $name -and $name -cnotmatch '\Alicenses/[a-zA-Z0-9._-]+\.(?:txt|md)\z') {
        throw "Unexpected portable package file $name."
    }
    $hash = @($item.checksums | Where-Object algorithm -CEQ 'SHA256')
    if (-not $uniqueNames.Add($name) -or $hash.Count -ne 1 -or
        $hash[0].checksumValue -notmatch '\A[0-9a-f]{64}\z') {
        throw "Duplicate name or invalid SPDX digest for $name."
    }
    $files.Add($name, $hash[0].checksumValue)
}
foreach ($name in $expected) {
    if (-not $files.ContainsKey($name)) { throw "Missing $name in the SPDX document." }
}
if ($files.Count -eq $expected.Count) { throw 'No third-party licenses in the SPDX document.' }

$published = Join-Path $root 'publish\BackdropForCodex.exe'
if (Test-Path -LiteralPath $published -PathType Leaf) {
    $product = (Get-Item -LiteralPath $published).VersionInfo
    if ($product.ProductName -cne 'Backdrop for Codex' -or
        $product.ProductVersion.Split('+')[0] -cne $Version.Split('+')[0] -or
        (Get-FileHash -LiteralPath $published).Hash -ine $files['BackdropForCodex.exe']) {
        throw 'The published executable does not match the product, version or digest in the package.'
    }
}

$archive = [ZipFile]::OpenRead($zipPath)
try {
    foreach ($entry in $archive.Entries) {
        $name = $entry.FullName
        if (-not $files.ContainsKey($name) -or $entry.Length -le 0) {
            throw "Unexpected, empty or duplicate ZIP entry $name."
        }
        $stream = $entry.Open()
        try { $hash = [Convert]::ToHexString([SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ($hash -ine $files[$name]) { throw "ZIP entry disagrees with SPDX digest for $name." }
        $null = $files.Remove($name)
    }
    if ($files.Count -ne 0) { throw "Missing ZIP entries: $($files.Keys -join ', ')." }
    Write-Output "Verified $stem, both file checksums, and all $($archive.Entries.Count) ZIP entries against SPDX."
}
finally { $archive.Dispose() }
