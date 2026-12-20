[CmdletBinding()]
param([Parameter(Mandatory)][switch]$DisposableRunner)

$ErrorActionPreference = 'Stop'
if (-not $DisposableRunner -or -not $IsWindows -or -not [Environment]::UserInteractive) {
    throw 'Run only on a disposable, interactive Windows x64 machine with Evergreen WebView2.'
}
if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne [System.Runtime.InteropServices.Architecture]::X64) {
    throw 'The fixture asset is Windows x64 only.'
}

$archiveHash = '61b1041bf371c8c275fca15987419110a1a4f4fae3221d89b40c6b4b84cb9924'
$asset = 'https://github.com/SagerNet/sing-box/releases/download/v1.14.7/sing-box-1.14.7-windows-amd64.zip'
$root = Split-Path $PSScriptRoot -Parent
$temp = [System.IO.Directory]::CreateTempSubdirectory('Lino-SingBox-Download-')
try {
    $archive = Join-Path $temp.FullName 'sing-box.zip'
    Invoke-WebRequest -Uri $asset -OutFile $archive -TimeoutSec 75 -MaximumRedirection 5
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash -ne $archiveHash) {
        throw 'The official sing-box test archive SHA-256 did not match.'
    }
    $fixture = Join-Path $root 'tests/Lino.Engine.WindowsSmoke'
    & dotnet run -c Release --project $fixture -- --disposable-sing-box-fixture $archive
    if ($LASTEXITCODE -ne 0) {
        throw "Native sing-box fixture failed ($LASTEXITCODE)."
    }
} finally {
    $temp.Delete($true)
}
