param([string]$Compiler,[string]$Board,[string]$PicoSdk,[string]$Output)
$ErrorActionPreference='Stop'
$codec = Join-Path $PicoSdk 'lib/btstack/3rd-party/bluedroid'
$sources = Get-ChildItem "$codec/encoder/srce/*.c","$codec/decoder/srce/*.c" | Select-Object -ExpandProperty FullName
$exe = Join-Path $Output 'sbc_vectors.exe'
& $Compiler /nologo /std:c11 /O2 "/I$Board" "/I$Board/usb" "/I$PSScriptRoot/.." "/I$codec/encoder/include" "/I$codec/decoder/include" "$PSScriptRoot/sbc_vectors.c" "$PSScriptRoot/../uab_sbc.c" "$Board/uab_audio_packet.c" @sources "/Fe:$exe" "/Fo:$Output/"
if ($LASTEXITCODE) { throw 'SBC vector build failed' }
& $exe (Join-Path $Output 'sbc-vectors.bin')
if ($LASTEXITCODE) { throw 'SBC packet or reference decoder check failed' }
