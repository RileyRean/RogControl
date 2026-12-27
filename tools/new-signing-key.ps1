<#
.SYNOPSIS
  Creates the release signing key for RogControl (ECDSA P-256). Run once, on your own PC. Nothing is uploaded.

.DESCRIPTION
  Writes two files into -OutDir (default: %USERPROFILE%\RogControl-signing-key):
    release-signing-private.pem  PKCS#8 private key. Keep it secret and backed up offline. It goes into the
                                 secret RELEASE_SIGNING_KEY of the GitHub environment release-signing and nowhere else.
    release-signing-public.pem   Public key. Paste it into Services/ReleaseKey.cs (PublicKeyPem).
  The release workflow signs RogControl.zip with the private key (RogControl.zip.sig); the app refuses an update whose
  signature does not verify against the public key built into it.

  Uses .NET (PowerShell 7.3 or newer) or, when that is not available, openssl. Existing files are never overwritten.

.EXAMPLE
  pwsh -File tools\new-signing-key.ps1
  pwsh -File tools\new-signing-key.ps1 -OutDir D:\keys\rogcontrol
#>
[CmdletBinding()]
param(
  [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'RogControl-signing-key')
)
$ErrorActionPreference = 'Stop'

$priv = Join-Path $OutDir 'release-signing-private.pem'
$pub = Join-Path $OutDir 'release-signing-public.pem'
if ((Test-Path -LiteralPath $priv) -or (Test-Path -LiteralPath $pub)) {
  Write-Error "A key already exists in $OutDir. Delete or move it first if you really want a new one (releases signed with a new key do not install on versions that carry the old public key)."
  exit 1
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# Make an empty private key file that only the current user can read, before the key is written into it.
New-Item -ItemType File -Path $priv | Out-Null
if ($IsWindows -or $env:OS -eq 'Windows_NT') {
  $icacls = Join-Path ([Environment]::SystemDirectory) 'icacls.exe'
  & $icacls $priv /inheritance:r /grant:r "$([Environment]::UserDomainName)\$([Environment]::UserName):(R,W)" | Out-Null
  if ($LASTEXITCODE -ne 0) { Remove-Item -LiteralPath $priv -Force; Write-Error 'Could not restrict access to the private key file.'; exit 1 }
} else {
  chmod 600 $priv
}

$made = $false
try {
  $ec = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
  if ($ec.PSObject.Methods.Name -contains 'ExportPkcs8PrivateKeyPem') {
    try {
      [IO.File]::WriteAllText($priv, $ec.ExportPkcs8PrivateKeyPem() + "`n")
      [IO.File]::WriteAllText($pub, $ec.ExportSubjectPublicKeyInfoPem() + "`n")
      $made = $true
    } finally { $ec.Dispose() }
  }
} catch { $made = $false }

if (-not $made) {
  $openssl = (Get-Command openssl -ErrorAction SilentlyContinue).Source
  if (-not $openssl -and $env:ProgramFiles) { $openssl = Join-Path $env:ProgramFiles 'Git\usr\bin\openssl.exe' }
  if (-not $openssl -or -not (Test-Path -LiteralPath $openssl)) {
    Remove-Item -LiteralPath $priv -Force
    Write-Error 'Needs PowerShell 7.3 or newer (pwsh) or openssl (comes with Git for Windows).'
    exit 1
  }
  # genpkey writes PKCS#8 straight into the file that is already restricted.
  & $openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -pkeyopt ec_param_enc:named_curve -out $priv
  if ($LASTEXITCODE -ne 0) { Remove-Item -LiteralPath $priv -Force; Write-Error 'openssl genpkey failed.'; exit 1 }
  & $openssl pkey -in $priv -pubout -out $pub
  if ($LASTEXITCODE -ne 0) { Write-Error 'openssl could not write the public key.'; exit 1 }
}

$pem = (Get-Content -LiteralPath $pub -Raw).Trim() -replace "`r`n", "`n"
Write-Host ''
Write-Host "Key created in $OutDir" -ForegroundColor Green
Write-Host ''
Write-Host '1. Services/ReleaseKey.cs: replace the PublicKeyPem line with:' -ForegroundColor Cyan
Write-Host ''
Write-Host ('        public const string PublicKeyPem = @"' + $pem + '";')
Write-Host ''
Write-Host '2. GitHub: give the key only to the signing step of a release' -ForegroundColor Cyan
Write-Host '   a) Repository Settings > Environments > release-signing. If it is not in the list: New environment, that name.'
Write-Host '   b) Deployment branches and tags > Selected branches and tags, then add two rules:'
Write-Host '        Ref type Branch, name main   (for Actions > Run workflow: start it on main)'
Write-Host '        Ref type Tag,    name v*     (for a release you publish by hand)'
Write-Host '      With only one of the two rules, the other way of releasing stops at the signing step.'
Write-Host '   c) Environment secrets > Add environment secret'
Write-Host '        Name:  RELEASE_SIGNING_KEY'
Write-Host "        Value: the whole content of $priv (including the BEGIN and END lines)"
Write-Host "      (or run yourself: Get-Content -Raw '$priv' | gh secret set RELEASE_SIGNING_KEY --env release-signing ; this script uploads nothing)"
Write-Host '   d) If Settings > Secrets and variables > Actions also lists RELEASE_SIGNING_KEY under Repository secrets, delete it there.'
Write-Host '      A repository secret works too, but every workflow on every branch can read it.'
Write-Host ''
Write-Host '3. Keep release-signing-private.pem offline and backed up (for example on an encrypted USB stick), then delete it' -ForegroundColor Cyan
Write-Host '   from this PC. Without it you cannot sign releases for versions that carry this public key.'
Write-Host ''
Write-Host 'Order: add the secret first, then ship a release that contains the public key. From that version on, unsigned' -ForegroundColor Yellow
Write-Host 'or wrongly signed releases are refused by the updater.' -ForegroundColor Yellow
