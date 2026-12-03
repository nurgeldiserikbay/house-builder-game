<#
.SYNOPSIS
  IMP-03 / SAVE-T20 approximation on a real Android device: kill the player mid-commit and check recovery.

.DESCRIPTION
  Needs the development APK with SaveCrashProbe installed (BuildScripts.BuildAndroidDevelopment) and one authorized
  device in `adb devices`. Each kill run: clear logcat, launch with intent extra hbmode=crash, wait for the
  "[HB-CRASH] RECOVER" line, wait a random 1-6 s while the app commits, hard-kill the process
  (odd runs: am force-stop from the PC; even runs: the app SIGKILLs itself from a background thread after the delay,
  since run-as kill -9 cannot see the app process on the test device), dump logcat.
  A final launch reads the recovery of the last kill.
  Pass for each kill: the next RECOVER has valid=true and lastCommitted <= recoveredGeneration <= lastCommitted + 1.

  This is a process kill, NOT power loss: the kernel page cache survives a process kill. Reboot runs (-Reboots)
  are "reboot (kernel syncs)", also not power loss.

  Modes: default = kill runs; -Timing = commit timing for 100 KB / 1 MB / 5 MB; -Reboots N = N adb-reboot runs.
  Logs and a CSV go to -OutDir (default ../logs next to the repo, never inside it).
#>
param(
    [int]$Runs = 30,
    [string]$Package = "com.thelightcome.housebuilder",
    [string]$Activity = "com.unity3d.player.UnityPlayerGameActivity",
    [int]$SizeBytes = 1048576,
    [string]$OutDir = "",
    [string]$Adb = "C:\Program Files\Unity\Hub\Editor\6000.6.8f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe",
    [switch]$ResetSaves,
    [switch]$Timing,
    [int]$Reboots = 0
)

$ErrorActionPreference = "Stop"
if (-not $OutDir) { $OutDir = Join-Path (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))) "logs\save-crash" }
New-Item -ItemType Directory -Force $OutDir | Out-Null

function Invoke-Adb {
    # Plain function with $args on purpose: an advanced function would bind "-d" to -Debug and turn "logcat -d" into a stream.
    $AdbArgs = [string[]]$args
    $old = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try { $out = & $Adb @AdbArgs 2>&1 | ForEach-Object { "$_" } }
    finally { $ErrorActionPreference = $old }
    return ($out -join "`n")
}

function Get-UnityLog { Invoke-Adb logcat -d -s Unity }

function Wait-ForLine([string]$Pattern, [int]$TimeoutSec) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        $log = Get-UnityLog
        if ($log -match $Pattern) { return $log }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Start-Probe([string]$Mode, [int]$KillMs = 0) {
    Invoke-Adb shell input keyevent KEYCODE_WAKEUP | Out-Null
    if ($KillMs -gt 0) {
        Invoke-Adb shell am start -n "$Package/$Activity" --es hbmode $Mode --es hbsize "$SizeBytes" --es hbkillms "$KillMs" | Out-Null
    } else {
        Invoke-Adb shell am start -n "$Package/$Activity" --es hbmode $Mode --es hbsize "$SizeBytes" | Out-Null
    }
}

function Get-Pid { (Invoke-Adb shell pidof $Package).Trim() }

function Parse-Recover([string]$Log) {
    $m = [regex]::Matches($Log, '\[HB-CRASH\] RECOVER state=(\S+) generation=(\d+)(?: revision=\d+)? payloadSha=(\S+) valid=(\w+)')
    if ($m.Count -eq 0) { return $null }
    $x = $m[$m.Count - 1]
    return [pscustomobject]@{ State = $x.Groups[1].Value; Generation = [long]$x.Groups[2].Value; Sha = $x.Groups[3].Value; Valid = $x.Groups[4].Value -eq "true" }
}

function Parse-LastCommitted([string]$Log) {
    $m = [regex]::Matches($Log, '\[HB-CRASH\] COMMITTED generation=(\d+)')
    if ($m.Count -eq 0) { return $null }
    return [pscustomobject]@{ Generation = [long]$m[$m.Count - 1].Groups[1].Value; Count = $m.Count }
}

# Odd runs: am force-stop from the PC (ActivityManager SIGKILLs the process).
# Even runs: the app SIGKILLs itself from a background thread (intent extra hbkillms), because on the Galaxy A51
# `adb shell run-as <pkg> kill -9 <pid>` answers "kill: unknown pid" and shell-uid kill is not permitted.
function Kill-Probe([int]$Run, [int]$DelayMs) {
    if ($Run % 2 -eq 1) {
        Start-Sleep -Milliseconds $DelayMs
        Invoke-Adb shell am force-stop $Package | Out-Null
        return "force-stop"
    }
    $deadline = (Get-Date).AddMilliseconds($DelayMs + 15000)
    while ((Get-Date) -lt $deadline) {
        if (-not (Get-Pid)) { return "self SIGKILL" }
        Start-Sleep -Milliseconds 250
    }
    Invoke-Adb shell am force-stop $Package | Out-Null
    return "self-kill-timeout+force-stop"
}

# ---------- preflight ----------
$devices = Invoke-Adb devices
if ($devices -notmatch "`tdevice") { throw "No authorized device: $devices" }
$model = (Invoke-Adb shell getprop ro.product.model).Trim()
$release = (Invoke-Adb shell getprop ro.build.version.release).Trim()
Write-Host "Device: $model Android $release"
$oldStayOn = (Invoke-Adb shell settings get global stay_on_while_plugged_in).Trim()
Invoke-Adb shell svc power stayon usb | Out-Null
Invoke-Adb shell am force-stop $Package | Out-Null

try {
    if ($Timing) {
        Invoke-Adb logcat -c | Out-Null
        Start-Probe "timing"
        $log = Wait-ForLine '\[HB-TIME\] DONE' 600
        Invoke-Adb shell am force-stop $Package | Out-Null
        $all = Get-UnityLog
        Set-Content -Encoding utf8 (Join-Path $OutDir "timing.log") $all
        ([regex]::Matches($all, '\[HB-TIME\][^\r\n]*') | ForEach-Object { $_.Value }) | Write-Host
        if (-not $log) { Write-Host "TIMING: no DONE line within 600 s" }
        return
    }

    if ($ResetSaves) {
        Invoke-Adb shell rm -rf "/sdcard/Android/data/$Package/files/hb-crash-saves" | Out-Null
        Write-Host "Saves reset"
    }

    $rows = @()
    $prevLast = $null
    $total = $Runs + $Reboots
    for ($run = 1; $run -le $total + 1; $run++) {
        $isVerifyOnly = $run -eq $total + 1
        $isReboot = -not $isVerifyOnly -and $run -gt $Runs
        Invoke-Adb logcat -c | Out-Null
        $delayMs = Get-Random -Minimum 1000 -Maximum 6001
        $selfKill = -not $isVerifyOnly -and -not $isReboot -and ($run % 2 -eq 0)
        Start-Probe "crash" $(if ($selfKill) { $delayMs } else { 0 })
        $log = Wait-ForLine '\[HB-CRASH\] RECOVER' 90
        $rec = if ($log) { Parse-Recover $log } else { $null }

        if ($run -gt 1) {
            $prev = $rows[$rows.Count - 1]
            $prev.RecoverState = if ($rec) { $rec.State } else { "NO_RECOVER_LINE" }
            $prev.RecoveredGen = if ($rec) { $rec.Generation } else { -1 }
            $prev.Valid = if ($rec) { $rec.Valid } else { $false }
            $lo = $prev.LastCommittedGen
            if ($prev.Method -like "reboot*") {
                $prev.Pass = $rec -and $rec.Valid -and $rec.Generation -ge $lo
            } else {
                $prev.Pass = $rec -and $rec.Valid -and $rec.Generation -ge $lo -and $rec.Generation -le $lo + 1
            }
            Write-Host ("run {0,2} {1,-15} lastCommitted={2} recovered={3} state={4} valid={5} -> {6}" -f $prev.Run, $prev.Method, $prev.LastCommittedGen, $prev.RecoveredGen, $prev.RecoverState, $prev.Valid, $(if ($prev.Pass) { "PASS" } else { "FAIL" }))
        }
        if ($isVerifyOnly) {
            Invoke-Adb shell am force-stop $Package | Out-Null
            Set-Content -Encoding utf8 (Join-Path $OutDir ("run-{0:D2}-verify.log" -f $run)) (Get-UnityLog)
            break
        }
        if (-not $rec) { Write-Host "run $run : no RECOVER line, aborting"; break }
        if (-not $rec.Valid) { Write-Host "run $run : RECOVER valid=false, stopping to keep evidence"; break }

        if ($isReboot) {
            $stream = Join-Path $OutDir ("run-{0:D2}-reboot-stream.log" -f $run)
            $proc = Start-Process -FilePath $Adb -ArgumentList "logcat", "-s", "Unity" -RedirectStandardOutput $stream -NoNewWindow -PassThru
            Start-Sleep -Milliseconds $delayMs
            Invoke-Adb reboot | Out-Null
            $method = "reboot (kernel syncs)"
            Start-Sleep -Seconds 5
            if (-not $proc.HasExited) { $proc.Kill() }
            $runLog = Get-Content -Raw $stream
            Invoke-Adb wait-for-device | Out-Null
            $deadline = (Get-Date).AddSeconds(180)
            while ((Get-Date) -lt $deadline -and (Invoke-Adb shell getprop sys.boot_completed).Trim() -ne "1") { Start-Sleep -Seconds 2 }
            Start-Sleep -Seconds 10
            Invoke-Adb shell svc power stayon usb | Out-Null
        } else {
            $method = Kill-Probe $run $delayMs
            Start-Sleep -Milliseconds 700
            $runLog = Get-UnityLog
        }
        Set-Content -Encoding utf8 (Join-Path $OutDir ("run-{0:D2}.log" -f $run)) $runLog
        $last = Parse-LastCommitted $runLog
        $failedLine = [regex]::Match($runLog, '\[HB-CRASH\] COMMIT_FAILED[^\r\n]*').Value
        $rows += [pscustomobject]@{
            Run = $run; Method = $method; DelayMs = $delayMs; StartGen = $rec.Generation
            LastCommittedGen = if ($last) { $last.Generation } else { $rec.Generation }
            CommitsThisRun = if ($last) { $last.Count } else { 0 }
            CommitFailed = $failedLine
            RecoverState = ""; RecoveredGen = $null; Valid = $null; Pass = $null
        }
    }

    $csv = Join-Path $OutDir "results.csv"
    $rows | Export-Csv -NoTypeInformation -Encoding utf8 $csv
    $kills = $rows | Where-Object { $_.Method -notlike "reboot*" }
    $reb = $rows | Where-Object { $_.Method -like "reboot*" }
    Write-Host ""
    Write-Host ("KILL runs: {0}  pass={1}  fail={2}" -f $kills.Count, @($kills | Where-Object { $_.Pass }).Count, @($kills | Where-Object { -not $_.Pass }).Count)
    $kills | Group-Object Method | ForEach-Object { Write-Host ("  {0}: {1} runs, pass={2}" -f $_.Name, $_.Count, @($_.Group | Where-Object { $_.Pass }).Count) }
    if ($reb) { Write-Host ("REBOOT runs (kernel syncs, not power loss): {0}  pass={1}" -f $reb.Count, @($reb | Where-Object { $_.Pass }).Count) }
    Write-Host "CSV: $csv"
}
finally {
    if ($oldStayOn -match '^\d+$') { Invoke-Adb shell settings put global stay_on_while_plugged_in $oldStayOn | Out-Null }
}
