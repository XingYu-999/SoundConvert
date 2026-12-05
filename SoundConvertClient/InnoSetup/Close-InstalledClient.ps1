# Called by Setup after the user approves closing the installed application.
param([Parameter(Mandatory)][string]$ClientPath)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SetupWindow {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, IntPtr className, string title);
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam,
        IntPtr lParam, uint flags, uint timeout, out UIntPtr reply);
}
'@

function Find-ClientWindow($process, [string]$title) {
    # MainWindowHandle excludes hidden windows. The tray client keeps its HWND.
    $window = [IntPtr]::Zero
    do {
        $window = [SetupWindow]::FindWindowEx([IntPtr]::Zero, $window, [IntPtr]::Zero, $title)
        [uint32]$owner = 0
        [void][SetupWindow]::GetWindowThreadProcessId($window, [ref]$owner)
        if ($owner -eq $process.Id) { return $window }
    } while ($window -ne [IntPtr]::Zero)
    return [IntPtr]::Zero
}

function Find-Button($root, [string]$name) {
    $element = [System.Windows.Automation.AutomationElement]
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new($element::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new($element::NameProperty, $name))
    $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

$exitMessage = [SetupWindow]::RegisterWindowMessage('SoundConvertClient.ExitForSetup')
foreach ($client in @(Get-Process -Name SoundConvertClient -ErrorAction SilentlyContinue)) {
    try {
        if ($client.Path -ne $ClientPath) { continue }
        $null = $client.Handle # Keep this PID associated with the verified executable.
        $window = Find-ClientWindow $client 'USB 音频桥接工具'
        for ($attempt = 0; $window -eq [IntPtr]::Zero -and !$client.HasExited -and $attempt -lt 30; $attempt++) {
            Start-Sleep -Milliseconds 100
            $window = Find-ClientWindow $client 'USB 音频桥接工具'
        }
        if ($window -eq [IntPtr]::Zero) { continue }
        [UIntPtr]$reply = [UIntPtr]::Zero
        if (!$exitMessage -or [SetupWindow]::SendMessageTimeout($window, $exitMessage,
            [UIntPtr]::Zero, [IntPtr]::Zero, 2, 2000, [ref]$reply) -eq [IntPtr]::Zero) {
            throw 'The client window is not responding'
        }
        if ($reply.ToUInt64() -eq 1) {
            Write-Output "Client $($client.Id) accepted the setup exit message."
            continue
        }

        # Older releases have no setup message. Invoke their existing Exit
        # command so they can complete hardware operations and stop the engine.
        if (![SetupWindow]::IsWindowVisible($window)) {
            $tray = Find-ClientWindow $client 'USB Audio Bridge tray'
            if ($tray -eq [IntPtr]::Zero) { throw 'Legacy tray window unavailable' }
            # WindowsTrayIcon's NOTIFYICON_VERSION_4 callback: icon 1, NIN_SELECT.
            [void][SetupWindow]::SendMessageTimeout($tray, 0x8001, [UIntPtr]::Zero,
                [IntPtr]0x10400, 2, 2000, [ref]$reply)
            for ($attempt = 0; $attempt -lt 20 -and ![SetupWindow]::IsWindowVisible($window); $attempt++) {
                Start-Sleep -Milliseconds 100
            }
        }
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($window)
        $exitButton = Find-Button $root '退出应用'
        if (!$exitButton) {
            $settings = Find-Button $root '设置'
            if (!$settings) { throw 'Settings button unavailable' }
            $settings.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            for ($attempt = 0; $attempt -lt 20 -and !$exitButton; $attempt++) {
                Start-Sleep -Milliseconds 100
                $exitButton = Find-Button $root '退出应用'
            }
        }
        if (!$exitButton) { throw 'Exit button unavailable' }
        $exitButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Write-Output "Invoked the Exit command of legacy client $($client.Id)."
    } catch {
        if (!$client.HasExited) { throw }
    } finally {
        $client.Dispose()
    }
}
