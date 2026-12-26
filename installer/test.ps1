# Installs the program, updates it to the next build and removes it, for real. Only for a disposable Windows.
# Nothing is stopped except what this script started.
# -Rest also watches the memory for so many minutes.
param([string]$SetupPath, [string]$NextSetup, [int]$Rest = 0)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (-not $SetupPath) { $SetupPath = "$root\dist\*-setup.exe" }
if (-not $NextSetup) { $NextSetup = "$root\dist\next\*-setup.exe" }
$setup = (Get-Item $SetupPath).FullName
$next = (Get-Item $NextSetup).FullName
function Get-Version($file) { [IO.Path]::GetFileName($file) -replace '^BusySunflower-(.+)-win-x64-setup\.exe$', '$1' }
if ((Get-Version $setup) -eq (Get-Version $next)) { throw 'Two different builds are required' }
if (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{0B6E4D1A-7C35-4F92-A8E4-51D9C27F3B60}_is1') { throw 'The program is installed on this computer. The test would replace it.' }
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Get-ItemProperty $runKey -Name DiskSpaceMonitor -ErrorAction SilentlyContinue) { throw 'Autostart is already taken.' }
$work = Join-Path ([IO.Path]::GetTempPath()) ('busy-sunflower-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $work ((-join [char[]](0x41F, 0x440, 0x43E, 0x432, 0x435, 0x440, 0x43A, 0x430)) + ' 1') # A Russian name with a space.
$exe = "$app\app\BusySunflower.exe"
$snapshot = "$work\running.txt"
$menu = [Environment]::GetFolderPath('Programs')
$names = 'Busy Sunflower', (-join [char[]](0x41F, 0x43E, 0x434, 0x441, 0x43E, 0x43B, 0x43D, 0x443, 0x445)) # The language of Windows decides.
$oldData = $env:LOCALAPPDATA
$env:LOCALAPPDATA = "$work\data"
$demoData = "$env:LOCALAPPDATA\DiskSpaceMonitor\demo"
$window = $worker = $stranger = $receipt = $progress = $null
# With the UTF-8 code page Windows PowerShell starts the input of every program with a byte order mark.
[Console]::InputEncoding = New-Object Text.UTF8Encoding($false)

function Check($Condition, $What) { if (-not $Condition) { throw "FAILED: $What" }; Write-Host "ok  $What" }
function Run($File, $Arguments) {
    # Not -Wait: it would also wait for the program that the installer starts.
    $process = Start-Process $File -ArgumentList $Arguments -PassThru
    $null = $process.Handle # Without it the exit code is lost.
    if (-not $process.WaitForExit(180000)) { throw "$File does not finish" }
    $process.ExitCode
}
function Install($File, $More = @()) { Run $File (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/LOG=`"$work\setup.log`"", "/DIR=`"$app`"") + $More) }
function Guard($More = @()) {
    Run 'powershell.exe' (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$app\installer\processes.ps1`"", '-Root', "`"$app`"", '-Snapshot', "`"$snapshot`"") + $More)
}
function Wait-Window($Process, $What) {
    foreach ($i in 1..80) { $Process.Refresh(); if ($Process.HasExited -or $Process.MainWindowHandle -ne [IntPtr]::Zero) { break }; Start-Sleep -Milliseconds 500 }
    Check (-not $Process.HasExited -and $Process.MainWindowHandle -ne [IntPtr]::Zero) $What
}
# As the cross does. The hint near the clock is a window too, so it gets time to go away.
function Hide-Window($Process) {
    Start-Sleep 3
    $Process.Refresh()
    [void]$Process.CloseMainWindow()
    foreach ($i in 1..20) { Start-Sleep -Milliseconds 500; $Process.Refresh(); if ($Process.HasExited -or $Process.MainWindowHandle -eq [IntPtr]::Zero) { break } }
    Check (-not $Process.HasExited -and $Process.MainWindowHandle -eq [IntPtr]::Zero) 'the cross only hides the window'
}
# Nobody touches the program and its window is hidden: less than 1 % of one core.
function Measure-Rest($Process) {
    Start-Sleep 20 # The first look for a new version is over.
    $Process.Refresh()
    $before = $Process.TotalProcessorTime.TotalMilliseconds
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep 60
    $Process.Refresh()
    $spent = $Process.TotalProcessorTime.TotalMilliseconds - $before
    $share = 100 * $spent / $clock.Elapsed.TotalMilliseconds
    Write-Host ('at rest for a minute: {0:0} ms of the processor, {1:0.000} % of one core' -f $spent, $share)
    Check ($share -lt 1) 'at rest it takes less than 1 % of one core'
    if (-not $Rest) { return }
    $first = $Process.PrivateMemorySize64
    foreach ($minute in 0..$Rest) {
        if ($minute) { Start-Sleep 60; $Process.Refresh() }
        Write-Host ('minute {0}: private {1:0.0} MB, working set {2:0.0} MB' -f $minute, ($Process.PrivateMemorySize64 / 1MB), ($Process.WorkingSet64 / 1MB))
    }
    $growth = 100 * ($Process.PrivateMemorySize64 - $first) / $first
    Write-Host ('growth of private memory: {0:0.0} %' -f $growth)
    Check ($growth -le 10) 'the memory does not grow'
}
# Closing the window only hides it: the program lives near the clock.
function Leave($Process, $What) {
    $leave = [Threading.EventWaitHandle]::OpenExisting("Local\BusySunflower.Exit.$($Process.Id)")
    [void]$leave.Set()
    $leave.Dispose()
    Check ($Process.WaitForExit(15000)) $What
}
function Start-Sunflower { $process = Start-Process $exe '--demo' -PassThru; $null = $process.Handle; Wait-Window $process 'the program is on the screen'; $process }
# As UpdateInstall of the common code does it.
function Start-Worker($Parent) {
    $file = "$work\update.exe"
    Copy-Item -LiteralPath $next -Destination $file -Force
    $start = New-Object Diagnostics.ProcessStartInfo "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $start.Arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$app\installer\update.ps1`""
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $start.RedirectStandardInput = $start.RedirectStandardOutput = $true
    $values = @{ FILE = $file; HASH = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash; ROOT = $app; PARENT = "$($Parent.Id)"; PARENT_EXE = $exe
        RECEIPT = $receipt; TAG = "v$(Get-Version $next)"; DEMO = '1'; EXTRA = "/PROGRESS=`"$progress`" /LOG=`"$([IO.Path]::ChangeExtension($receipt, '.log'))`"" }
    foreach ($name in $values.Keys) { $start.EnvironmentVariables["APP_UPDATE_$name"] = $values[$name] }
    [Diagnostics.Process]::Start($start)
}
function Find-Sunflower($Except) {
    foreach ($i in 1..80) {
        $found = Get-CimInstance Win32_Process -Filter "Name='BusySunflower.exe'" | Where-Object { $_.ExecutablePath -eq $exe -and $Except -notcontains $_.ProcessId } | Select-Object -First 1
        if ($found) { return $found }
        Start-Sleep -Milliseconds 500
    }
}
function Read-Worker { $line = $worker.StandardOutput.ReadLineAsync(); if (-not $line.Wait(60000)) { throw 'The updater did not answer' }; $line.Result }

[void](New-Item "$demoData\updates" -ItemType Directory -Force)
try {
    Check ((Install $setup '/TASKS=autostart') -eq 0) 'installs silently'
    Check ((Get-Item $exe).VersionInfo.ProductVersion.StartsWith((Get-Version $setup))) 'the version is right'
    Check ((Get-ItemProperty $runKey).DiskSpaceMonitor -eq "`"$exe`" --with-windows") 'it will start together with Windows'
    Check (Test-Path "$app\app\licenses\Onest-OFL.txt") 'the licence of the font is there'
    Check ((Test-Path "$app\app\wsl\agent.py") -and (Test-Path "$app\app\wsl\treescan.py")) 'the part for WSL is there'

    # The work itself: it asks the disks. The first start has no window, only the icon and a hint. The line for the start with Windows
    # and the data are of the earlier program: both are taken over.
    Set-ItemProperty $runKey -Name DiskSpaceMonitor -Value "`"$work\old\DiskSpaceMonitor.exe`""
    [void](New-Item "$work\old" -ItemType Directory)
    '{"WarningFreeGiB":77}' | Set-Content "$work\old\config.json" -Encoding ASCII
    $data = "$env:LOCALAPPDATA\DiskSpaceMonitor"
    $window = Start-Process $exe -PassThru
    $null = $window.Handle
    foreach ($i in 1..60) { if (Test-Path "$data\history.csv") { break }; Start-Sleep -Milliseconds 500 }
    Check ((Get-Content "$data\history.csv" -Raw) -match 'C:') 'the disks are asked and remembered'
    Check ((Get-Content "$data\config.json" -Raw) -match '77') 'the data of the earlier program are here'
    Check ((Get-ItemProperty $runKey).DiskSpaceMonitor -eq "`"$exe`" --with-windows") 'and Windows starts this program instead of it'
    $again = Start-Process $exe -PassThru
    $null = $again.Handle
    Check ($again.WaitForExit(15000)) 'a second start does not stay'
    Wait-Window $window 'and shows the window of the first'
    Hide-Window $window
    [void](Start-Process $exe -PassThru).WaitForExit(15000)
    Wait-Window $window 'the hidden window comes back'
    Hide-Window $window
    Measure-Rest $window
    Check (Test-Path "$env:LOCALAPPDATA\DiskSpaceMonitor\settings.json") 'settings are outside the program'
    $journal = [string](Get-Content "$data\events.jsonl" -Raw -Encoding UTF8 -ErrorAction SilentlyContinue)
    $journal | Out-Host
    Check ($journal -notmatch 'crash' -and $journal -notmatch [regex]::Escape($work)) 'the journal has neither failures nor paths'
    Check ($journal -match '"operation":"start"' -and $journal -match '"operation":"ready"' -and $journal -match '"operation":"state"' -and $journal -match '"operation":"place"') 'the journal tells about the start, the choices and the place'
    Check ($journal -notmatch [regex]::Escape($env:USERNAME) -and $journal -notmatch [regex]::Escape($env:COMPUTERNAME)) 'and has no names'
    Leave $window 'it leaves when the installer asks'
    Check ((Get-Content "$data\events.jsonl" -Raw -Encoding UTF8) -match '"why":"installer"') 'and the journal tells why'

    '{"Hints":false,"Pair":"berry"}' | Set-Content "$demoData\settings.json" -Encoding ASCII
    'old' | Set-Content "$app\app\old-module.dll"
    $window = Start-Sunflower
    Check ((Install $next) -ne 0) 'a silent update refuses while the program runs'
    Check (-not $window.HasExited -and (Test-Path "$app\app\old-module.dll")) 'and changes nothing'
    Check ((Guard) -eq 64) 'the running program is found'
    $seen = Get-Content $snapshot -Encoding UTF8
    [IO.File]::WriteAllLines($snapshot, [string[]]@('something else'))
    Check ((Guard '-Stop') -eq 64 -and -not $window.HasExited) 'nothing is stopped when the list has changed'
    [IO.File]::WriteAllLines($snapshot, [string[]]@($seen))
    Check ((Guard '-Stop') -eq 0 -and $window.WaitForExit(1000) -and $window.ExitCode -eq 0) 'after consent the program leaves by itself'

    # The way of the button in the updates window, without downloading.
    $window = Start-Sunflower
    $digest = [Security.Cryptography.SHA256]::Create()
    $id = [BitConverter]::ToString($digest.ComputeHash([Text.Encoding]::UTF8.GetBytes($app.ToUpperInvariant()))).Replace('-', '')
    $receipt = "$demoData\updates\result-$id.txt"
    $progress = [IO.Path]::ChangeExtension($receipt, '.progress')
    $worker = Start-Worker $window
    Check ((Read-Worker) -eq 'READY') 'the updater has checked the installer'
    $worker.StandardInput.WriteLine('GO')
    Check ((Read-Worker) -eq 'GO') 'the updater remembers what it is doing'
    $worker.StandardInput.WriteLine('EXIT')
    $worker.StandardInput.Close()
    Start-Sleep 1
    Check (-not $worker.HasExited -and (Test-Path "$app\app\old-module.dll")) 'it waits for the program to leave'
    $oldId = $window.Id
    Leave $window 'the program leaves'
    $shares = @()
    $seen = @()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not $worker.HasExited -and $clock.Elapsed.TotalSeconds -lt 180) {
        try { $shares += [int][IO.File]::ReadAllText($progress) } catch { } # Not there yet, or it is being written.
        $seen += Get-Process update, update.tmp -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero }
        Start-Sleep -Milliseconds 30
    }
    Check $worker.HasExited 'the update finishes'
    $shares = @($shares | Select-Object -Unique)
    Check ($shares.Count -gt 3 -and $shares[-1] -gt 90) "the installer tells how much is done: $($shares -join ' ')"
    Check (-not $seen) 'and no window of it is seen'
    $new = Find-Sunflower $oldId
    Check ($new -and $new.CommandLine -match '--updated --demo') 'the new program is started'
    $window = Get-Process -Id $new.ProcessId
    $null = $window.Handle
    Wait-Window $window 'and it is on the screen'
    Check ((Get-Item $exe).VersionInfo.ProductVersion.StartsWith((Get-Version $next))) 'it is the next build'
    Check (-not (Test-Path -LiteralPath $receipt)) 'it has read how the update ended'
    Check (-not (Test-Path "$app\app\old-module.dll")) 'files of the old version are gone'
    $links = @($names | ForEach-Object { "$menu\$_" } | Where-Object { Test-Path $_ } | Get-ChildItem -Filter *.lnk)
    Check ($links.Count -eq 1) 'there is one shortcut'
    Check ((Get-Content "$demoData\settings.json" -Raw) -match '"Pair":\s*"berry"') 'settings are kept'
    Check ((Get-ItemProperty $runKey).DiskSpaceMonitor -eq "`"$exe`" --with-windows") 'the choice about Windows start is kept'

    # The first copy hangs: the second waits for its answer, says so and leaves the first alone.
    $native = Add-Type -PassThru -Name Native -Namespace Sunflower -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr p); [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr p);'
    [void]$native::NtSuspendProcess($window.Handle)
    $second = Start-Process $exe '--demo' -PassThru
    $null = $second.Handle
    Start-Sleep 5
    $second.Refresh()
    Check (-not $second.HasExited -and $second.MainWindowHandle -eq [IntPtr]::Zero) 'a second start waits for the answer of the first'
    Wait-Window $second 'without an answer it shows its own window'
    [void]$native::NtResumeProcess($window.Handle)
    [void]$second.CloseMainWindow()
    Check ($second.WaitForExit(15000)) 'and closes'
    Check ((Get-Content "$data\events.jsonl" -Raw -Encoding UTF8) -match 'NotResponding') 'the journal tells about the copy that hung'
    $second = Start-Process $exe '--demo' -PassThru
    $null = $second.Handle
    Check ($second.WaitForExit(10000)) 'when the first answers again, a second start does not stay'

    # An update that fails: a stranger from the folder of the program runs, so the installer refuses. The program opens again and tells about it.
    Copy-Item "$env:SystemRoot\System32\ping.exe" "$app\app\stranger.exe"
    $stranger = Start-Process "$app\app\stranger.exe" '-n 120 127.0.0.1' -PassThru -WindowStyle Hidden
    $worker = Start-Worker $window
    [void](Read-Worker)
    $worker.StandardInput.WriteLine('GO')
    [void](Read-Worker)
    $worker.StandardInput.WriteLine('EXIT')
    $worker.StandardInput.Close()
    $oldId = $window.Id
    Leave $window 'it leaves for an update that will fail'
    Check ($worker.WaitForExit(180000)) 'the failed update finishes'
    $stranger.Kill()
    $new = Find-Sunflower $oldId
    Check ($new -and $new.CommandLine -notmatch '--updated') 'after a failure the program is opened again'
    $window = Get-Process -Id $new.ProcessId
    $null = $window.Handle
    Wait-Window $window 'and tells about it in a window'
    $last = Get-Content "$data\events.jsonl" -Encoding UTF8 | Where-Object { $_ -match '"operation":"update_install"' } | Select-Object -Last 1
    Check ($last -match '"status":"failed"' -and $last -match 'OtherCopy' -and $last -notmatch [regex]::Escape($env:USERNAME)) 'the journal has the story of the installer without names'
    Leave $window 'it leaves'

    Check ((Run "$app\unins000.exe" @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')) -eq 0) 'uninstalls'
    foreach ($i in 1..40) { if (-not (Test-Path $app)) { break }; Start-Sleep -Milliseconds 500 }
    Check (-not (Test-Path $exe)) 'the files are gone'
    Check (-not (Get-ItemProperty $runKey -Name DiskSpaceMonitor -ErrorAction SilentlyContinue)) 'Windows does not start it any more'
    Check (-not ($names | Where-Object { Test-Path "$menu\$_" })) 'the shortcuts are gone'
    Check (Test-Path "$demoData\settings.json") 'settings stay'
}
catch {
    Get-Content "$work\setup.log" -Tail 40 -ErrorAction SilentlyContinue | Out-Host
    Get-Content "$demoData\events.jsonl" -Tail 10 -ErrorAction SilentlyContinue | Out-Host
    throw
}
finally {
    if ($worker -and -not $worker.HasExited) { try { $worker.StandardInput.Close() } catch { } }
    foreach ($one in $stranger, $window) { if ($one -and -not $one.HasExited) { $one.Kill() } }
    $env:LOCALAPPDATA = $oldData
}
