#Requires -Version 7.4
using namespace System.Security.Cryptography
using namespace System.IO

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($env:BACKDROP_UPDATE_PRIVATE_KEY -or $env:BACKDROP_UPDATE_PUBLIC_KEY) {
    throw 'Run this offline test in a shell without release keys.'
}

function Invoke-TestManifestSigning([ECDsa]$Key, [string]$Version = '1.2.3') {
    $keyBytes = $Key.ExportPkcs8PrivateKey()
    try {
        $env:BACKDROP_UPDATE_PRIVATE_KEY = [Convert]::ToBase64String($keyBytes)
        & (Join-Path $PSScriptRoot 'New-UpdateManifest.ps1') -Version $Version -ArtifactsDirectory $root
    }
    finally {
        [Array]::Clear($keyBytes)
        $env:BACKDROP_UPDATE_PRIVATE_KEY = $null
    }
}

function Assert-SigningRejected([scriptblock]$Operation, [string]$ExpectedError) {
    try {
        & $Operation
    }
    catch {
        if ($_.Exception.Message -notmatch $ExpectedError -or (Test-Path -LiteralPath $output)) {
            throw
        }
        return
    }
    throw "Expected signing rejection matching '$ExpectedError'."
}

$testParent = [Path]::GetFullPath((Join-Path $PSScriptRoot '..\.tmp'))
$root = Join-Path $testParent "signing-$([Guid]::NewGuid().ToString('N'))"
$signer = [ECDsa]::Create([ECCurve+NamedCurves]::nistP256)
$other = [ECDsa]::Create([ECCurve+NamedCurves]::nistP256)
$verifier = [ECDsa]::Create()
try {
    $publicBytes = $signer.ExportSubjectPublicKeyInfo()
    $env:BACKDROP_UPDATE_PUBLIC_KEY = [Convert]::ToBase64String($publicBytes)
    $consumed = 0
    $verifier.ImportSubjectPublicKeyInfo($publicBytes, [ref]$consumed)
    $publish = [Directory]::CreateDirectory((Join-Path $root 'publish'))
    $exe = Join-Path $publish.FullName 'BackdropForCodex.exe'
    $zip = Join-Path $root 'BackdropForCodex-v1.2.3-win-x64.zip'
    $output = Join-Path $root 'BackdropForCodex-v1.2.3-update.json'
    [File]::WriteAllText($exe, 'test')
    [Compression.ZipFile]::CreateFromDirectory($publish.FullName, $zip)

    Assert-SigningRejected { Invoke-TestManifestSigning $other } 'does not match'
    Assert-SigningRejected { Invoke-TestManifestSigning $signer '1.2.3-rc.1' } 'Version'
    [File]::WriteAllText($exe, 'fake')
    Assert-SigningRejected { Invoke-TestManifestSigning $signer } 'differs'
    [File]::WriteAllText($exe, 'test')
    $archive = [Compression.ZipFile]::Open($zip, [Compression.ZipArchiveMode]::Update)
    try {
        $null = $archive.CreateEntry('licenses/other.EXE')
    }
    finally {
        $archive.Dispose()
    }
    Assert-SigningRejected { Invoke-TestManifestSigning $signer } 'exactly one'
    [File]::Delete($zip)
    [Compression.ZipFile]::CreateFromDirectory($publish.FullName, $zip)
    Invoke-TestManifestSigning $signer

    $envelope = Get-Content -LiteralPath $output -Raw | ConvertFrom-Json
    $payload = [Convert]::FromBase64String($envelope.payload)
    $signature = [Convert]::FromBase64String($envelope.signature)
    $format = [DSASignatureFormat]::IeeeP1363FixedFieldConcatenation
    $zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $exeHash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    $expected = '{"version":"1.2.3","size":' + (Get-Item -LiteralPath $zip).Length +
        ',"sha256":"' + $zipHash + '","exeSha256":"' + $exeHash + '"}'
    if ([Text.Encoding]::UTF8.GetString($payload) -cne $expected -or $signature.Length -ne 64 -or
        -not $verifier.VerifyData($payload, $signature, [HashAlgorithmName]::SHA256, $format)) {
        throw 'Unexpected payload or signature.'
    }
    $payload[0] = $payload[0] -bxor 1
    if ($verifier.VerifyData($payload, $signature, [HashAlgorithmName]::SHA256, $format)) {
        throw 'Altered payload accepted.'
    }
    Write-Output 'Offline update signing tests passed.'
}
finally {
    $env:BACKDROP_UPDATE_PUBLIC_KEY = $null
    $verifier.Dispose()
    $other.Dispose()
    $signer.Dispose()
    if ((Test-Path -LiteralPath $root) -and (Resolve-Path -LiteralPath $root).Path -ceq $root -and
        [Path]::GetDirectoryName($root) -ceq $testParent) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
