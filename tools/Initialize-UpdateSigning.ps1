#Requires -Version 7.4
#Requires -PSEdition Core
using namespace System.Security.Cryptography
using namespace System.Diagnostics

[CmdletBinding()]
param([switch]$Configure)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) {
    throw 'This maintainer tool uses the current Windows user key store.'
}

# Fixed origin, owner and repository ID. A fork, renamed repository or stale gh login
# must never receive the key. Ordinary builds and releases do not run this script.
$repository = 'TogawaSakiko-desuwa/backdrop-for-codex'
$repositoryId = '1309828853'
$publicName = 'BACKDROP_UPDATE_PUBLIC_KEY'
$secretName = 'BACKDROP_UPDATE_PRIVATE_KEY'
$keyName = "BackdropForCodex.GitHub.$repositoryId.Update.v1"
$provider = [CngProvider]::MicrosoftSoftwareKeyStorageProvider
$cli = (Get-Command gh.exe -CommandType Application | Select-Object -First 1).Source
if ((Get-AuthenticodeSignature -FilePath $cli).Status -ne 'Valid') {
    throw 'Expected the signed Windows GitHub CLI distribution.'
}

function Get-RepositoryInfo([string]$Path) {
    $response = & $cli api --hostname github.com $Path
    if ($LASTEXITCODE -ne 0) { throw "Cannot inspect $Path." }
    return $response | ConvertFrom-Json -Depth 16
}

function Get-UpdateSigningState {
    $secrets = Get-RepositoryInfo "repos/$repository/actions/secrets?per_page=100"
    $variables = Get-RepositoryInfo "repos/$repository/actions/variables?per_page=100"
    if ($secrets.total_count -gt 100 -or $variables.total_count -gt 100) {
        throw 'Cannot establish that the requested entries are absent.'
    }
    $variable = $variables.variables | Where-Object name -eq $publicName
    return [pscustomobject]@{
        HasSecret = @($secrets.secrets | Where-Object name -eq $secretName).Count -ne 0
        PublicKey = if ($null -ne $variable) { $variable.value } else { $null }
    }
}

function Set-UpdateSigningSecret([ECDsa]$Signer) {
    # An anonymous stdin pipe is the only transport to gh. The secret is never a
    # command-line argument, text file, PowerShell string, environment variable or log.
    $start = [ProcessStartInfo]::new($cli)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    foreach ($part in @('secret','set',$secretName,'--app','actions','--repo',"github.com/$repository")) {
        $start.ArgumentList.Add($part)
    }
    $process = [Process]::new()
    $process.StartInfo = $start
    $bytes = $Signer.ExportPkcs8PrivateKey()
    $encoded = [char[]]::new([int]([Math]::Ceiling($bytes.Length / 3) * 4))
    try {
        $length = [Convert]::ToBase64CharArray($bytes, 0, $bytes.Length, $encoded, 0)
        if (-not $process.Start()) { throw 'Cannot start gh.' }
        $null = $process.StandardOutput.ReadToEndAsync()
        $null = $process.StandardError.ReadToEndAsync()
        try {
            $process.StandardInput.Write($encoded, 0, $length)
        }
        finally {
            $process.StandardInput.Close()
        }
        if (-not $process.WaitForExit(90000) -or $process.ExitCode -ne 0) {
            throw 'Setting the repository secret failed. Check the repository before retrying.'
        }
    }
    finally {
        [Array]::Clear($bytes)
        [Array]::Clear($encoded)
        $process.Dispose()
    }
}

$identity = Get-RepositoryInfo 'user'
$metadata = Get-RepositoryInfo "repos/$repository"
if ($metadata.id.ToString() -cne $repositoryId -or $metadata.full_name -cne $repository -or
    $identity.id -ne $metadata.owner.id -or -not $metadata.permissions.admin) {
    throw 'Expected the owner of the original Backdrop repository.'
}

$state = Get-UpdateSigningState
if (-not [CngKey]::Exists($keyName, $provider)) {
    if ($state.HasSecret -or $null -ne $state.PublicKey) {
        throw 'A signing identity is already configured. Recover the original key instead of replacing it.'
    }
    if (-not $Configure) { throw 'No key found. Use -Configure only for the first installation.' }

    $options = [CngKeyCreationParameters]::new()
    $options.Provider = $provider
    $options.KeyUsage = [CngKeyUsages]::Signing
    $options.ExportPolicy = [CngExportPolicies]::AllowExport -bor [CngExportPolicies]::AllowPlaintextExport
    # Never use OverwriteExistingKey. Reopen before configuring anything remotely.
    [CngKey]::Create([CngAlgorithm]::ECDsaP256, $keyName, $options).Dispose()
}

$key = [CngKey]::Open($keyName, $provider)
try {
    $signer = [ECDsaCng]::new($key)
    try {
        $public = $signer.ExportSubjectPublicKeyInfo()
        $value = [Convert]::ToBase64String($public)
        if ($signer.KeySize -ne 256 -or $value -cnotmatch '\A[A-Za-z0-9+/]{122}==\z') {
            throw 'Unexpected signing key type.'
        }
        if ($null -ne $state.PublicKey -and $state.PublicKey -cne $value) {
            throw 'The configured public key belongs to another signing identity.'
        }
        if ($state.HasSecret -and $null -eq $state.PublicKey) {
            throw 'A secret already exists without a corresponding variable. Refusing to assume a match.'
        }

        if ($Configure -and -not $state.HasSecret) {
            if ($null -eq $state.PublicKey) {
                & $cli variable set $publicName --repo "github.com/$repository" --body $value
                if ($LASTEXITCODE -ne 0) { throw 'Cannot set public key.' }
            }
            $state = Get-UpdateSigningState
            if ($state.PublicKey -cne $value -or $state.HasSecret) {
                throw 'The remote configuration changed. Refusing to replace an existing value.'
            }
            Set-UpdateSigningSecret $signer
            $state = Get-UpdateSigningState
        }

        if ($state.PublicKey -cne $value -or -not $state.HasSecret) {
            throw 'Signing configuration is incomplete.'
        }
        $check = [ECDsa]::Create()
        try {
            $read = 0
            $check.ImportSubjectPublicKeyInfo([Convert]::FromBase64String($state.PublicKey), [ref]$read)
            $probe = [RandomNumberGenerator]::GetBytes(32)
            $signature = $signer.SignData($probe, [HashAlgorithmName]::SHA256)
            if (-not $check.VerifyData($probe, $signature, [HashAlgorithmName]::SHA256)) {
                throw 'The local key does not match the GitHub variable.'
            }
        }
        finally { $check.Dispose() }
        Write-Output "Local CNG identity matches the repository public key. Actions secret exists."
        Write-Output "Public key SHA-256 $([Convert]::ToHexString([SHA256]::HashData($public)))"
    }
    finally { $signer.Dispose() }
}
finally { $key.Dispose() }
