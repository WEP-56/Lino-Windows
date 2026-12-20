[CmdletBinding()]
param([Parameter(Mandatory)][string]$AgentExe, [switch]$DisposableProxyVm)

$ErrorActionPreference = 'Stop'
if (-not ($IsWindows -or $env:OS -eq 'Windows_NT') -or -not [Environment]::UserInteractive) {
  throw 'Native acceptance requires an interactive Windows session with WebView2 Evergreen.'
}
if (Get-Process -Name LinoBrowser -ErrorAction SilentlyContinue) {
  throw 'Close Lino Browser first so the Agent fixture can own its test pipe.'
}
$AgentPath = (Resolve-Path -LiteralPath $AgentExe).Path

$Root = Split-Path $PSScriptRoot -Parent
$Tests = @('Lino.Chrome.WindowsSmoke', 'Lino.WindowSessions.WindowsSmoke', 'Lino.Engine.WindowsSmoke', 'Lino.Agent.WindowsSmoke')
if ($DisposableProxyVm) { $Tests += 'Lino.ProxyAuth.WindowsSmoke' }
Push-Location $Root
try {
  foreach ($Test in $Tests) {
    $TestArguments = @()
    if ($Test -eq 'Lino.Agent.WindowsSmoke') { $TestArguments = @('--', $AgentPath) }
    if ($Test -eq 'Lino.ProxyAuth.WindowsSmoke') { $TestArguments = @('--', '--disposable-vm') }
    & dotnet run --configuration Release --project (Join-Path $Root "tests/$Test/$Test.csproj") @TestArguments
    if ($LASTEXITCODE) { throw "$Test failed ($LASTEXITCODE)" }
  }
} finally {
  Pop-Location
}
