<#
Scans a page into NAPS2, opening NAPS2 first if it is not running. Meant for a scanner button.
- NAPS2 open: brings its window to the front and presses its "Scan with default profile" shortcut, so the page
  lands in the running session. The keys are only sent once NAPS2 is verified to be in front.
- NAPS2 not open: starts NAPS2 in button mode (/StiDevice:...), which scans with the default profile and shows
  the pages in its window.
Example for a scanner button (run without scanning first):
  powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "<path>\naps2-scan.ps1" {device}
Parameters: the device is "/StiDevice:<id>" (as Windows passes it) or a raw id; without it the scanner's default
id is used. -Shortcut is a SendKeys code (^ = Ctrl, % = Alt, + = Shift; default ^{ENTER} = Ctrl+Enter).
Log: %LOCALAPPDATA%\hpscan\naps2-scan.log
#>
# No positional binding: the device id arrives as a bare argument and must never end up in -Shortcut.
[CmdletBinding(PositionalBinding = $false)]
param(
    [string] $Shortcut = '^{ENTER}',
    [Parameter(ValueFromRemainingArguments = $true)] $Device
)

# NAPS2 9 (classic install); 8.6.1 crashed after every PDF export or scan on this PC (internal .NET error).
$naps2 = @("$env:ProgramFiles\NAPS2\NAPS2.exe", (Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\NAPS2_Alias.exe')) |
    Where-Object { Test-Path $_ } | Select-Object -First 1
$log = Join-Path $env:LOCALAPPDATA 'hpscan\naps2-scan.log'
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
function Write-Log($m) { "$(Get-Date -Format s) $m" | Add-Content $log }

$dev = @($Device) | Where-Object { $_ -like '/StiDevice:*' } | Select-Object -First 1
if (-not $dev) {
    $raw = @($Device) | Where-Object { $_ -like '{*}*' } | Select-Object -First 1
    $dev = if ($raw) { "/StiDevice:$raw" } else { '/StiDevice:{6BDD1FC6-810F-11D0-BEC7-08002BE2092F}\0000' }
}

Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Fg {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  public static uint ForegroundPid() { uint p; GetWindowThreadProcessId(GetForegroundWindow(), out p); return p; }
}
'@

$app = Get-Process NAPS2 -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if ($app) {
    $h = $app.MainWindowHandle
    if ([Fg]::IsIconic($h)) { [void][Fg]::ShowWindow($h, 9) }        # restore if minimised
    [Fg]::keybd_event(0x12, 0, 0, [UIntPtr]::Zero); [Fg]::keybd_event(0x12, 0, 2, [UIntPtr]::Zero)  # Alt tap: lets us take the foreground
    [void][Fg]::SetForegroundWindow($h)
    $shell = New-Object -ComObject WScript.Shell
    for ($i = 0; $i -lt 10 -and [Fg]::ForegroundPid() -ne $app.Id; $i++) { [void]$shell.AppActivate($app.Id); Start-Sleep -Milliseconds 150 }
    if ([Fg]::ForegroundPid() -eq $app.Id) {
        $shell.SendKeys($Shortcut)
        Write-Log "sent $Shortcut to running NAPS2 (pid $($app.Id))"
        exit 0
    }
    # Never type into another window: fall through and let NAPS2 handle it as a button start instead.
    Write-Log "could not bring NAPS2 (pid $($app.Id)) to the front; starting NAPS2 in button mode"
}
if (-not $naps2) { Write-Log 'NAPS2 not found'; exit 1 }
Start-Process $naps2 -ArgumentList $dev
Write-Log "started NAPS2 $dev"
