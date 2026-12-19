<#
  Installs Sinew Studio from an MSI as a person would, checks it, and uninstalls it again.

    test-msi.ps1 -Msi sinew-studio.msi -Version 2026.12.20.3

  Needs an administrator (as the GitHub Windows runners are). Checks the files in Program Files, the Start menu
  shortcut, the .snw and .snwnb file types and the version, runs the smoke test from the installed program,
  installs the same MSI again over itself, then uninstalls and checks that nothing is left behind.
#>
param(
    [Parameter(Mandatory)] [string] $Msi,
    [Parameter(Mandatory)] [string] $Version
)

$ErrorActionPreference = 'Stop'
$msiPath = (Resolve-Path $Msi).Path
$folder = Join-Path $env:ProgramFiles 'Sinew Studio'
$exe = Join-Path $folder 'sinew-studio.exe'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Sinew Studio.lnk'
$logs = Join-Path (Get-Location) 'msi-logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null

# Every step has a time limit, so a hang fails with what the program printed so far instead of holding the runner.
function Stop-Tree([System.Diagnostics.Process] $process) {
    & taskkill.exe /PID $process.Id /T /F 2>&1 | Out-Null
}

function Invoke-Msiexec([string[]] $arguments, [string] $what, [string] $log) {
    $process = Start-Process -FilePath msiexec.exe -ArgumentList $arguments -PassThru
    $null = $process.Handle  # keeps the exit code readable after WaitForExit with a time limit
    if (-not $process.WaitForExit(600000)) {
        Stop-Tree $process
        if (Test-Path $log) { Get-Content $log -Tail 40 | Write-Host }
        throw "$what did not finish in 10 minutes"
    }
    if ($process.ExitCode -notin 0, 3010) { throw "$what failed with exit code $($process.ExitCode); see $logs" }
}

# Runs the installed program and returns what it printed. Its output is written to files, so it can still be
# shown when the program has to be stopped.
function Invoke-Studio([string[]] $arguments, [int] $seconds) {
    $name = ($arguments -join '-').TrimStart('-')
    $out = Join-Path $logs "$name.out.txt"
    $err = Join-Path $logs "$name.err.txt"
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru -NoNewWindow -RedirectStandardOutput $out -RedirectStandardError $err
    $null = $process.Handle
    $finished = $process.WaitForExit($seconds * 1000)
    if (-not $finished) { Stop-Tree $process; Start-Sleep -Seconds 2 }
    $text = (@(Get-Content $out -ErrorAction SilentlyContinue) + @(Get-Content $err -ErrorAction SilentlyContinue)) -join "`n"
    if (-not $finished) {
        Write-Host $text
        throw "sinew-studio $($arguments -join ' ') did not finish in $seconds seconds; its output is above"
    }
    $process.WaitForExit()
    $script:studioExitCode = $process.ExitCode
    return $text
}

function Assert([bool] $condition, [string] $message) {
    if (-not $condition) { throw $message }
    Write-Host "ok    $message"
}

Write-Host "Installing $msiPath"
Invoke-Msiexec @('/i', "`"$msiPath`"", '/qn', '/norestart', '/l*v', "`"$logs\install.log`"") 'install' "$logs\install.log"

Assert (Test-Path $exe) "sinew-studio.exe is in $folder"
Assert (Test-Path (Join-Path $folder 'sinew.exe')) 'the bundled sinew.exe is installed'
Assert (-not (Get-ChildItem $folder -Filter *.pdb)) 'no debug symbols are installed'
Assert (Test-Path $shortcut) 'the Start menu has a Sinew Studio shortcut'
$target = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).TargetPath
Assert ($target -ieq $exe) "the shortcut starts $exe (it starts $target)"
foreach ($extension in '.snw', '.snwnb') {
    $progId = (Get-ItemProperty "Registry::HKEY_CLASSES_ROOT\$extension").'(default)'
    $command = (Get-ItemProperty "Registry::HKEY_CLASSES_ROOT\$progId\shell\open\command").'(default)'
    Assert ($command -like "*sinew-studio.exe*%1*") "$extension files open with Sinew Studio ($command)"
}
$entry = Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object { $_.DisplayName -eq 'Sinew Studio' }
Assert ($null -ne $entry) 'Sinew Studio is listed in Installed apps'
Assert ($entry.Publisher -eq 'BarPos') 'its publisher is BarPos'

$versionText = Invoke-Studio @('--version') 60
Assert ($versionText -match [regex]::Escape("Sinew Studio $Version")) "the installed program is version $Version"

function Get-Contents { @(Get-ChildItem $folder -Recurse -Force | ForEach-Object { $_.FullName.Substring($folder.Length + 1) } | Sort-Object) }
$installed = Get-Contents

Write-Host 'Smoke test from the installed program'
$smoke = Invoke-Studio @('--smoke-test') 420
Write-Host $smoke
Assert ($studioExitCode -eq 0 -and $smoke -match '(?m)^smoke test passed') 'the installed program passes the smoke test'
# A person without administrator rights cannot write to Program Files, so the program must not either.
$written = @(Get-Contents | Where-Object { $_ -notin $installed })
Assert ($written.Count -eq 0) "the program wrote nothing into its folder ($($written -join ', '))"

Write-Host 'Installing the same MSI again over itself'
Invoke-Msiexec @('/i', "`"$msiPath`"", '/qn', '/norestart', '/l*v', "`"$logs\reinstall.log`"") 'reinstall' "$logs\reinstall.log"
Assert (Test-Path $exe) 'the program is still there after installing again'
$entries = @(Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object { $_.DisplayName -eq 'Sinew Studio' })
Assert ($entries.Count -eq 1) 'Installed apps lists Sinew Studio once'

Write-Host 'Uninstalling'
Invoke-Msiexec @('/x', "`"$msiPath`"", '/qn', '/norestart', '/l*v', "`"$logs\uninstall.log`"") 'uninstall' "$logs\uninstall.log"
$left = if (Test-Path $folder) { Get-Contents } else { @() }
Assert (-not (Test-Path $folder)) "$folder is gone (left: $($left -join ', '))"
Assert (-not (Test-Path $shortcut)) 'the Start menu shortcut is gone'
Assert (-not (Test-Path 'Registry::HKEY_CLASSES_ROOT\SinewStudio.Script')) 'the file types are gone'
Write-Host 'The MSI installs, runs, reinstalls and uninstalls cleanly'
