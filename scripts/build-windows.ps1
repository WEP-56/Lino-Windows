[CmdletBinding()]
param([ValidateSet('win-x64','win-arm64')][string]$Runtime = 'win-x64',
      [string]$Destination = '')
$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
if (!$Destination) { $Destination = Join-Path $Root "artifacts/Lino-Windows-$Runtime" }
function Publish([string]$Project, [string]$OutputDir) {
  & dotnet publish (Join-Path $Root $Project) -c Release -r $Runtime --self-contained true -p:DebugSymbols=false -p:DebugType=None -o $OutputDir
  if ($LASTEXITCODE) { throw "dotnet publish failed for $Project ($LASTEXITCODE)" }
}
Publish 'src/Lino.Windows/Lino.Windows.csproj' $Destination
$Agent = Join-Path $Root 'src/Lino.Agent/Lino.Agent.csproj'
if (Test-Path $Agent) {
  # Console .NET and Desktop WPF have different WindowsBase assemblies; never overlay their runtimes.
  $AgentOut = Join-Path $Root "artifacts/agent-$Runtime"
  & dotnet publish $Agent -c Release -r $Runtime --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugSymbols=false -p:DebugType=None -o $AgentOut
  if ($LASTEXITCODE) { throw "dotnet publish failed for lino-agent ($LASTEXITCODE)" }
  Copy-Item (Join-Path $AgentOut 'lino-agent.exe') $Destination -Force
  Copy-Item (Join-Path $Root 'src/Lino.Agent/README.md') (Join-Path $Destination 'LOCAL-AGENT.md') -Force
}
Copy-Item (Join-Path $Root 'LICENSE') $Destination
Copy-Item (Join-Path $Root 'UPSTREAM-NOTICES.md') $Destination
Copy-Item (Join-Path $Root 'README.md') $Destination
Copy-Item (Join-Path $Root 'licenses') $Destination -Recurse -Force
Copy-Item (Join-Path $Root 'docs') $Destination -Recurse -Force
Write-Host "Portable Windows files are in $Destination"
