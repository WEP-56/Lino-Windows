[CmdletBinding(DefaultParameterSetName='Checkout')]
param(
    [Parameter(Mandatory,ParameterSetName='Checkout')][string]$SourceCheckout,
    [Parameter(Mandatory,ParameterSetName='Blobs')][hashtable]$Blobs
)
$ErrorActionPreference='Stop'
# Fixed resources and explicit ad globals only, no scriptlet code from lists.
$pins=[ordered]@{
    '2'='deac8e0b254a2ed21362611b90eb667414a66f5ce89f066240393f95486321d9'
    '3'='b2795eca204ae0847e6d14e0ab8409c6d0d12c69da071d69e18bac9402c26d75'
    '118'='996f0c10138c5e61050d073f646bfb55f44104e9c3e406f0dd3f998ac29313a2'
    '224'='bf063226a75d60f870882780874b8bba720cddd8da8995eb6fc059ae55ffc0ff'
    '14'='ac4fdb37ce8cf547a2adcbfb2728e86121a8f4c3a82a4cad3ad6a393d0fcde97'
}
$categories=@{'2'=1;'3'=2;'118'=2;'224'=4;'14'=8}
$constants=@('canRunAds=true','adblockcheck=false','isAdBlockerEnabled=false','isAdBlockActive=false',
    'adbEnableForPage=false','shouldOpenPopUp=false','vastEnabled=false','adBlockDetected=false','adBlockEnabled=false')
$reads=@('adsBlocked','ExoLoader','aclib','adcash','AaDetector','BetterJsPop','adBlockDetected',
    'mdp_deblocker','mdpDeBlocker','mdpDeBlockerDestroyer','isAdBlockActive','PopUnder','runAdblock','showADBOverlay')
$writes=@('_pop','openPopUnder','checkAdsStatus','adquestoConfig','AdblockRegixFinder','adBlockEnabled','ai_front')
# Only exact audited arguments; no generic modal, hidden, consent/paywall,
# executable/event/security attributes or arbitrary selectors.
$domClasses=@('async-hide=html','post-ads=.post-content.post-ads','xepo_ads=body','adstrick=.adstrick','track-click=a')
$domAttrs=@('data-block-adblock=.player-wrap','data-block-adblock=.player-wrap[data-block-adblock]','data-ad=a[data-ad]',
    'data-ppcnt_ads=main','data-ads=.player-wrap','data-dotrack=a[data-dotrack]','data-ads_url=[data-ads_url]')
$hostSyntax='(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])?'
$wildSyntax='(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)*\*'
$rows=[Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
$pslPath=Join-Path (Split-Path $PSScriptRoot -Parent) 'src/Lino.Core/Privacy/public_suffix_list.dat'
$pslBytes=[IO.File]::ReadAllBytes($pslPath)
if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($pslBytes)).ToLowerInvariant() -cne
    '6b5c49ce1c462b04ebeab445561f046fba96546de629df84c0b10765015d278c'){throw 'Pinned Public Suffix List digest mismatch.'}
$psl=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$idn=[Globalization.IdnMapping]::new()
foreach($raw in [Text.Encoding]::UTF8.GetString($pslBytes).Split([char]10)){
    $rule=$raw.Trim()
    if(!$rule -or $rule.StartsWith('//')){continue}
    if($rule.StartsWith('!')){[void]$psl.Add('!'+$idn.GetAscii($rule.Substring(1)))}
    elseif($rule.StartsWith('*.')){[void]$psl.Add('*.'+$idn.GetAscii($rule.Substring(2)))}
    else{[void]$psl.Add($idn.GetAscii($rule))}
}
function Test-PublicSuffix([string]$site){
    if($psl.Contains('!'+$site)){return $false}
    $dot=$site.IndexOf('.')
    return ($psl.Contains($site) -or ($dot -ge 0 -and $psl.Contains('*.'+$site.Substring($dot+1))))
}
$exceptions=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$wildExceptions=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$unresolvedExceptions=0
$owaException=$false
function Add-Exception([string]$value) {
    $site=$value.ToLowerInvariant()
    if ($site -cmatch ('^'+$hostSyntax+'$') -and $site.Length -le 253) {
        [void]$exceptions.Add($site); return $true
    }
    if ($site.EndsWith('.') -and ($site+'*') -cmatch ('^'+$wildSyntax+'$')) { $site+='*' }
    if ($site.EndsWith('.*') -and $site -cmatch ('^'+$wildSyntax+'$')) {
        [void]$wildExceptions.Add($site.Substring(0,$site.Length-2)); return $true
    }
    return $false
}
$call='^(?<sites>[^#]+)#%#\s*//scriptlet\(\s*(?<q>[''"])(?<name>set-constant|abort-on-property-read|abort-on-property-write)\k<q>\s*,\s*(?<a>[''"])(?<key>[A-Za-z_$][A-Za-z0-9_$]{1,47})\k<a>(?:\s*,\s*(?<b>[''"])(?<value>true|false)\k<b>)?\s*\)\s*$'
$domCall='^(?<sites>[^#]+)#%#\s*//scriptlet\(\s*(?<q>[''"])(?<name>remove-class|remove-attr)\k<q>\s*,\s*(?<a>[''"])(?<key>[A-Za-z][A-Za-z0-9_-]{1,47})\k<a>\s*,\s*(?<b>[''"])(?<selector>[A-Za-z0-9_.#\[\]-]{1,80})\k<b>(?:\s*,\s*(?<c>[''"])asap stay\k<c>)?\s*\)\s*$'
foreach($category in $pins.Keys){
    [byte[]]$bytes=if($PSCmdlet.ParameterSetName -eq 'Checkout'){
        [IO.File]::ReadAllBytes((Join-Path $SourceCheckout ('lino/Resources/AdBlock/'+$category+'_optimized.txt.gz')))
    }else{$Blobs[$category]}
    $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    if($digest -cne $pins[$category]){throw "Source $category digest mismatch"}
    $ms=[IO.MemoryStream]::new($bytes,$false)
    $gz=[IO.Compression.GZipStream]::new($ms,[IO.Compression.CompressionMode]::Decompress)
    $reader=[IO.StreamReader]::new($gz)
    try {
        while($null -ne ($line=$reader.ReadLine())){
            # Broaden any scriptlet exception, including aliases/raw JS, to
            # site-wide disabling. Never import exception source code.
            $ix=$line.IndexOf('#@%#',[StringComparison]::Ordinal)
            if($ix -lt 0){$ix=$line.IndexOf('#@#+js(',[StringComparison]::Ordinal)}
            if($ix -ge 0){
                foreach($site in $line.Substring(0,$ix).Split(',')){
                    if(!(Add-Exception $site)){Write-Host "Unrepresentable exception domain: $site";$unresolvedExceptions++}
                }
                continue
            }
            # Path/resource-specific document/jsinject exceptions are broadened
            # to the named destination host, never inverted into blocking rules.
            if($line.StartsWith('@@',[StringComparison]::Ordinal) -and
                $line -match '\$[^$]*\b(?:jsinject|document)\b'){
                if($line -ceq '@@/owa/service.svc$document'){$owaException=$true;continue}
                # The Windows runtime runs only HTTP(S). These non-web schemes can never match.
                if($line.StartsWith('@@safari-extension://',[StringComparison]::OrdinalIgnoreCase)){continue}
                if($line -match '^@@(?:\|\||\|?https?://)(?<domain>[^/^$?:|]+)'){
                    if(!(Add-Exception $matches.domain)){Write-Host "Unrepresentable document exception domain: $($matches.domain)";$unresolvedExceptions++}
                }else{Write-Host "Unrepresentable document exception: $($line.Substring(0,[Math]::Min($line.Length,160)))";$unresolvedExceptions++}
                continue
            }
            if($line -cmatch $call){
                $name=$matches.name;$key=$matches.key;$value=$matches.value;$sites=$matches.sites.Split(',')
                $kind=if($name -ceq 'set-constant' -and $constants -ccontains "$key=$value"){'C'}
                  elseif($name -ceq 'abort-on-property-read' -and !$value -and $reads -ccontains $key){'R'}
                  elseif($name -ceq 'abort-on-property-write' -and !$value -and $writes -ccontains $key){'W'}
                  else{continue}
            }elseif($line -cmatch $domCall){
                $name=$matches.name;$key=$matches.key;$value=$matches.selector;$sites=$matches.sites.Split(',')
                $kind=if($name -ceq 'remove-class' -and $domClasses -ccontains "$key=$value"){'L'}
                  elseif($name -ceq 'remove-attr' -and $domAttrs -ccontains "$key=$value"){'A'}
                  else{continue}
            }else{continue}
            # Negative or unrepresentable scope may subtract from a positive
            # parent. Reject whole rule. Ignore positive wildcard/IP entries.
            $scope=[Collections.Generic.List[string]]::new()
            $valid=$true
            foreach($site in $sites){
                $site=$site.ToLowerInvariant()
                if($site -cmatch ('^'+$hostSyntax+'$') -and $site.Length -le 253){$scope.Add($site)}
                elseif($site.EndsWith('.*') -and $site -cmatch ('^'+$wildSyntax+'$')){continue}
                elseif($site -cmatch '^[0-9]+(?:\.[0-9]+){3}$'){continue}
                else{$valid=$false;break}
            }
            if(!$valid){continue}
            foreach($site in $scope){
                $row=if($value){($site,$kind,$key,$value -join [char]9)}else{($site,$kind,$key -join [char]9)}
                $old=0;[void]$rows.TryGetValue($row,[ref]$old)
                $rows[$row]=$old -bor $categories[$category]
            }
        }
    }finally{$reader.Dispose();$gz.Dispose();$ms.Dispose()}
}
if($unresolvedExceptions -ne 0){throw "$unresolvedExceptions unrepresentable advanced exceptions: refusing to emit partial unsafe coverage."}
# A wildcard exception is not translated into a JS wildcard. Discard any
# literal candidate that could intersect its prefix.* scope.
$output=[Collections.Generic.List[string]]::new()
$publicSuffixDropped=0
foreach($row in $rows.Keys){
    $site=$row.Split([char]9)[0];$overlap=$false
    if(Test-PublicSuffix $site){$publicSuffixDropped++;continue}
    foreach($prefix in $wildExceptions){
        # An exception such as mail.yandex.* can overlap a parent yandex.ru rule.
        for($part=$prefix;$part.Length -gt 0;){
            if(('.'+$site+'.').Contains('.'+$part+'.',[StringComparison]::Ordinal)){$overlap=$true;break}
            $dot=$part.IndexOf('.');if($dot -lt 0){break};$part=$part.Substring($dot+1)
        }
        if($overlap){break}
    }
    if(!$overlap){$output.Add(($rows[$row],$row -join [char]9))}
}
foreach($site in $exceptions){$output.Add((15,$site,'D' -join [char]9))}
if($owaException){$output.Add((15,'/owa/service.svc','P' -join [char]9))}
[string[]]$lines=$output.ToArray()
[Array]::Sort($lines,[StringComparer]::Ordinal)
$destination=Join-Path (Split-Path $PSScriptRoot -Parent) 'src/Lino.Core/Privacy/ScriptletRules.tsv'
[IO.File]::WriteAllText($destination,($lines -join [char]10)+[char]10,[Text.UTF8Encoding]::new($false))
"Scriptlets: $($lines.Length-$exceptions.Count-[int]$owaException) literal host/action rows, $($exceptions.Count) site-wide exemptions, $($wildExceptions.Count) wildcard scopes excluded, $publicSuffixDropped public-suffix action rows excluded."
