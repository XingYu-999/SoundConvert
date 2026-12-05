[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Image,
    [Parameter(Mandatory)][string]$Drive,
    [Parameter(Mandatory)][ValidateSet('RP2350B-Plus-W')][string]$BoardModel,
    [Parameter(Mandatory)][switch]$ConfirmPhysicalBoard,
    [string]$Python='python'
)
$ErrorActionPreference='Stop'
if(!$ConfirmPhysicalBoard){throw 'ConfirmPhysicalBoard is required: ROM identifies the chip, not the PCB model.'}
$imagePath=[IO.Path]::GetFullPath($Image)
$root=[IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Drive))
if([IO.Path]::GetFullPath($Drive).TrimEnd('\') -ne $root.TrimEnd('\')){throw 'Drive must be an explicit drive root, e.g. E:\'}
$infoPath=Join-Path $root 'INFO_UF2.TXT'
if(!(Test-Path -LiteralPath $infoPath)){throw 'Selected drive has no INFO_UF2.TXT'}
$info=Get-Content -LiteralPath $infoPath -Raw
if($info -notmatch '(?im)^Board-ID:\s*RaspberryPi-RP2350\b'){throw 'Selected volume is not an RP2350 ROM drive'}
$volume=Get-Volume -DriveLetter $root.Substring(0,1)
$source=[IO.File]::Open($imagePath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try{
    # Hold a read-only shared handle throughout validation and transfer: source cannot change.
    & $Python (Join-Path $PSScriptRoot 'check_firmware.py') --image $imagePath --board-model $BoardModel
    if($LASTEXITCODE){throw 'Wireless board image validation failed'}
    $manifest=Get-Content -LiteralPath "$imagePath.manifest.json" -Raw | ConvertFrom-Json
    if($manifest.board_model -ne $BoardModel -or $manifest.flash_bytes -ne 16777216 -or $manifest.sha256 -ne (Get-FileHash -LiteralPath $imagePath -Algorithm SHA256).Hash.ToLowerInvariant()){throw 'Board manifest or image SHA256 does not match'}
    $currentVolume=Get-Volume -DriveLetter $root.Substring(0,1)
    if($currentVolume.UniqueId -ne $volume.UniqueId -or (Get-Content -LiteralPath $infoPath -Raw) -ne $info){throw 'Selected ROM volume changed; select the physical target again'}
    $target=[IO.File]::Open((Join-Path $root 'SoundConvertBoardWireless.uf2'),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{$source.CopyTo($target);$target.Flush()}finally{$target.Dispose()}
}finally{$source.Dispose()}
Write-Output 'UF2 transfer completed. This does not establish flash readback, boot, Wi-Fi or audio acceptance.'
