[CmdletBinding()]
param(
    [string]$PicoSdk="$env:USERPROFILE/.pico-sdk/sdk/2.3.1",
    [string]$Toolchain="$env:USERPROFILE/.pico-sdk/toolchain/15_2_Rel1",
    [string]$Ninja="$env:USERPROFILE/.pico-sdk/ninja/v1.13.2/ninja.exe",
    [string]$Python="python",
    [string]$OtaSigningKey,
    [switch]$UsbOnly,
    [switch]$HostChecks
)
$ErrorActionPreference='Stop'
$board=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$build=Join-Path $board $(if($UsbOnly){'build-usb-only'}else{'build-wireless'})
$keyOption = @()
if ($OtaSigningKey) { $keyOption += "-DUAB_OTA_SIGNING_KEY=$([IO.Path]::GetFullPath($OtaSigningKey))" }
& cmake -S $board -B $build -G Ninja "-DCMAKE_MAKE_PROGRAM=$Ninja" "-DPICO_SDK_PATH=$PicoSdk" "-DPICO_TOOLCHAIN_PATH=$Toolchain" -DCMAKE_BUILD_TYPE=Release "-DUAB_USB_ONLY=$([int][bool]$UsbOnly)" @keyOption
if($LASTEXITCODE){throw 'Wireless configure failed'}
& cmake --build $build --parallel 8
if($LASTEXITCODE){throw 'Wireless firmware build failed'}
& $Python (Join-Path $PSScriptRoot 'check_firmware.py') --build $build
if($LASTEXITCODE){throw 'Wireless ELF/UF2 validation failed'}
if($HostChecks){
    $hostOutput=Join-Path $board 'build/host-checks'
    New-Item -ItemType Directory -Force $hostOutput | Out-Null
    & $Python (Join-Path $board 'tests/check_usb_descriptors.py') (Join-Path $build 'SoundConvertBoardWireless.elf') (Join-Path $hostOutput 'production-descriptor-template.bin')
    if($LASTEXITCODE){throw 'USB template extraction failed'}
    $otaChecks = @{}
    if (!$UsbOnly) { $otaChecks.OtaBuild = $build }
    & (Join-Path $board 'tests/Run-HostChecks.ps1') -PicoSdk $PicoSdk @otaChecks
}
Write-Output "PASS: $build/SoundConvertBoardWireless.uf2 (offline only; no hardware was accessed)"
