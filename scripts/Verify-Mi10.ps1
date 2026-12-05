#requires -Version 5.1
<#
.SYNOPSIS
构建 Android 开发预览，并可在明确选中的 Xiaomi Mi 10 上执行真机测试。
.DESCRIPTION
默认等同于 -BuildOnly。-RunDevice 会安装/更新开发包和测试包，只读确认本开发包的
麦克风未授权，以满足启动权限测试前提，再执行 instrumentation。不会连接或改写板卡。
所有环境变量调整仅作用于当前进程，并在结束时恢复。任何必要步骤失败均返回非零。
#>
[CmdletBinding(DefaultParameterSetName = 'BuildOnly')]
param(
    [Parameter(ParameterSetName = 'BuildOnly')]
    [switch]$BuildOnly,
    [Parameter(Mandatory = $true, ParameterSetName = 'RunDevice')]
    [switch]$RunDevice,
    [Parameter(ParameterSetName = 'RunDevice')]
    [string]$Serial,
    [string]$AndroidSdkRoot,
    [string]$JavaHome,
    [string]$OutputDirectory,
    [ValidateRange(30, 7200)]
    [int]$BuildTimeoutSeconds = 900,
    [ValidateRange(30, 1800)]
    [int]$DeviceTestTimeoutSeconds = 240
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$androidRoot = Join-Path $repoRoot 'SoundConvertClientAndroid'
$wrapper = Join-Path $androidRoot 'gradlew.bat'
$packageName = 'com.example.soundconvertclient'
$testPackageName = $packageName + '.test'
$selectedSerial = $null
$adb = $null
$steps = New-Object 'System.Collections.Generic.List[object]'
$savedEnvironment = @{}
foreach ($name in @('JAVA_HOME', 'ANDROID_HOME', 'ANDROID_SDK_ROOT', 'ANDROID_SERIAL', 'PATH')) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $repoRoot ('artifacts/android-mi10/verification/' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
}
$runDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $runDirectory) {
    throw "证据目录已存在，请指定一个新的目录：$runDirectory"
}
$null = New-Item -ItemType Directory -Path $runDirectory -Force
$summary = [ordered]@{
    started = (Get-Date).ToString('o')
    mode = $(if ($RunDevice) { 'RunDevice' } else { 'BuildOnly' })
    status = 'RUNNING'
    evidence = $runDirectory
    note = '本机替身与 UI 测试不能替代板卡物理音频、Host 录音、延迟或长时验收。'
}
$runStarted = Get-Date

function Quote-NativeArgument {
    param([string]$Value)
    $result = '"'
    $slashes = 0
    foreach ($character in $Value.ToCharArray()) {
        if ($character -eq [char]92) { $slashes++; continue }
        if ($character -eq [char]34) {
            $result += ('\' * (2 * $slashes + 1)) + '"'
        } else {
            $result += ('\' * $slashes) + $character
        }
        $slashes = 0
    }
    return $result + ('\' * (2 * $slashes)) + '"'
}

function Invoke-Step {
    param(
        [string]$Name,
        [string]$FilePath,
        [string[]]$Arguments = @(),
        [int]$TimeoutSeconds = 60,
        [switch]$AllowFailure
    )
    if (-not (Test-Path -LiteralPath $FilePath -PathType Leaf)) { throw "命令不存在：$FilePath" }
    $stepIndex = $steps.Count + 1
    $logPath = Join-Path $runDirectory ('{0:D2}-{1}.log' -f $stepIndex, $Name)
    $record = [ordered]@{
        name = $Name
        command = $FilePath
        arguments = $Arguments
        started = (Get-Date).ToString('o')
        timeoutSeconds = $TimeoutSeconds
        log = $logPath
    }
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.WorkingDirectory = $androidRoot
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    if ([IO.Path]::GetExtension($FilePath) -ieq '.bat') {
        # Wrapper 参数全部由脚本固定生成，不拼接用户输入到 cmd 命令中。
        if (@($Arguments | Where-Object { $_ -notmatch '^[a-zA-Z0-9_:.=,/-]+$' }).Count -gt 0) {
            throw 'Gradle 参数包含未支持字符。'
        }
        $startInfo.FileName = $env:ComSpec
        $startInfo.Arguments = '/d /s /c ""' + $FilePath + '" ' + ($Arguments -join ' ') + '"'
    } else {
        $startInfo.FileName = $FilePath
        $startInfo.Arguments = (($Arguments | ForEach-Object { Quote-NativeArgument $_ }) -join ' ')
    }
    Write-Host ('[{0}] {1}' -f (Get-Date -Format 'HH:mm:ss'), $Name)
    $encoding = New-Object System.Text.UTF8Encoding($false)
    $writer = New-Object System.IO.StreamWriter($logPath, $false, $encoding)
    $writer.AutoFlush = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $timedOut = $false
    try {
        $null = $process.Start()
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        $stdout = $process.StandardOutput.ReadLineAsync()
        $stderr = $process.StandardError.ReadLineAsync()
        while ($null -ne $stdout -or $null -ne $stderr -or -not $process.HasExited) {
            foreach ($streamName in @('stdout', 'stderr')) {
                $pending = Get-Variable -Name $streamName -ValueOnly
                if ($null -ne $pending -and $pending.IsCompleted) {
                    $line = $pending.GetAwaiter().GetResult()
                    if ($null -eq $line) {
                        Set-Variable -Name $streamName -Value $null
                    } else {
                        $lines.Add($line)
                        $writer.WriteLine($line)
                        Write-Host $line
                        $reader = $(if ($streamName -eq 'stdout') { $process.StandardOutput } else { $process.StandardError })
                        Set-Variable -Name $streamName -Value ($reader.ReadLineAsync())
                    }
                }
            }
            if (-not $process.HasExited -and [DateTime]::UtcNow -gt $deadline) {
                $timedOut = $true
                $writer.WriteLine("TIMEOUT after $TimeoutSeconds seconds; terminating only this command process tree.")
                # 限定为本脚本刚启动的进程树；不结束全局 adb server 或其他 Gradle。
                try {
                    $treeKill = $process.GetType().GetMethod('Kill', [type[]]@([bool]))
                    if ($null -ne $treeKill) {
                        $process.Kill($true)
                    } else {
                        # Windows PowerShell 5.1 的 .NET 没有 Kill(bool) 重载。
                        $killInfo = New-Object System.Diagnostics.ProcessStartInfo
                        $killInfo.FileName = Join-Path $env:SystemRoot 'System32/taskkill.exe'
                        $killInfo.Arguments = '/PID ' + $process.Id + ' /T /F'
                        $killInfo.UseShellExecute = $false
                        $killInfo.CreateNoWindow = $true
                        $killer = [Diagnostics.Process]::Start($killInfo)
                        $null = $killer.WaitForExit(10000)
                        $killer.Dispose()
                    }
                    if (-not $process.WaitForExit(5000)) { $process.Kill() }
                } catch {
                    $record.cleanupError = $_.Exception.Message
                    $writer.WriteLine('进程清理异常：' + $_.Exception.Message)
                }
                break
            }
            [Threading.Thread]::Sleep(20)
        }
        if (-not $timedOut) { $process.WaitForExit() }
        $record.exitCode = $(if ($timedOut) { 124 } else { $process.ExitCode })
        $record.timedOut = $timedOut
    } finally {
        $record.finished = (Get-Date).ToString('o')
        $writer.Dispose()
        $process.Dispose()
        $steps.Add([pscustomobject]$record)
        $steps | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $runDirectory 'steps.json') -Encoding UTF8
    }
    if ($record.exitCode -ne 0 -and -not $AllowFailure) {
        throw "$Name 失败，退出码 $($record.exitCode)。请查看 $logPath"
    }
    return [pscustomobject]@{ ExitCode = $record.exitCode; Output = $lines.ToArray(); TimedOut = $timedOut }
}

function Invoke-Gradle {
    param([string]$Name, [string[]]$Tasks, [int]$TimeoutSeconds = $BuildTimeoutSeconds, [switch]$AllowFailure)
    Invoke-Step -Name $Name -FilePath $wrapper -Arguments (@('--no-daemon', '--console=plain') + $Tasks) -TimeoutSeconds $TimeoutSeconds -AllowFailure:$AllowFailure
}

function Invoke-Adb {
    param([string]$Name, [string[]]$Arguments, [int]$TimeoutSeconds = 30, [switch]$AllowFailure)
    if (-not $selectedSerial) { throw '尚未核实 Mi 10，禁止执行设备命令。' }
    Invoke-Step -Name $Name -FilePath $adb -Arguments (@('-s', $selectedSerial) + $Arguments) -TimeoutSeconds $TimeoutSeconds -AllowFailure:$AllowFailure
}

function Read-InstrumentationResult {
    param([string[]]$Lines)
    $cases = New-Object 'System.Collections.Generic.List[object]'
    $problems = New-Object 'System.Collections.Generic.List[string]'
    $active = @{}
    $seen = @{}
    $bundle = @{}
    $announced = 0
    $finalCount = 0
    $okCount = 0
    $runnerCode = $null
    foreach ($line in $Lines) {
        if ($line -match '^INSTRUMENTATION_STATUS: ([^=]+)=(.*)$') {
            $bundle[$Matches[1]] = $Matches[2]
        } elseif ($line -match '^INSTRUMENTATION_STATUS_CODE:\s*(-?\d+)\s*$') {
            $statusCode = [int]$Matches[1]
            if ($bundle.ContainsKey('numtests')) {
                $number = 0
                if (-not [int]::TryParse($bundle['numtests'], [ref]$number) -or $number -le 0) {
                    $problems.Add('numtests 缺少有效正整数。')
                } elseif ($announced -ne 0 -and $announced -ne $number) {
                    $problems.Add('numtests 在同一次运行中发生变化。')
                } else { $announced = $number }
            }
            if (-not $bundle.ContainsKey('class') -or -not $bundle.ContainsKey('test') -or [string]::IsNullOrWhiteSpace($bundle['class']) -or [string]::IsNullOrWhiteSpace($bundle['test'])) {
                $problems.Add("STATUS_CODE=$statusCode 缺少 class/test 标识。")
                $bundle = @{}
                continue
            }
            $key = $bundle['class'] + '#' + $bundle['test']
            if ($statusCode -eq 1) {
                if ($seen.ContainsKey($key)) {
                    $problems.Add("测试重复开始：$key")
                } else {
                    $case = [pscustomobject]@{ ClassName = $bundle['class']; Name = $bundle['test']; Status = 'RUNNING'; Message = '' }
                    $cases.Add($case)
                    $seen[$key] = $case
                    $active[$key] = $case
                }
            } else {
                if (-not $active.ContainsKey($key)) {
                    $problems.Add("测试结束但未见对应开始：$key")
                } else {
                    $case = $active[$key]
                    $active.Remove($key)
                    if ($statusCode -eq 0) {
                        $case.Status = 'PASS'
                    } elseif ($statusCode -in @(-3, -4)) {
                        $case.Status = 'SKIPPED'
                        $case.Message = "instrumentation STATUS_CODE=$statusCode"
                    } else {
                        $case.Status = 'FAIL'
                        $case.Message = "instrumentation STATUS_CODE=$statusCode"
                    }
                    if ($bundle.ContainsKey('stack')) { $case.Message += "`n" + $bundle['stack'] }
                    if ($case.Status -ne 'PASS') { $problems.Add("测试未通过：$key ($($case.Status))") }
                }
            }
            $bundle = @{}
        } elseif ($line -match '^\s*OK \((\d+) tests?\)\s*$') {
            $okCount++
            $finalCount = [int]$Matches[1]
        } elseif ($line -match '^INSTRUMENTATION_CODE:\s*(-?\d+)\s*$') {
            if ($null -ne $runnerCode) { $problems.Add('出现重复的 INSTRUMENTATION_CODE。') }
            $runnerCode = [int]$Matches[1]
        } elseif ($line -match '^INSTRUMENTATION_FAILED:|^FAILURES!!!|^INSTRUMENTATION_RESULT: (shortMsg|longMsg)=') {
            $problems.Add($line)
        }
    }
    foreach ($entry in $active.Values) {
        $entry.Status = 'ERROR'
        $entry.Message = '已开始但未收到结束状态，可能超时或 runner 中止。'
        $problems.Add("测试未结束：$($entry.ClassName)#$($entry.Name)")
    }
    if ($bundle.Count -gt 0) { $problems.Add('存在没有 STATUS_CODE 的未结束状态块。') }
    if ($okCount -ne 1) { $problems.Add('必须且只能出现一次最终 OK (N tests)。') }
    if ($null -eq $runnerCode -or $runnerCode -ne -1) { $problems.Add('未取得 runner 成功终止码 INSTRUMENTATION_CODE: -1。') }
    if ($announced -le 0 -or $finalCount -ne $announced -or $cases.Count -ne $announced) {
        $problems.Add("测试数量不一致：numtests=$announced，最终OK=$finalCount，实际case=$($cases.Count)。")
    }
    foreach ($requiredClass in @('NavigationTest', 'AudioLoopbackTest')) {
        if (@($cases | Where-Object { $_.ClassName -match ('(^|\.)' + $requiredClass + '$') }).Count -eq 0) {
            $problems.Add("缺少本次 $requiredClass 的运行记录。")
        }
    }
    return [pscustomobject]@{
        Passed = ($problems.Count -eq 0)
        Tests = $cases.Count
        AnnouncedTests = $announced
        FinalTests = $finalCount
        Cases = $cases.ToArray()
        Errors = $problems.ToArray()
    }
}

function Write-InstrumentationReport {
    param([object]$Result, [string]$Path, [string]$DeviceSerial, [datetime]$Started)
    $document = New-Object System.Xml.XmlDocument
    $null = $document.AppendChild($document.CreateXmlDeclaration('1.0', 'utf-8', $null))
    $suite = $document.CreateElement('testsuite')
    $suite.SetAttribute('name', 'Mi10Instrumentation')
    $suite.SetAttribute('timestamp', $Started.ToString('o'))
    $suite.SetAttribute('tests', [string]($Result.Tests + $(if ($Result.Errors.Count -gt 0) { 1 } else { 0 })))
    $suite.SetAttribute('failures', [string]@($Result.Cases | Where-Object { $_.Status -eq 'FAIL' }).Count)
    $suite.SetAttribute('errors', [string](@($Result.Cases | Where-Object { $_.Status -eq 'ERROR' }).Count + $(if ($Result.Errors.Count -gt 0) { 1 } else { 0 })))
    $suite.SetAttribute('skipped', [string]@($Result.Cases | Where-Object { $_.Status -eq 'SKIPPED' }).Count)
    $suite.SetAttribute('time', [string][Math]::Max(0, ((Get-Date) - $Started).TotalSeconds))
    $properties = $document.CreateElement('properties')
    $serialProperty = $document.CreateElement('property')
    $serialProperty.SetAttribute('name', 'adb.serial')
    $serialProperty.SetAttribute('value', $DeviceSerial)
    $null = $properties.AppendChild($serialProperty)
    $null = $suite.AppendChild($properties)
    foreach ($case in $Result.Cases) {
        $node = $document.CreateElement('testcase')
        $node.SetAttribute('classname', $case.ClassName)
        $node.SetAttribute('name', $case.Name)
        $node.SetAttribute('time', '0')
        if ($case.Status -ne 'PASS') {
            $kind = $(switch ($case.Status) { 'SKIPPED' { 'skipped' }; 'FAIL' { 'failure' }; default { 'error' } })
            $errorNode = $document.CreateElement($kind)
            $errorNode.SetAttribute('message', $case.Message)
            $errorNode.InnerText = $case.Message
            $null = $node.AppendChild($errorNode)
        }
        $null = $suite.AppendChild($node)
    }
    if ($Result.Errors.Count -gt 0) {
        $validation = $document.CreateElement('testcase')
        $validation.SetAttribute('classname', 'instrumentation.runner')
        $validation.SetAttribute('name', 'complete-run-validation')
        $errorNode = $document.CreateElement('error')
        $errorNode.SetAttribute('message', '运行结果不满足完整通过条件。')
        $errorNode.InnerText = $Result.Errors -join "`n"
        $null = $validation.AppendChild($errorNode)
        $null = $suite.AppendChild($validation)
    }
    $null = $document.AppendChild($suite)
    $settings = New-Object System.Xml.XmlWriterSettings
    $settings.Indent = $true
    $settings.Encoding = New-Object System.Text.UTF8Encoding($false)
    $writer = [Xml.XmlWriter]::Create($Path, $settings)
    try { $document.Save($writer) } finally { $writer.Dispose() }
}

function Copy-Reports {
    $reportRoot = Join-Path $runDirectory 'reports'
    $null = New-Item -ItemType Directory -Path $reportRoot -Force
    $sources = @()
    foreach ($relative in @('app/build/test-results/testDebugUnitTest', 'app/build/reports/lint-results-debug.html', 'app/build/reports/lint-results-debug.xml')) {
        $source = Join-Path $androidRoot $relative
        if (Test-Path -LiteralPath $source) {
            $destination = Join-Path $reportRoot ($relative -replace '/', '_')
            Copy-Item -LiteralPath $source -Destination $destination -Recurse
            $sources += [ordered]@{ source = $source; modified = (Get-Item -LiteralPath $source).LastWriteTime.ToString('o') }
        }
    }
    ConvertTo-Json -InputObject $sources -Depth 4 | Set-Content -LiteralPath (Join-Path $reportRoot 'source-timestamps.json') -Encoding UTF8
    $hashes = @()
    foreach ($relative in @('app/build/outputs/apk/debug/app-debug.apk', 'app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk')) {
        $source = Join-Path $androidRoot $relative
        if (Test-Path -LiteralPath $source -PathType Leaf) {
            $item = Get-Item -LiteralPath $source
            $hashes += [ordered]@{ path = $item.FullName; bytes = $item.Length; modified = $item.LastWriteTime.ToString('o'); sha256 = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash }
        }
    }
    ConvertTo-Json -InputObject $hashes -Depth 4 | Set-Content -LiteralPath (Join-Path $runDirectory 'apk-sha256.json') -Encoding UTF8
}

$exitCode = 1
try {
    if (-not (Test-Path -LiteralPath $wrapper -PathType Leaf)) { throw "未找到工程 Wrapper：$wrapper" }
    if (-not $JavaHome) {
        $studioJbr = Join-Path $env:ProgramFiles 'Android/Android Studio/jbr'
        if (Test-Path -LiteralPath (Join-Path $studioJbr 'bin/java.exe')) { $JavaHome = $studioJbr }
        elseif ($env:JAVA_HOME) { $JavaHome = $env:JAVA_HOME.Trim('"') }
        else { throw '请安装 Android Studio JBR 25 或用 -JavaHome 明确指定。' }
    }
    $JavaHome = [IO.Path]::GetFullPath($JavaHome)
    if (-not $AndroidSdkRoot) {
        # Match Android Studio/Gradle: the checkout's local.properties wins over stale machine variables.
        $localProperties = Join-Path $androidRoot 'local.properties'
        if (Test-Path -LiteralPath $localProperties) {
            $sdkLine = Get-Content -LiteralPath $localProperties | Where-Object { $_ -match '^sdk\.dir=' } | Select-Object -First 1
            if ($sdkLine) { $AndroidSdkRoot = $sdkLine.Substring(8).Replace('\:', ':').Replace('\\', '\') }
        }
        if (-not $AndroidSdkRoot -and $env:ANDROID_SDK_ROOT) { $AndroidSdkRoot = $env:ANDROID_SDK_ROOT.Trim('"') }
        if (-not $AndroidSdkRoot -and $env:ANDROID_HOME) { $AndroidSdkRoot = $env:ANDROID_HOME.Trim('"') }
    }
    if (-not $AndroidSdkRoot) { throw '请配置 local.properties 的 sdk.dir，或用 -AndroidSdkRoot 指定 SDK。' }
    $AndroidSdkRoot = [IO.Path]::GetFullPath($AndroidSdkRoot)
    if (-not (Test-Path -LiteralPath $AndroidSdkRoot -PathType Container)) { throw "SDK 目录不存在：$AndroidSdkRoot" }
    $env:JAVA_HOME = $JavaHome
    $env:ANDROID_HOME = $AndroidSdkRoot
    $env:ANDROID_SDK_ROOT = $AndroidSdkRoot
    $cleanPath = @($env:PATH -split ';' | ForEach-Object { $_.Trim().Trim('"') } | Where-Object { $_ })
    $env:PATH = (Join-Path $JavaHome 'bin') + ';' + ($cleanPath -join ';')
    $summary.javaHome = $JavaHome
    $summary.androidSdkRoot = $AndroidSdkRoot
    $null = Invoke-Step -Name 'java-version' -FilePath (Join-Path $JavaHome 'bin/java.exe') -Arguments @('-version')
    $null = Invoke-Gradle -Name 'assemble-debug' -Tasks @(':app:assembleDebug')
    $null = Invoke-Gradle -Name 'unit-tests' -Tasks @(':app:testDebugUnitTest')
    $null = Invoke-Gradle -Name 'lint-debug' -Tasks @(':app:lintDebug')

    if ($RunDevice) {
        $adb = Join-Path $AndroidSdkRoot 'platform-tools/adb.exe'
        $null = Invoke-Gradle -Name 'assemble-android-test' -Tasks @(':app:assembleDebugAndroidTest')
        $inventory = Invoke-Step -Name 'adb-devices' -FilePath $adb -Arguments @('devices', '-l')
        $online = @($inventory.Output | ForEach-Object { if ($_ -match '^(\S+)\s+device(?:\s|$)') { $Matches[1] } })
        if ($Serial) {
            if ($Serial -notin $online) { throw '指定设备未在线或尚未授权 USB 调试，请核对 adb-devices 日志。' }
            $candidates = @($Serial)
        } else { $candidates = $online }
        $mi10 = @()
        foreach ($candidate in $candidates) {
            $modelResult = Invoke-Step -Name ('device-model-' + ($mi10.Count + 1)) -FilePath $adb -Arguments @('-s', $candidate, 'shell', 'getprop', 'ro.product.model')
            $model = ($modelResult.Output -join '').Trim()
            if (($model -replace '[\s_]', '') -ieq 'Mi10') { $mi10 += $candidate }
        }
        if ($mi10.Count -eq 0) { throw '未找到在线 Xiaomi Mi 10。脚本不会安装到其他机型。' }
        if ($mi10.Count -gt 1) { throw '检测到多台 Mi 10，请用 -Serial 明确指定本次目标。' }
        $selectedSerial = $mi10[0]
        $env:ANDROID_SERIAL = $selectedSerial
        $summary.serial = $selectedSerial
        $device = [ordered]@{ serial = $selectedSerial }
        foreach ($property in @('ro.product.manufacturer', 'ro.product.model', 'ro.build.version.release', 'ro.build.version.sdk', 'ro.build.fingerprint')) {
            $result = Invoke-Adb -Name ($property -replace '\.', '-') -Arguments @('shell', 'getprop', $property)
            $device[$property] = ($result.Output -join "`n").Trim()
        }
        $device.display = (Invoke-Adb -Name 'display-size' -Arguments @('shell', 'wm', 'size')).Output
        $device.density = (Invoke-Adb -Name 'display-density' -Arguments @('shell', 'wm', 'density')).Output
        $device.ipv4 = (Invoke-Adb -Name 'network-ipv4' -Arguments @('shell', 'ip', '-4', 'addr', 'show')).Output
        $device | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $runDirectory 'device.json') -Encoding UTF8
        Write-Host '请保持 Mi 10 解锁，并在手机上允许开发包及测试包的安装提示。'
        # MIUI 拒绝 AGP testengine 默认 -g 授权安装；只安装，不自动授予权限。
        $mainApk = Join-Path $androidRoot 'app/build/outputs/apk/debug/app-debug.apk'
        $testApk = Join-Path $androidRoot 'app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk'
        if (-not (Test-Path -LiteralPath $mainApk -PathType Leaf) -or -not (Test-Path -LiteralPath $testApk -PathType Leaf)) { throw '本次主 APK 或测试 APK 不存在。' }
        $null = Invoke-Adb -Name 'install-debug-mi10' -Arguments @('install', '-r', '-t', $mainApk) -TimeoutSeconds $DeviceTestTimeoutSeconds
        $null = Invoke-Adb -Name 'install-android-test-mi10' -Arguments @('install', '-r', '-t', $testApk) -TimeoutSeconds $DeviceTestTimeoutSeconds
        $null = Invoke-Adb -Name 'stop-app-before-offline-tests' -Arguments @('shell', 'am', 'force-stop', $packageName)
        # 不清空 App 数据；只读核实不会因上次设备记录而自动连接真实板卡。
        $dataDirs = Invoke-Adb -Name 'app-data-directories' -Arguments @('shell', 'run-as', $packageName, 'ls')
        if ((($dataDirs.Output -join "`n") -split '\s+') -contains 'shared_prefs') {
            $prefFiles = Invoke-Adb -Name 'app-preference-files' -Arguments @('shell', 'run-as', $packageName, 'ls', 'shared_prefs')
            if ((($prefFiles.Output -join "`n") -split '\s+') -contains 'bridge.xml') {
                $prefResult = Invoke-Adb -Name 'app-test-preconditions' -Arguments @('shell', 'run-as', $packageName, 'cat', 'shared_prefs/bridge.xml')
                [xml]$preferences = $prefResult.Output -join "`n"
                foreach ($pendingRecord in $preferences.SelectNodes('/map/string[@name="transaction" or @name="transaction_record"]')) {
                    if ($pendingRecord.InnerText.Trim().Length -gt 0) { throw 'App 保留未结束配置事务，请先在 App 查询并处理；脚本不清空恢复记录。' }
                }
                $recentSetting = $preferences.SelectSingleNode('/map/boolean[@name="recent"]')
                $recentEnabled = $null -eq $recentSetting -or $recentSetting.GetAttribute('value') -ne 'false'
                $lastDevice = $preferences.SelectSingleNode('/map/string[@name="last_id"]')
                if ($recentEnabled -and $null -ne $lastDevice -and $lastDevice.InnerText.Trim().Length -gt 0) {
                    throw 'App 已保存最近设备且自动连接开启，请先在设置关闭“打开 App 连接最近设备”，再运行离线真机测试。'
                }
            }
        }
        $permissionState = Invoke-Adb -Name 'microphone-permission-precondition' -Arguments @('shell', 'dumpsys', 'package', $packageName)
        if (($permissionState.Output -join "`n") -notmatch 'android\.permission\.RECORD_AUDIO:\s+granted=false') {
            throw '离线权限测试要求麦克风当前未授权。请在手机应用权限设置关闭本开发包的麦克风后重试；脚本不改写权限。'
        }
        # MIUI 可拦截测试包从后台拉起 Activity；先用正常 shell 启动主程序。
        $null = Invoke-Adb -Name 'prelaunch-app-for-miui' -Arguments @('shell', 'am', 'start', '-W', '-n', "$packageName/.MainActivity")
        Write-Host '如 MIUI 弹出测试包启动主程序的提示，请在手机上允许；超时会保留失败记录。'
        $instrumentationStarted = Get-Date
        $testResult = Invoke-Adb -Name 'instrumentation-mi10' -Arguments @('shell', 'am', 'instrument', '-w', '-r', "$testPackageName/androidx.test.runner.AndroidJUnitRunner") -TimeoutSeconds $DeviceTestTimeoutSeconds -AllowFailure
        $instrumentation = Read-InstrumentationResult -Lines $testResult.Output
        $instrumentation | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $runDirectory 'instrumentation-status.json') -Encoding UTF8
        Write-InstrumentationReport -Result $instrumentation -Path (Join-Path $runDirectory 'instrumentation-results.xml') -DeviceSerial $selectedSerial -Started $instrumentationStarted
        $summary.instrumentationTests = $instrumentation.Tests
        $summary.instrumentationReport = Join-Path $runDirectory 'instrumentation-results.xml'
        if ($testResult.ExitCode -ne 0 -or -not $instrumentation.Passed) {
            $null = Invoke-Adb -Name 'stop-test-after-failure' -Arguments @('shell', 'am', 'force-stop', $testPackageName) -AllowFailure
            $null = Invoke-Adb -Name 'stop-app-after-failure' -Arguments @('shell', 'am', 'force-stop', $packageName) -AllowFailure
            throw "Mi 10 instrumentation 未完整通过，命令退出码 $($testResult.ExitCode)。$($instrumentation.Errors -join ' ')"
        }
        $null = Invoke-Adb -Name 'pull-navigation-screenshots' -Arguments @('pull', "/sdcard/Android/data/$packageName/files/screenshots", (Join-Path $runDirectory 'screenshots')) -AllowFailure
    }
    $summary.status = 'PASS'
    $exitCode = 0
} catch {
    $summary.status = 'FAIL'
    $summary.error = $_.Exception.Message
    Write-Host ('验证失败：' + $_.Exception.Message) -ForegroundColor Red
} finally {
    try {
        try { Copy-Reports } catch { $summary.reportCopyError = $_.Exception.Message; $summary.status = 'FAIL'; $exitCode = 1 }
        $summary.finished = (Get-Date).ToString('o')
        $summary.exitCode = $exitCode
        $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $runDirectory 'summary.json') -Encoding UTF8
    } finally {
        foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
    }
}
Write-Host ('结果：' + $summary.status + '；证据目录：' + $runDirectory)
exit $exitCode
