[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This prerequisite installer is only for disposable GitHub-hosted Windows runners.'
}
if (-not [Environment]::UserInteractive) {
    throw 'No interactive Windows session; native WebView2 checks cannot run.'
}

# Microsoft documents the Evergreen registration and WebView2 bootstrapper:
# https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution
$product = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
function Get-EvergreenVersion {
    foreach ($key in @(
            "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$product",
            "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$product",
            "HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$product")) {
        $registered = Get-ItemPropertyValue -LiteralPath $key -Name pv -ErrorAction SilentlyContinue
        [version]$version = '0.0.0.0'
        if ([version]::TryParse([string]$registered, [ref]$version) -and $version.Major -gt 0) {
            return $version
        }
    }
}

$version = Get-EvergreenVersion
if (-not $version) {
    $temp = [System.IO.Directory]::CreateTempSubdirectory('Lino-WebView2-')
    try {
        $bootstrapper = Join-Path $temp.FullName 'MicrosoftEdgeWebview2Setup.exe'
        Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $bootstrapper -TimeoutSec 90 -MaximumRedirection 5
        $signature = Get-AuthenticodeSignature -LiteralPath $bootstrapper
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(?:^|,\s*)CN=Microsoft Corporation(?:,|$)') {
            throw 'WebView2 bootstrapper did not pass Microsoft publisher verification.'
        }
        $installer = Start-Process -FilePath $bootstrapper -ArgumentList '/silent', '/install' -PassThru -Wait
        if ($installer.ExitCode -ne 0) { throw "Microsoft Evergreen bootstrapper failed ($($installer.ExitCode))." }
        $version = Get-EvergreenVersion
        if (-not $version) { throw 'No usable Evergreen runtime is registered after setup.' }
    } finally { $temp.Delete($true) }
}
Write-Output "WebView2 Evergreen ready: $version"
