param($Compiler, $Board, $PicoSdk, $Output, $OtaBuild, $VersionFile, $Package)
$ErrorActionPreference = 'Stop'
$mbed = Join-Path $PicoSdk 'lib/mbedtls'
$ecc = Join-Path $PicoSdk 'lib/btstack/3rd-party/micro-ecc'
$exe = Join-Path $output 'ota_host_test.exe'
$v = [version](Get-Content (Join-Path $board $VersionFile) -Raw).Trim()
foreach($testPatch in @($v.Build,($v.Build+1))){
    & $compiler /nologo /std:c11 /experimental:c11atomics /DNO_PICO_PLATFORM /DUAB_USB_ONLY=0 "/DUAB_VERSION_MAJOR=$($v.Major)" "/DUAB_VERSION_MINOR=$($v.Minor)" "/DUAB_VERSION_PATCH=$testPatch" /DENABLE_MICRO_ECC_ECDSA /DENABLE_MICO_ECC_ECDSA '/DMBEDTLS_CONFIG_FILE="uab_mbedtls_config.h"' /I "$PSScriptRoot/ota_stubs" /I $Board /I $OtaBuild /I $ecc /I "$mbed/include" /I "$mbed/library" /I "$PicoSdk/src/common/boot_picobin_headers/include" /I "$PicoSdk/src/common/boot_picoboot_headers/include" /I "$PicoSdk/src/rp2_common/boot_bootrom_headers/include" "$PSScriptRoot/ota_host_test.c" "$Board/uab_crypto.c" "$ecc/uECC.c" "$mbed/library/sha256.c" "$mbed/library/constant_time.c" "$mbed/library/platform_util.c" "/Fe:$exe" "/Fo:$output/"
    if ($LASTEXITCODE) { throw 'OTA host test compilation failed' }
    $caseArgs=@()
    if($testPatch -ne $v.Build){$caseArgs+='--restore'}
    & $exe (Join-Path $OtaBuild $Package) @caseArgs
    if ($LASTEXITCODE) { throw 'OTA signed package/flash simulation failed' }
}
