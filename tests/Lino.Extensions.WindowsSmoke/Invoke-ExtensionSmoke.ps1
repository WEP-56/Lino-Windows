[CmdletBinding()]
param(
    [string]$CacheRoot,
    [string]$Sdk = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe",
    [ValidateSet('Info','Build','Run')][string]$Mode = 'Info',
    [string]$Package,
    [switch]$ActionOnly,
    [string]$DarkReaderPackage,
    [switch]$GenericOnly,
    [switch]$GenericActionOnly,
    [switch]$BaselineBlock,
    [switch]$ActivationOnly,
    [string]$StylusPackage
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (!$CacheRoot) { $CacheRoot = Join-Path $repo 'artifacts\extension-smoke-cache' }
$CacheRoot = [IO.Path]::GetFullPath($CacheRoot)
if ([IO.Path]::GetPathRoot($CacheRoot) -ine [IO.Path]::GetPathRoot($repo)) { throw 'CacheRoot must remain on the checkout drive.' }
if (!$Package) { $Package = Join-Path $CacheRoot 'chrome-immersive-translate-1.36.5.zip' }
if (!(Test-Path -LiteralPath $Sdk -PathType Leaf)) { throw 'Existing .NET SDK executable was not found.' }
$env:DOTNET_ROOT = Split-Path -Parent $Sdk
$env:DOTNET_CLI_HOME = Join-Path $CacheRoot 'dotnet-home'
$env:NUGET_PACKAGES = Join-Path $CacheRoot 'packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $CacheRoot 'nuget-http'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $CacheRoot 'nuget-plugins'
$env:TMP = Join-Path $CacheRoot 'temp'
$env:TEMP = $env:TMP
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
$project = Join-Path $PSScriptRoot 'Lino.Extensions.WindowsSmoke.csproj'
Push-Location $repo
try {
    $version = & $Sdk --version
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^10\.0\.4[0-9]{2}$') { throw "SDK is not compatible with global.json: $version" }
    if ($Mode -eq 'Info') {
        Write-Output "SDK: $Sdk ($version)"
        Write-Output "Checkout drive free = $((Get-PSDrive ([IO.Path]::GetPathRoot($repo).TrimEnd('\',':'))).Free) bytes"
        Write-Output "Shared cache: $CacheRoot"
        return
    }
    foreach ($d in @($env:DOTNET_CLI_HOME,$env:NUGET_PACKAGES,$env:NUGET_HTTP_CACHE_PATH,$env:NUGET_PLUGINS_CACHE_PATH,$env:TMP)) {
        New-Item -ItemType Directory -Path $d -Force | Out-Null
    }
    if ($Mode -eq 'Build') {
        & $Sdk build $project -c Debug --disable-build-servers
    } else {
        if (!(Test-Path -LiteralPath $Package -PathType Leaf)) { throw 'Official local package missing.' }
        $Package = (Resolve-Path -LiteralPath $Package).Path
        if ((Get-FileHash -LiteralPath $Package -Algorithm SHA256).Hash -ine 'd4fa6d943de8f37895e52e453e4b389ed27488e7c28f2825838858da3cfb4060') { throw 'Official package hash mismatch.' }
        $exe = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows\Lino.Extensions.WindowsSmoke.dll'
        if (!(Test-Path -LiteralPath $exe)) { throw 'Run Build once before launching the smoke.' }
        if ($ActionOnly -and ($DarkReaderPackage -or $GenericOnly -or $GenericActionOnly -or $BaselineBlock)) { throw 'ActionOnly is independent of the generic fixture.' }
        if (($GenericOnly -or $GenericActionOnly -or $BaselineBlock) -and !$DarkReaderPackage) { throw 'GenericOnly requires the pinned Dark Reader ZIP.' }
        if ($StylusPackage) {
            $StylusPackage=(Resolve-Path -LiteralPath $StylusPackage).Path
            if ((Get-FileHash -LiteralPath $StylusPackage -Algorithm SHA256).Hash -ine '0af2c8fbaef8bf5ed20340bb169eb48ae709de6ef16b11292a7c5abc31d3adac') { throw 'Official Stylus package hash mismatch.' }
        }
        if ($ActivationOnly) { & $Sdk $exe $Package $CacheRoot --activation-only }
        elseif ($StylusPackage -and !$DarkReaderPackage) { & $Sdk $exe $Package $CacheRoot --stylus-only $StylusPackage }
        elseif ($DarkReaderPackage) {
            $DarkReaderPackage = (Resolve-Path -LiteralPath $DarkReaderPackage).Path
            if ((Get-FileHash -LiteralPath $DarkReaderPackage -Algorithm SHA256).Hash -ine '029070f4935db942e1ccba2ede0ae54049918b9a8d70741d192195f0c8fac65b') { throw 'Official Dark Reader package hash mismatch.' }
            if ($BaselineBlock) { & $Sdk $exe $Package $CacheRoot --baseline-block $DarkReaderPackage }
            elseif ($GenericActionOnly) { & $Sdk $exe $Package $CacheRoot --generic-action-only $DarkReaderPackage }
            elseif ($GenericOnly) { & $Sdk $exe $Package $CacheRoot --generic-only $DarkReaderPackage }
            elseif ($StylusPackage) { & $Sdk $exe $Package $CacheRoot --round3 $DarkReaderPackage $StylusPackage }
            else { & $Sdk $exe $Package $CacheRoot --both $DarkReaderPackage }
        } elseif ($ActionOnly) { & $Sdk $exe $Package $CacheRoot --action-only }
        else { & $Sdk $exe $Package $CacheRoot }
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet exited $LASTEXITCODE" }
} finally { Pop-Location }
