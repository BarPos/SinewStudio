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

function Invoke-Msiexec([string[]] $arguments, [string] $what) {
    $process = Start-Process -FilePath msiexec.exe -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -notin 0, 3010) { throw "$what failed with exit code $($process.ExitCode); see $logs" }
}

function Assert([bool] $condition, [string] $message) {
    if (-not $condition) { throw $message }
    Write-Host "ok    $message"
}

Write-Host "Installing $msiPath"
Invoke-Msiexec @('/i', "`"$msiPath`"", '/qn', '/norestart', '/l*v', "`"$logs\install.log`"") 'install'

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

$versionText = & $exe --version | Out-String
Assert ($versionText -match [regex]::Escape("Sinew Studio $Version")) "the installed program is version $Version"

function Get-Contents { @(Get-ChildItem $folder -Recurse -Force | ForEach-Object { $_.FullName.Substring($folder.Length + 1) } | Sort-Object) }
$installed = Get-Contents

Write-Host 'Smoke test from the installed program'
$smoke = & $exe --smoke-test | Tee-Object -Variable lines | Out-String
Write-Host $smoke
Assert ($LASTEXITCODE -eq 0 -and $smoke -match '(?m)^smoke test passed') 'the installed program passes the smoke test'
# A person without administrator rights cannot write to Program Files, so the program must not either.
$written = @(Get-Contents | Where-Object { $_ -notin $installed })
Assert ($written.Count -eq 0) "the program wrote nothing into its folder ($($written -join ', '))"

Write-Host 'Installing the same MSI again over itself'
Invoke-Msiexec @('/i', "`"$msiPath`"", '/qn', '/norestart', '/l*v', "`"$logs\reinstall.log`"") 'reinstall'
Assert (Test-Path $exe) 'the program is still there after installing again'
$entries = @(Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object { $_.DisplayName -eq 'Sinew Studio' })
Assert ($entries.Count -eq 1) 'Installed apps lists Sinew Studio once'

Write-Host 'Uninstalling'
Invoke-Msiexec @('/x', "`"$msiPath`"", '/qn', '/norestart', '/l*v', "`"$logs\uninstall.log`"") 'uninstall'
$left = if (Test-Path $folder) { Get-Contents } else { @() }
Assert (-not (Test-Path $folder)) "$folder is gone (left: $($left -join ', '))"
Assert (-not (Test-Path $shortcut)) 'the Start menu shortcut is gone'
Assert (-not (Test-Path 'Registry::HKEY_CLASSES_ROOT\SinewStudio.Script')) 'the file types are gone'
Write-Host 'The MSI installs, runs, reinstalls and uninstalls cleanly'
