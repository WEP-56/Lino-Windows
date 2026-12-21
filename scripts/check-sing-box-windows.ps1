[CmdletBinding()]
param([Parameter(Mandatory)][switch]$DisposableRunner,[switch]$HostedHttpsTrust,[switch]$CanonicalHttpChain,[switch]$CanonicalAdvanced,[switch]$CanonicalMixed,
    [ValidateSet('Vless','VMess','Shadowsocks','Trojan','Hysteria2')][string]$AdvancedProtocol)

$ErrorActionPreference = 'Stop'
if (-not $DisposableRunner -or -not $IsWindows -or -not [Environment]::UserInteractive) {
    throw 'Run only on a disposable, interactive Windows x64 machine with Evergreen WebView2.'
}
if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne [System.Runtime.InteropServices.Architecture]::X64) {
    throw 'The fixture asset is Windows x64 only.'
}

if ($HostedHttpsTrust -and ($env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:LINO_HOSTED_HTTPS_TRUST -cne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:GITHUB_WORKFLOW_REF -cne 'WEP-56/Lino-Windows/.github/workflows/windows-managed-https-trust.yml@refs/heads/main')) {
    throw 'The HTTPS trust fixture requires its dedicated manually dispatched GitHub-hosted main workflow.'
}

if ($CanonicalHttpChain -and ($HostedHttpsTrust -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:LINO_CANONICAL_CHAIN_RUNNER -cne 'github-hosted' -or
    $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:GITHUB_WORKFLOW_REF -cne 'WEP-56/Lino-Windows/.github/workflows/windows-canonical-managed-chain.yml@refs/heads/main')) {
    throw 'The canonical HTTP chain fixture requires its dedicated GitHub-hosted main workflow.'
}

if ($CanonicalAdvanced -and ($HostedHttpsTrust -or $CanonicalHttpChain -or $CanonicalMixed -or $AdvancedProtocol -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:LINO_CANONICAL_ADVANCED_RUNNER -cne 'github-hosted' -or $env:GITHUB_WORKFLOW_REF -cne 'WEP-56/Lino-Windows/.github/workflows/windows-canonical-managed-advanced.yml@refs/heads/main')) {
    throw 'Canonical advanced acceptance requires its dedicated hosted main workflow.'
}

if ($CanonicalMixed -and ($HostedHttpsTrust -or $CanonicalHttpChain -or $CanonicalAdvanced -or $AdvancedProtocol -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:LINO_CANONICAL_MIXED_RUNNER -cne 'github-hosted' -or $env:GITHUB_WORKFLOW_REF -cne 'WEP-56/Lino-Windows/.github/workflows/windows-canonical-managed-mixed.yml@refs/heads/main')) {
    throw 'Canonical mixed acceptance requires its dedicated hosted main workflow.'
}

if ($AdvancedProtocol -and ($HostedHttpsTrust -or $CanonicalHttpChain -or $CanonicalAdvanced -or $CanonicalMixed -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or
    $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:GITHUB_WORKFLOW_REF -cne 'WEP-56/Lino-Windows/.github/workflows/windows-managed-protocol.yml@refs/heads/main')) {
    throw 'Advanced protocol acceptance requires its dedicated hosted main workflow.'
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
    $mode = if ($HostedHttpsTrust) { '--hosted-managed-https-trust' }
        elseif ($CanonicalHttpChain) { '--canonical-managed-http-chain' }
        elseif ($CanonicalAdvanced) { '--canonical-managed-advanced' }
        elseif ($CanonicalMixed) { '--canonical-managed-mixed' }
        else { '--disposable-sing-box-fixture' }
    if ($AdvancedProtocol) {
        & dotnet run -c Release --project $fixture -- --hosted-managed-protocol $archive $AdvancedProtocol
    } else {
        & dotnet run -c Release --project $fixture -- $mode $archive
    }
    if ($LASTEXITCODE -ne 0) {
        throw "Native sing-box fixture failed ($LASTEXITCODE)."
    }
    if ($CanonicalAdvanced) {
        & dotnet run -c Release --no-build --project $fixture -- --canonical-managed-advanced-reserve
        if ($LASTEXITCODE -ne 0) { throw "Actual affirmative reserve fixture failed ($LASTEXITCODE)." }
    }
    if ($CanonicalMixed) {
        & dotnet run -c Release --no-build --project $fixture -- --canonical-managed-mixed-reserve
        if ($LASTEXITCODE -ne 0) { throw "Actual affirmative mixed reserve fixture failed ($LASTEXITCODE)." }
    }
} finally {
    $temp.Delete($true)
}
