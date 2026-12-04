#!/usr/bin/env pwsh
<#
.SYNOPSIS
  Fetch an EushullyHub CI IPA, verify it, and archive it with a row in INDEX.tsv (#W272).

.DESCRIPTION
  One command per build: find the run (newest success on the branch by default), download its artifact,
  run tools/eushullyhub/verify_ipa.py on the IPA, copy the IPA and VERIFY.json into
  D:\Open-work\artifacts\eushullyhub\<sha>\, and append a row to INDEX.tsv.

  It never touches the repository and never starts the game; it only reads GitHub and writes under the
  artifacts directory.

.EXAMPLE
  .\fetch_and_verify.ps1                      # newest successful run
  .\fetch_and_verify.ps1 -RunId 47289130697   # a specific run
#>
[CmdletBinding()]
param(
    [string]$RunId = "",
    [string]$Repo = "mizukico/EushullyHub",
    [string]$Workflow = "zcontrol-ios.yml",
    [string]$Artifact = "EushullyHub-ios-unsigned",
    [string]$Root = "D:\Open-work\artifacts\eushullyhub",
    [int]$KeepWork = 1
)

$ErrorActionPreference = "Stop"
$env:HTTP_PROXY = "http://127.0.0.1:7890"
$env:HTTPS_PROXY = "http://127.0.0.1:7890"

$buildRepo = "D:\Open-work\bots\build"
$verifier = Join-Path $buildRepo "tools/eushullyhub/verify_ipa.py"
$python = "C:\Users\Wurj\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe"

if (-not $RunId) {
    $RunId = (gh run list --repo $Repo --workflow $Workflow --limit 20 --json databaseId,conclusion |
        ConvertFrom-Json | Where-Object { $_.conclusion -eq "success" } | Select-Object -First 1).databaseId
    if (-not $RunId) { throw "no successful run of $Workflow on $Repo" }
    Write-Host "picked the newest successful run: $RunId"
}

$meta = gh run view $RunId --repo $Repo --json headSha,conclusion,status | ConvertFrom-Json
$sha = $meta.headSha.Substring(0, 7)
Write-Host "run $RunId commit $sha status=$($meta.status)/$($meta.conclusion)"
if ($meta.conclusion -ne "success") { Write-Warning "run $RunId is not successful; the archive will record that" }

$work = Join-Path $Root ".download-$RunId"
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force -Path $work | Out-Null
gh run download $RunId --repo $Repo -n $Artifact -D $work
$ipa = Get-ChildItem $work -Recurse -File -Filter *.ipa | Select-Object -First 1
if (-not $ipa) { throw "artifact $Artifact of run $RunId contains no .ipa" }

$dest = Join-Path $Root $sha
New-Item -ItemType Directory -Force -Path $dest | Out-Null
& $python $verifier --ipa $ipa.FullName --run $RunId --sha $sha --out $dest
$code = $LASTEXITCODE

Copy-Item $ipa.FullName (Join-Path $dest $ipa.Name) -Force
$bytes = (Get-Item (Join-Path $dest $ipa.Name)).Length
$hash = (Get-FileHash (Join-Path $dest $ipa.Name) -Algorithm SHA256).Hash.ToLower()
$verifyJsonPath = Join-Path $dest "VERIFY.json"
# VERIFY.json is written as UTF-8 without a BOM; Windows PowerShell's Get-Content would read it as ANSI
# and ConvertFrom-Json then fails on the first non-ASCII byte.
$verify = [System.IO.File]::ReadAllText($verifyJsonPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json

$index = Join-Path $Root "INDEX.tsv"
if (-not (Test-Path $index)) {
    "time`trun`tsha`tbytes`tsha256`tverdict`tfailures`tpath" | Set-Content -Path $index -Encoding utf8
}
$line = @(
    (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
    $RunId,
    $sha,
    $bytes,
    $hash,
    $verify.verdict,
    (($verify.failures) -join ";"),
    $dest
) -join "`t"
Add-Content -Path $index -Value $line -Encoding utf8

if ($KeepWork -eq 0) { Remove-Item -Recurse -Force $work }

Write-Host ""
Write-Host "VERDICT: $($verify.verdict)"
Write-Host "IPA    : $(Join-Path $dest $ipa.Name) ($bytes bytes)"
Write-Host "sha256 : $hash"
Write-Host "index  : $index"
exit $code
