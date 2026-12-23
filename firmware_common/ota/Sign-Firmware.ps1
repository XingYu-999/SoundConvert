# PowerShell 7. The signing key is PKCS#8 and never enters the firmware or package.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$KeyPath,
    [Parameter(Mandatory)][string]$OutputPath,
    [switch]$InitializeLocalKey,
    [string]$Image,
    [version]$Version,
    [ValidateSet('wired','wireless')][string]$Board = 'wireless'
)
$ErrorActionPreference = 'Stop'
$signer = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    if (!(Test-Path -LiteralPath $KeyPath) -and $InitializeLocalKey) {
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($KeyPath)) | Out-Null
        $file = [IO.File]::Open($KeyPath, 'CreateNew', 'Write', 'None')
        try { $file.Write($signer.ExportPkcs8PrivateKey()) } finally { $file.Dispose() }
    }
    $used = 0
    $signer.ImportPkcs8PrivateKey([IO.File]::ReadAllBytes($KeyPath), [ref]$used)
    $pub = $signer.ExportParameters($false)
    if ($pub.Curve.Oid.Value -ne '1.2.840.10045.3.1.7') { throw 'Expected a P-256 signing key' }
    if (!$Image) {
        $hex = ($pub.Q.X + $pub.Q.Y | ForEach-Object { '0x{0:x2}' -f $_ }) -join ','
        $header = "static const uint8_t ota_public_key[64] = {$hex};"
        if (!(Test-Path -LiteralPath $OutputPath) -or [IO.File]::ReadAllText($OutputPath) -cne $header) {
            [IO.File]::WriteAllText($OutputPath, $header)
        }
        return
    }
    if ($Version.Major -gt 255 -or $Version.Minor -gt 255 -or $Version.Build -notin (0..255)) { throw 'Invalid OTA version' }
    $raw = [IO.File]::ReadAllBytes($Image)
    $slotSize = if ($Board -eq 'wired') { 1012KB } else { 1MB }
    $magic = if ($Board -eq 'wired') { 'SCF1W550' } else { 'SCF1WIFI' }
    if ($raw.Length -lt 4096 -or $raw.Length -gt $slotSize) { throw "Image outside $Board OTA slot" }
    $length = ($raw.Length + 255) -band -256
    $payload = [byte[]]::new($length)
    $raw.CopyTo($payload, 0)
    $header = [byte[]]::new(48)
    [Text.Encoding]::ASCII.GetBytes($magic).CopyTo($header, 0)
    [BitConverter]::GetBytes([uint32]$length).CopyTo($header, 8)
    $header[12] = $Version.Build
    $header[13] = $Version.Minor
    $header[14] = $Version.Major
    [Security.Cryptography.SHA256]::HashData($payload).CopyTo($header, 16)
    $signature = $signer.SignData($header, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
    [IO.File]::WriteAllBytes($OutputPath, [byte[]]($header + $signature + $payload))
} finally { $signer.Dispose() }
