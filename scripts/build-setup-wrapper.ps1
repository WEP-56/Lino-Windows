[CmdletBinding()]
param([Parameter(Mandatory)][string]$VelopackSetup,
      [Parameter(Mandatory)][string]$Destination,
      [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot -Parent
$payload=(Get-Item -LiteralPath $VelopackSetup -ErrorAction Stop)
if($payload.PSIsContainer -or $payload.Length -lt 128 -or $payload.Length -gt 1GB){throw 'Invalid Velopack Setup payload.'}
$destination=[IO.Path]::GetFullPath($Destination)
if(Test-Path -LiteralPath $destination){throw 'Refusing to overwrite an existing output installer.'}
if(!(Test-Path -LiteralPath (Split-Path $destination -Parent) -PathType Container)){throw 'Create the output directory first.'}
$stage=[IO.Directory]::CreateTempSubdirectory('Lino-Setup-Build-')
try {
  Copy-Item -LiteralPath (Join-Path $root 'src/Lino.Setup/main.cpp'),(Join-Path $root 'src/Lino.Setup/resource.h'),(Join-Path $root 'src/Lino.Setup/setup.rc'),(Join-Path $root 'src/Lino.Setup/setup.manifest') -Destination $stage.FullName
  Copy-Item -LiteralPath $payload.FullName -Destination (Join-Path $stage.FullName 'payload.exe')
  Copy-Item -LiteralPath (Join-Path $root 'src/Lino.Windows/Assets/Lino.ico') -Destination (Join-Path $stage.FullName 'Lino.ico')
  [IO.File]::WriteAllText((Join-Path $stage.FullName 'SetupBuild.h'),("#pragma once`n#define LINO_SETUP_VERSION L`"$Version`"`n"),[Text.UTF8Encoding]::new($false))
  $vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
  $installation=(& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
  if(!$installation){throw 'Visual Studio C++ tools are required on the build runner.'}
  # Microsoft's documented Developer PowerShell entry point avoids cmd.exe
  # quoting/escaping differences for paths containing Program Files spaces.
  $dev=Join-Path $installation 'Common7/Tools/Launch-VsDevShell.ps1'
  & $dev -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
  if(!(Get-Command cl.exe -ErrorAction SilentlyContinue) -or !(Get-Command rc.exe -ErrorAction SilentlyContinue)){throw 'MSVC/Windows SDK tools were not activated.'}
  Push-Location $stage.FullName
  try {
    & rc.exe /nologo /fo setup.res setup.rc
    & cl.exe /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE /W4 main.cpp setup.res /Fe:setup-wrapper.exe /link /SUBSYSTEM:WINDOWS /MANIFEST:NO user32.lib shell32.lib ole32.lib advapi32.lib comctl32.lib shlwapi.lib xmllite.lib uuid.lib
    if(!(Test-Path -LiteralPath 'setup-wrapper.exe' -PathType Leaf)){throw 'Native Setup wrapper missing.'}
    Move-Item -LiteralPath 'setup-wrapper.exe' -Destination $destination
  } finally {Pop-Location}
  Write-Host "Wrapped pinned Velopack Setup in $destination"
} finally {$stage.Delete($true)}