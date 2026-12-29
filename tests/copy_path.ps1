# The path of a file is copied with a real mouse: chosen on the map, then over other blocks to the button below.
# tests/copy_path.ps1 <BusySunflower.exe>. Takes the mouse and the clipboard for some seconds, so it is for a disposable Windows.
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS -and $env:USERNAME -ne 'WDAGUtilityAccount') { throw 'This test takes the mouse and the clipboard. Run it on GitHub or in Windows Sandbox.' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type -Namespace Test -Name Mouse -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(int flags, int x, int y, int data, IntPtr more);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
'@
[void][Test.Mouse]::SetProcessDPIAware()
function Check($Condition, $What) { if (-not $Condition) { throw "FAILED: $What" }; Write-Host "ok  $What" }
function Move-To($X, $Y) {
    # Step by step, as a hand does it: every block on the way sees the mouse.
    $from = [Windows.Forms.Cursor]::Position
    foreach ($i in 1..40) { [void][Test.Mouse]::SetCursorPos($from.X + ($X - $from.X) * $i / 40, $from.Y + ($Y - $from.Y) * $i / 40); Start-Sleep -Milliseconds 15 }
    Start-Sleep -Milliseconds 300
}
function Click([switch]$Right) {
    $down, $up = if ($Right) { 8, 16 } else { 2, 4 }
    [Test.Mouse]::mouse_event($down, 0, 0, 0, 0); Start-Sleep -Milliseconds 60
    [Test.Mouse]::mouse_event($up, 0, 0, 0, 0); Start-Sleep -Milliseconds 600
}
function Find($Name, $Type) {
    $all = New-Object Windows.Automation.AndCondition(
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)),
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $Name)),
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, $Type)))
    foreach ($i in 1..40) {
        $found = [Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Descendants, $all)
        if ($found) { return $found.Current.BoundingRectangle }
        Start-Sleep -Milliseconds 250
    }
    throw "FAILED: not on the screen: $Name"
}
function Take { $text = [Windows.Forms.Clipboard]::GetText(); [Windows.Forms.Clipboard]::Clear(); $text }

$data = Join-Path ([IO.Path]::GetTempPath()) ('busy-sunflower-' + [guid]::NewGuid().ToString('N'))
$demo = "$data\DiskSpaceMonitor\demo"
[void](New-Item $demo -ItemType Directory)
[IO.File]::WriteAllText("$demo\settings.json", '{"Language":"English","Hints":false,"CheckUpdates":false}')
$usual = $env:LOCALAPPDATA
$env:LOCALAPPDATA = $data
$process = Start-Process $Exe '--demo' -PassThru
$env:LOCALAPPDATA = $usual
try {
    $button = [Windows.Automation.ControlType]::Button
    $copy = Find 'Copy the path' $button
    Start-Sleep 2
    $process.Refresh()
    [void][Test.Mouse]::SetForegroundWindow($process.MainWindowHandle)
    $list = Find 'By folder' ([Windows.Automation.ControlType]::RadioButton)
    # In the upper left the largest files lie. The point itself is of no matter: all ways must give the same path.
    $x, $y = ($copy.X + 260), ($list.Y - 160)
    Take | Out-Null
    Move-To $x $y
    [Windows.Forms.SendKeys]::SendWait('^c'); Start-Sleep -Milliseconds 500
    $file = Take
    Check ($file -match '^C:\\.+\\.+') "Ctrl+C copies what the mouse points at: $file"
    Start-Sleep 2
    Click -Right
    $line = Find 'Copy the path' ([Windows.Automation.ControlType]::MenuItem)
    Move-To ($line.X + $line.Width / 2) ($line.Y + $line.Height / 2)
    Click
    Check ((Take) -eq $file) 'the menu at the mouse copies the same path'
    Start-Sleep 2
    Move-To $x $y
    Click -Right
    [Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep -Milliseconds 500
    Move-To ($copy.X + $copy.Width / 2) ($copy.Y + $copy.Height / 2)
    Click
    Check ((Take) -eq $file) 'chosen, it stays on the way over other blocks to the button'
}
finally {
    if (-not $process.HasExited) { $process.Kill() }
    Start-Sleep 1
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}
