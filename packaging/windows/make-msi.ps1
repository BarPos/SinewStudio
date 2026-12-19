<#
  Builds the Sinew Studio MSI from a dotnet publish folder.

    make-msi.ps1 -Publish publish -Version 2026.12.20.3 -Arch x64 -Out sinew-studio.msi

  Version is Studio's numeric version (year.month.day.build). An MSI version has at most 255.255.65535, so it
  becomes (year - 2000).month.(day * 1000 + build): 2026.12.20.3 is 26.12.20003, and later releases always get a
  higher one. Needs the .NET SDK; installs the WiX Toolset as a local dotnet tool.
#>
param(
    [Parameter(Mandatory)] [string] $Publish,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [ValidateSet('x64', 'arm64')] [string] $Arch,
    [Parameter(Mandatory)] [string] $Out
)

$ErrorActionPreference = 'Stop'
$wixVersion = '7.0.1'

function ConvertTo-MsiVersion([string] $version) {
    $parts = $version.Split('.')
    if ($parts.Count -ne 4) { throw "expected year.month.day.build, got $version" }
    [int] $year = $parts[0]; [int] $month = $parts[1]; [int] $day = $parts[2]; [int] $build = $parts[3]
    if ($year -eq 0) { return '0.0.0' }
    if ($build -gt 999) { throw "build number $build is over 999, which the MSI version cannot hold" }
    return "$($year - 2000).$month.$($day * 1000 + $build)"
}

$here = $PSScriptRoot
$publishDir = (Resolve-Path $Publish).Path.TrimEnd('\', '/')
$msiVersion = ConvertTo-MsiVersion $Version
$work = Join-Path ([System.IO.Path]::GetTempPath()) "sinew-studio-msi-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null

# One component per file of the publish folder, debug symbols left out. sinew-studio.exe gets a fixed Id,
# which the shortcut's icon and the file types refer to.
$files = Get-ChildItem -Path $publishDir -File -Recurse | Where-Object { $_.Extension -ne '.pdb' }
if (-not ($files | Where-Object { $_.Name -eq 'sinew-studio.exe' })) { throw "sinew-studio.exe is not in $publishDir" }
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
$lines.Add('  <Fragment>')
$lines.Add('    <ComponentGroup Id="StudioFiles" Directory="INSTALLFOLDER">')
$index = 0
foreach ($file in $files) {
    $relative = $file.FullName.Substring($publishDir.Length).TrimStart('\', '/')
    $folder = [System.IO.Path]::GetDirectoryName($relative)
    $id = if ($relative -eq 'sinew-studio.exe') { 'SinewStudioExe' } else { "StudioFile$index" }
    $index++
    $source = [System.Security.SecurityElement]::Escape($file.FullName)
    if ([string]::IsNullOrEmpty($folder)) {
        $lines.Add("      <Component><File Id=`"$id`" Source=`"$source`" /></Component>")
    } else {
        $sub = [System.Security.SecurityElement]::Escape($folder)
        $lines.Add("      <Component Subdirectory=`"$sub`"><File Id=`"$id`" Source=`"$source`" /></Component>")
    }
}
$lines.Add('    </ComponentGroup>')
$lines.Add('  </Fragment>')
$lines.Add('</Wix>')
$filesWxs = Join-Path $work 'files.wxs'
[System.IO.File]::WriteAllLines($filesWxs, $lines)
Write-Host "$($files.Count) files, MSI version $msiVersion ($Arch)"

# WiX is a dotnet tool. From v7 its licence (the Open Source Maintenance Fee EULA, which asks for a fee only above
# US$10,000 of yearly revenue) must be accepted on each build.
$outPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
$iconFile = (Resolve-Path (Join-Path $here '..' 'sinew-studio.ico')).Path
Push-Location $work
try {
    dotnet new tool-manifest --force | Out-Null
    dotnet tool install wix --version $wixVersion
    if ($LASTEXITCODE -ne 0) { throw "could not install WiX $wixVersion" }
    dotnet wix build `
        -acceptEula wix7 `
        -arch $Arch `
        -d "ProductVersion=$msiVersion" `
        -d "DisplayVersion=$Version" `
        -d "IconFile=$iconFile" `
        -out $outPath `
        (Join-Path $here 'sinew-studio.wxs') `
        $filesWxs
    if ($LASTEXITCODE -ne 0) { throw "wix build failed" }
} finally {
    Pop-Location
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
Write-Host "Built $outPath"
