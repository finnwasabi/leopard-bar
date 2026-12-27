<#
.SYNOPSIS
    Writes update.json, update.json.sig and SHA256SUMS.txt next to an installer. Run by the release workflow (PowerShell 7).

.DESCRIPTION
    The key is read from the environment variable SIGNING_KEY (ECDSA P-256, PKCS#8, Base64). The signature is checked
    against the public key in the source, so a release that no installed copy would accept is never published.
#>
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
if (-not $env:SIGNING_KEY) { throw 'SIGNING_KEY is empty' }
$file = Get-Item $Setup
if ($file.Name -ne "LeopardBar-Setup-$Version.exe") { throw "$($file.Name) is not the installer of $Version" }
$hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = [Text.Encoding]::UTF8.GetBytes("{`"version`":`"$Version`",`"size`":$($file.Length),`"sha256`":`"$hash`"}`n")

$sha = [Security.Cryptography.HashAlgorithmName]::SHA256
$key = [Security.Cryptography.ECDsa]::Create()
$key.ImportPkcs8PrivateKey([Convert]::FromBase64String($env:SIGNING_KEY.Trim()), [ref]$null)
$signature = $key.SignData($manifest, $sha)
$key.Dispose()

$source = Get-Content "$PSScriptRoot\..\src\LeopardBar.Core\Updates\UpdateManifest.cs" -Raw
$public = [Security.Cryptography.ECDsa]::Create()
$public.ImportSubjectPublicKeyInfo([Convert]::FromBase64String([regex]::Match($source, 'PublicKey = "([^"]+)"').Groups[1].Value), [ref]$null)
if (-not $public.VerifyData($manifest, $signature, $sha)) { throw 'The signature does not fit the public key in the program' }

[IO.File]::WriteAllBytes("$($file.DirectoryName)\update.json", $manifest)
[IO.File]::WriteAllText("$($file.DirectoryName)\update.json.sig", [Convert]::ToBase64String($signature) + "`n")
[IO.File]::WriteAllText("$($file.DirectoryName)\SHA256SUMS.txt", "$hash  $($file.Name)`n")
"$($file.Name) $hash"
