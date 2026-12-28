#Requires -Version 7.4
using namespace System.Security.Cryptography
using namespace System.IO

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}\z')]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$ArtifactsDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The private key belongs to this step only. Never send it to an external process.
$signer = [ECDsa]::Create()
try {
    $keyBytes = $null
    try {
        $keyBytes = [Convert]::FromBase64String($env:BACKDROP_UPDATE_PRIVATE_KEY)
        $consumed = 0
        $signer.ImportPkcs8PrivateKey($keyBytes, [ref]$consumed)
        if ($consumed -ne $keyBytes.Length -or
            $signer.ExportParameters($false).Curve.Oid.Value -cne '1.2.840.10045.3.1.7') {
            throw 'Expected exactly one P-256 private key.'
        }
    }
    catch {
        throw 'BACKDROP_UPDATE_PRIVATE_KEY must be a base64 PKCS#8 ECDSA P-256 key.'
    }
    finally {
        $env:BACKDROP_UPDATE_PRIVATE_KEY = $null
        if ($null -ne $keyBytes) {
            [Array]::Clear($keyBytes)
        }
    }
    if ([Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo()) -cne $env:BACKDROP_UPDATE_PUBLIC_KEY) {
        throw 'The signing key does not match BACKDROP_UPDATE_PUBLIC_KEY.'
    }

    $root = (Get-Item -LiteralPath $ArtifactsDirectory).FullName
    $stem = "BackdropForCodex-v$Version"
    $exe = Get-Item -LiteralPath (Join-Path $root 'publish\BackdropForCodex.exe')
    if ($exe.Length -le 0 -or $exe.Length -gt 512MB) {
        throw 'The executable exceeds the client size limit or is empty.'
    }
    $exeHash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipStream = [File]::OpenRead((Join-Path $root "$stem-win-x64.zip"))
    try {
        $size = $zipStream.Length
        if ($size -le 0 -or $size -gt 256MB) {
            throw 'The ZIP exceeds the client size limit or is empty.'
        }
        $zipHash = [Convert]::ToHexString([SHA256]::HashData($zipStream)).ToLowerInvariant()
        $zipStream.Position = 0
        $archive = [Compression.ZipArchive]::new($zipStream, [Compression.ZipArchiveMode]::Read, $true)
        try {
            $entries = @($archive.Entries | Where-Object FullName -ilike '*.exe')
            if ($entries.Count -ne 1 -or $entries[0].FullName -cne 'BackdropForCodex.exe' -or
                $entries[0].Length -ne $exe.Length) {
                throw 'Expected exactly one matching BackdropForCodex.exe in the ZIP root.'
            }
            $entryStream = $entries[0].Open()
            try {
                if ([Convert]::ToHexString([SHA256]::HashData($entryStream)).ToLowerInvariant() -cne $exeHash) {
                    throw 'The ZIP executable differs from the published executable.'
                }
            }
            finally {
                $entryStream.Dispose()
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $zipStream.Dispose()
    }

    $json = [ordered]@{
        version = $Version
        size = $size
        sha256 = $zipHash
        exeSha256 = $exeHash
    } | ConvertTo-Json -Compress
    $payload = [Text.Encoding]::UTF8.GetBytes($json)
    $format = [DSASignatureFormat]::IeeeP1363FixedFieldConcatenation
    $signature = $signer.SignData($payload, [HashAlgorithmName]::SHA256, $format)
    if (-not $signer.VerifyData($payload, $signature, [HashAlgorithmName]::SHA256, $format)) {
        throw 'Update manifest signature verification failed.'
    }
    $envelope = [ordered]@{
        payload = [Convert]::ToBase64String($payload)
        signature = [Convert]::ToBase64String($signature)
    } | ConvertTo-Json -Compress
    $destination = Join-Path $root "$stem-update.json"
    [File]::WriteAllText($destination, $envelope, [Text.UTF8Encoding]::new($false))
}
finally {
    $signer.Dispose()
}
