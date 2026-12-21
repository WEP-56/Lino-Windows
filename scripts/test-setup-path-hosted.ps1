[CmdletBinding()]
param([Parameter(Mandatory)][switch]$DisposableRunner)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
if(!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
   $env:GITHUB_REPOSITORY -cne 'WEP-56/Lino-Windows' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
   $env:GITHUB_WORKFLOW_REF -cne 'WEP-56/Lino-Windows/.github/workflows/windows-setup-path.yml@refs/heads/main'){
  throw 'Installer acceptance requires the dedicated disposable GitHub-hosted Windows runner.'
}
$repo=Split-Path $PSScriptRoot -Parent
$root=Join-Path $env:RUNNER_TEMP ('lino-setup-path-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root)|Out-Null
$registry='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LinoBrowser.Windows'
$data=Join-Path $env:LOCALAPPDATA 'LinoBrowser'
$default=Join-Path $env:LOCALAPPDATA 'LinoBrowser.Windows'
if((Test-Path -LiteralPath $registry) -or (Test-Path -LiteralPath $data) -or (Test-Path -LiteralPath $default)){
  throw 'Expected a fresh disposable profile; refusing to reuse existing Lino data or installation.'
}
[IO.Directory]::CreateDirectory($data)|Out-Null
$sentinel=Join-Path $data 'owned-install-test-sentinel.txt'
$marker='retained profile sentinel '+[guid]::NewGuid().ToString('N')
[IO.File]::WriteAllText($sentinel,$marker)
$publish=Join-Path $root 'publish';$tools=Join-Path $root 'tools'
& (Join-Path $repo 'scripts/build-windows.ps1') -Runtime win-x64 -Destination $publish
& dotnet tool install vpk --version 1.2.161 --tool-path $tools
function New-Setup([string]$version){
  $package=Join-Path $root ('packages-'+$version)
  & (Join-Path $tools 'vpk.exe') pack --packId LinoBrowser.Windows --packTitle 'Lino Browser (Windows port)' `
    --packVersion $version --packDir $publish --outputDir $package --mainExe LinoBrowser.exe --runtime win-x64 --channel win-x64 --delta None --icon (Join-Path $repo 'src/Lino.Windows/Assets/Lino.ico') | Out-Host
  $inner=@(Get-ChildItem -LiteralPath $package -File -Filter '*-Setup.exe')
  if($inner.Count -ne 1){throw 'Expected one original Velopack Setup.'}
  $wrapper=Join-Path $root ('Setup-'+$version+'.exe')
  & (Join-Path $repo 'scripts/build-setup-wrapper.ps1') -VelopackSetup $inner[0].FullName -Destination $wrapper -Version $version | Out-Host
  return $wrapper
}
# Two actual package manifests with the same published Lino payload exercise
# installer identity/reinstall semantics, not application-version behavior.
$first=New-Setup '0.1.13';$second=New-Setup '0.1.14'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
[ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ShellLinkW {
    [PreserveSig] int GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder file,int capacity,IntPtr findData,uint flags);
    [PreserveSig] int GetIDList(out IntPtr pidl);
    [PreserveSig] int SetIDList(IntPtr pidl);
    [PreserveSig] int GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int capacity);
    [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
    [PreserveSig] int GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int capacity);
    [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string text);
    [PreserveSig] int GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int capacity);
}
public static class LinoSetupUi {
    public static string[] ReadShellLink(string path) {
        object obj=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true));
        try {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)obj).Load(path,0);
            var link=(ShellLinkW)obj;
            var target=new StringBuilder(32768); var args=new StringBuilder(4096);
            Marshal.ThrowExceptionForHR(link.GetPath(target,target.Capacity,IntPtr.Zero,0));
            Marshal.ThrowExceptionForHR(link.GetArguments(args,args.Capacity));
            return new[]{target.ToString(),args.ToString()};
        } finally { Marshal.FinalReleaseComObject(obj); }
    }
    public delegate bool EnumProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb,IntPtr param);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hwnd,EnumProc cb,IntPtr param);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr dlg,int id);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] public static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd,uint cmd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageW")] public static extern IntPtr SendText(IntPtr hwnd,uint msg,IntPtr wparam,string value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageW")] public static extern IntPtr ReadText(IntPtr hwnd,uint msg,IntPtr wparam,StringBuilder value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hwnd,StringBuilder value,int max);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr wparam,IntPtr lparam);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern uint GetShortPathName(string path,StringBuilder output,uint capacity);
    public static string ShortPath(string path){var result=new StringBuilder(32768);uint n=GetShortPathName(path,result,(uint)result.Capacity);return n>0 && n<(uint)result.Capacity?result.ToString():null;}
    public static string Text(IntPtr hwnd){var text=new StringBuilder(4096);ReadText(hwnd,0x000D,new IntPtr(text.Capacity),text);return text.ToString();}
    public static bool SetWindowText(IntPtr hwnd,string value){return SendText(hwnd,0x000C,IntPtr.Zero,value)!=IntPtr.Zero;}
    public static IntPtr Find(uint pid,bool main) {
        IntPtr result=IntPtr.Zero; EnumWindows((h,x)=>{
            uint owner;GetWindowThreadProcessId(h,out owner);
            if(owner!=pid||!IsWindowVisible(h))return true;
            var edit=GetDlgItem(h,1002);var editClass=new StringBuilder(128);if(edit!=IntPtr.Zero)GetClassName(edit,editClass,editClass.Capacity);
            var caption=new StringBuilder(256);GetWindowText(h,caption,caption.Capacity);
            var dialogClass=new StringBuilder(128);GetClassName(h,dialogClass,dialogClass.Capacity);
            bool pathDialog=edit!=IntPtr.Zero&&editClass.ToString()=="Edit";
            if(main?pathDialog:!pathDialog&&dialogClass.ToString()=="#32770"&&caption.ToString()=="Lino Setup"){result=h;return false;}return true;
        },IntPtr.Zero);return result;
    }
    public static IntPtr OwnedPicker(IntPtr owner,uint pid){
        var h=GetWindow(owner,6);uint p;if(h==IntPtr.Zero||h==owner||!IsWindowVisible(h))return IntPtr.Zero;GetWindowThreadProcessId(h,out p);return p==pid?h:IntPtr.Zero;
    }
    public static string AllText(IntPtr hwnd){var texts=new List<string>();EnumChildWindows(hwnd,(h,x)=>{var v=Text(h);if(v.Length>0)texts.Add(v);return true;},IntPtr.Zero);return string.Join(" | ",texts);}
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd,StringBuilder value,int max);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageTimeoutW")] static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint msg,IntPtr wparam,StringBuilder value,uint flags,uint timeout,out IntPtr result);
    private static string SafeText(IntPtr hwnd){var b=new StringBuilder(1024);IntPtr result;SendMessageTimeout(hwnd,0x000D,new IntPtr(b.Capacity),b,2,200,out result);return b.ToString();}
    public static string Describe(uint pid){var items=new List<string>();EnumWindows((h,x)=>{uint owner;GetWindowThreadProcessId(h,out owner);if(owner!=pid||!IsWindowVisible(h))return true;var type=new StringBuilder(128);GetClassName(h,type,type.Capacity);var children=new List<string>();EnumChildWindows(h,(c,y)=>{if(children.Count>=12)return false;var t=SafeText(c);if(t.Length>0)children.Add(t);return true;},IntPtr.Zero);items.Add(type+" / "+SafeText(h)+" / "+string.Join(" | ",children));return items.Count<6;},IntPtr.Zero);return string.Join(" || ",items);}
    public static bool Command(IntPtr hwnd,int id){return PostMessage(hwnd,0x111,new IntPtr(id),IntPtr.Zero);}
}
'@
function Wait-Until([scriptblock]$condition,[int]$seconds=20,[string]$description='condition'){
  $deadline=[DateTime]::UtcNow.AddSeconds($seconds)
  do {$value=& $condition;if($value){return $value};Start-Sleep -Milliseconds 50}while([DateTime]::UtcNow -lt $deadline)
  throw "Timed out waiting for $description."
}
function Run-Silent($setup,$path,$log){
  $arguments=@('--silent');if($path){$arguments+=@('--installto',('"{0}"' -f $path))};if($log){$arguments+=@('--log',('"{0}"' -f $log))}
  $process=Start-Process -FilePath $setup -ArgumentList $arguments -WindowStyle Hidden -PassThru
  if(!$process.WaitForExit(150000)){throw 'Silent wrapper exceeded 150 seconds.'};return $process.ExitCode
}
function Launch-Dialog($setup,$log){
  $args=@();if($log){$args=@('--log',('"{0}"' -f $log))}
  $process=if($args.Count){Start-Process -FilePath $setup -ArgumentList $args -WindowStyle Normal -PassThru}else{Start-Process -FilePath $setup -WindowStyle Normal -PassThru}
  $hwnd=Wait-Until { $h=[LinoSetupUi]::Find([uint32]$process.Id,$true);if($h -ne [IntPtr]::Zero){$h}else{if($process.HasExited){throw "Setup exited early ($($process.ExitCode))."}} } 25 'actual Setup path dialog'
  return @{Process=$process;Window=$hwnd;Edit=[LinoSetupUi]::GetDlgItem($hwnd,1002);Browse=[LinoSetupUi]::GetDlgItem($hwnd,1003)}
}
function Dump-OwnedSetup($ui,$path){
  try {
    $all=@(Get-CimInstance Win32_Process)
    $ids=[Collections.Generic.HashSet[int]]::new();$null=$ids.Add($ui.Process.Id)
    do {$count=$ids.Count;foreach($proc in $all){if($ids.Contains([int]$proc.ParentProcessId)){$null=$ids.Add([int]$proc.ProcessId)}}}while($count -ne $ids.Count)
    foreach($proc in $all|Where-Object {$ids.Contains([int]$_.ProcessId)}){
      $windows=[LinoSetupUi]::Describe([uint32]$proc.ProcessId)
      Write-Host ("Owned process pid={0} parent={1} image={2}; windows={3}" -f $proc.ProcessId,$proc.ParentProcessId,$proc.Name,$windows.Replace($env:USERPROFILE,'%USERPROFILE%').Replace($root,'%FIXTURE%'))
    }
    if(Test-Path -LiteralPath $path){Write-Host ("Destination root entries: "+((Get-ChildItem -LiteralPath $path -Force|Select-Object -ExpandProperty Name) -join ', '))}
    if(Test-Path -LiteralPath $registry){$r=Get-ItemProperty -LiteralPath $registry;Write-Host ("Current registry version={0}, path={1}" -f $r.DisplayVersion,$r.InstallLocation.Replace($root,'%FIXTURE%'))}
    $temp=Join-Path $env:LOCALAPPDATA 'Temp'
    $ownedDirs=@(Get-ChildItem -LiteralPath $temp -Directory -Filter 'LinoSetup-*'|Where-Object {$_.CreationTimeUtc -ge $ui.Process.StartTime.ToUniversalTime().AddSeconds(-1)})
    foreach($dir in $ownedDirs){$log=Join-Path $dir.FullName 'setup.log';Write-Host ("Owned embedded Setup temp contains: "+((Get-ChildItem -LiteralPath $dir.FullName -Force|Select-Object -ExpandProperty Name) -join ', '));if(Test-Path -LiteralPath $log){Get-Content -LiteralPath $log -Tail 35|ForEach-Object {Write-Host $_.Replace($env:USERPROFILE,'%USERPROFILE%').Replace($root,'%FIXTURE%')}}}
  }catch{Write-Host "Diagnostic collection error: $($_.Exception.GetType().Name)"}
}
function Assert-Installed($path,$version){
  $reg=Get-ItemProperty -LiteralPath $registry
  if($reg.InstallLocation -cne $path -or $reg.DisplayVersion -cne $version){throw 'Unexpected registered installation folder/version.'}
  if($reg.UninstallString -cne ('"{0}" --uninstall' -f (Join-Path $path 'Update.exe'))){throw 'Unexpected uninstall command.'}
  $main=Join-Path $path 'current/LinoBrowser.exe'
  if(!(Test-Path -LiteralPath $main -PathType Leaf) -or (Get-FileHash -LiteralPath $main).Hash -ne (Get-FileHash -LiteralPath (Join-Path $publish 'LinoBrowser.exe')).Hash){throw 'Installed payload is not the actual published Lino executable.'}
  if([IO.File]::ReadAllText($sentinel) -ne $marker){throw 'Browser data sentinel changed.'}
}
function Test-Shortcuts($path,[bool]$present){
  # Velopack 1.2.161 known_path.rs uses FOLDERID_StartMenu + Programs.
  $name='Lino Browser (Windows port).lnk'
  $folders=@((Join-Path ([Environment]::GetFolderPath('StartMenu')) 'Programs'),[Environment]::GetFolderPath('DesktopDirectory'))|Where-Object {$_}|Select-Object -Unique
  $count=0
  foreach($folder in $folders){
    $link=Join-Path $folder $name
    if(!(Test-Path -LiteralPath $link -PathType Leaf)){Write-Host ("Expected shortcut missing under "+(Split-Path $folder -Leaf));continue}
    if(!$present){throw 'Uninstall left the exact Lino user shortcut.'}
    $shortcut=[LinoSetupUi]::ReadShellLink($link)
    $target=$shortcut[0]
    $expected=@((Join-Path $path 'current\LinoBrowser.exe'),(Join-Path $path 'Lino Browser (Windows port).exe'))
    if($target -notin $expected -or $shortcut[1] -or !(Test-Path -LiteralPath $target -PathType Leaf)){
      Write-Host ("Unexpected shortcut target: "+$target.Replace($root,'%FIXTURE%').Replace($env:USERPROFILE,'%USERPROFILE%'))
      throw 'Actual Lino shortcut does not target the selected installed executable.'
    }
    $count++
    Write-Host ("Found exact Lino shortcut under "+(Split-Path $folder -Leaf)+" targeting "+(Split-Path $target -Leaf))
  }
  if($present -and $count -ne 2){
    foreach($log in @((Join-Path $root 'first-interactive.log'),(Join-Path $root 'upgrade.log'))){
      if(Test-Path -LiteralPath $log){Get-Content -LiteralPath $log|Where-Object {$_ -match 'shortcut|COM context'}|ForEach-Object {Write-Host $_.Replace($root,'%FIXTURE%').Replace($env:USERPROFILE,'%USERPROFILE%')}}
    }
    throw 'Expected both real Desktop and StartMenuRoot user shortcuts.'
  }
}
$target=Join-Path (Join-Path $root 'Custom install space 安装目录') 'Lino Browser'
$bad=Join-Path $root 'unrelated folder';[IO.Directory]::CreateDirectory($bad)|Out-Null
$foreign=Join-Path $bad 'do-not-delete.txt';[IO.File]::WriteAllText($foreign,'keep')
if((Run-Silent $first $bad $null) -eq 0 -or [IO.File]::ReadAllText($foreign) -ne 'keep' -or (Test-Path -LiteralPath $registry)){throw 'Unknown nonempty folder was not refused.'}
$link=Join-Path $root 'reparse destination';New-Item -ItemType Junction -Path $link -Target $bad|Out-Null
if((Run-Silent $first (Join-Path $link 'new') $null) -eq 0 -or (Test-Path -LiteralPath (Join-Path $bad 'new'))){throw 'Reparse ancestor was not refused.'}
if((Run-Silent $first $data $null) -eq 0 -or [IO.File]::ReadAllText($sentinel) -ne $marker){throw 'Browser data destination was not refused.'}
Write-Host 'PASS native wrapper refuses unrelated nonempty, reparse and browser data paths before Velopack.'
$short=[LinoSetupUi]::ShortPath($data)
if($short -and ![string]::Equals($short,$data,[StringComparison]::OrdinalIgnoreCase)){
  $aliasChild=Join-Path $short 'must-not-install'
  if((Run-Silent $first $aliasChild $null) -eq 0 -or (Test-Path -LiteralPath (Join-Path $data 'must-not-install'))){throw 'Protected data directory was accessed via 8.3 alias.'}
  Write-Host 'PASS actual existing 8.3 data-folder alias refused.'
} else {Write-Host 'INFO hosted volume exposes no distinct 8.3 alias for the synthetic data folder; alias-specific native exercise unavailable.'}
$usedDrives=@([IO.DriveInfo]::GetDrives()|ForEach-Object {$_.Name.Substring(0,2)})
$aliasDrive=@('Z:','Y:','X:','W:'|Where-Object {$_ -notin $usedDrives})|Select-Object -First 1
if(!$aliasDrive){throw 'No disposable drive letter available for SUBST regression.'}
& subst.exe $aliasDrive $data
try {
  $aliasChild=$aliasDrive+[char]92+'must-not-install-subst'
  if((Run-Silent $first $aliasChild $null) -eq 0 -or (Test-Path -LiteralPath (Join-Path $data 'must-not-install-subst'))){throw 'Protected data directory was accessed via SUBST drive alias.'}
  Write-Host 'PASS actual SUBST protected-directory drive alias refused.'
} finally {& subst.exe $aliasDrive /d}

# First real dialog: verify default, open native folder picker and cancel it,
# edit full destination and Cancel Setup. No target or database write.
$ui=Launch-Dialog $first
if([LinoSetupUi]::Text($ui.Edit) -cne $default){throw 'Default installation path differs from per-user Velopack folder.'}
[LinoSetupUi]::Command($ui.Window,1003)|Out-Null
$picker=Wait-Until { $h=[LinoSetupUi]::OwnedPicker($ui.Window,[uint32]$ui.Process.Id);if($h -ne [IntPtr]::Zero){$h} } 15 'native Browse folder picker'
[LinoSetupUi]::PostMessage($picker,0x10,[IntPtr]::Zero,[IntPtr]::Zero)|Out-Null
$null=Wait-Until { [LinoSetupUi]::IsWindowEnabled($ui.Window) -and [LinoSetupUi]::OwnedPicker($ui.Window,[uint32]$ui.Process.Id) -eq [IntPtr]::Zero } 15 'Browse cancellation'
if([LinoSetupUi]::Text($ui.Edit) -cne $default){throw 'Canceling Browse changed the path.'}
[LinoSetupUi]::SetWindowText($ui.Edit,$target)|Out-Null
[LinoSetupUi]::Command($ui.Window,2)|Out-Null
if(!$ui.Process.WaitForExit(15000) -or $ui.Process.ExitCode -ne 1602 -or (Test-Path -LiteralPath $target) -or (Test-Path -LiteralPath $registry)){throw 'Cancel Setup mutated data or launched install.'}
Write-Host 'PASS actual path dialog default, native Browse open/cancel, edited path Setup Cancel: no installation.'

# Actual visible Setup, edited Unicode path with spaces, explicit Install.
$ui=Launch-Dialog $first (Join-Path $root 'first-interactive.log')
if(![LinoSetupUi]::SetWindowText($ui.Edit,$target) -or [LinoSetupUi]::Text($ui.Edit) -cne $target){throw 'Actual path edit did not accept exact Unicode destination.'}
if(![LinoSetupUi]::Command($ui.Window,1)){throw 'Could not invoke actual Install button.'}
try {
  $done=Wait-Until { $h=[LinoSetupUi]::Find([uint32]$ui.Process.Id,$false);if($h -ne [IntPtr]::Zero){$h}else{if($ui.Process.HasExited){throw "Interactive Setup exited early ($($ui.Process.ExitCode))."}} } 150 'actual installation completion'
}catch{Dump-OwnedSetup $ui $target;throw}
$doneText=[LinoSetupUi]::AllText($done)
if($doneText -notmatch 'installed successfully'){[LinoSetupUi]::Command($done,1)|Out-Null;throw "Unexpected Setup dialog: $doneText"}
Write-Host "Actual wrapper success dialog: $doneText"
# Close the verified OK-only native message using its title-bar action.
# Sending synthetic WM_COMMAND IDOK can be ignored by modern MessageBox hosts.
if(![LinoSetupUi]::PostMessage($done,0x10,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Cannot close verified Setup completion dialog.'}
if(!$ui.Process.WaitForExit(20000)){Dump-OwnedSetup $ui $target;throw 'Interactive Setup did not exit after closing its success dialog.'}
if($ui.Process.ExitCode -ne 0){throw "Interactive Setup success dialog returned nonzero exit $($ui.Process.ExitCode)."}
Assert-Installed $target '0.1.13';Test-Shortcuts $target $true
Write-Host 'PASS actual UI custom Unicode/spaced path installation, original Velopack registration and shortcuts.'

# Existing install dialog is locked; refusing alternate location does not
# duplicate installation. Upgrade with the current package manifest at same root.
$ui=Launch-Dialog $second
if([LinoSetupUi]::Text($ui.Edit) -cne $target -or [LinoSetupUi]::IsWindowEnabled($ui.Browse) -or (([LinoSetupUi]::GetWindowLong($ui.Edit,-16) -band 0x800) -eq 0)){throw 'Existing installation did not retain its read-only destination.'}
[LinoSetupUi]::Command($ui.Window,2)|Out-Null
if(!$ui.Process.WaitForExit(15000) -or $ui.Process.ExitCode -ne 1602){throw 'Upgrade dialog Cancel failed.'}
Assert-Installed $target '0.1.13'
$alternate=Join-Path $root 'duplicate app'
if((Run-Silent $second $alternate $null) -eq 0 -or (Test-Path -LiteralPath $alternate)){throw 'Setup permitted duplicate destination for existing installation.'}
# Existing explicit browser registration path is modeled without changing OS
# UserChoice. Same-location upgrade must not change it.
$registration='HKCU:\Software\Classes\LinoBrowser.Windows.URL\shell\open\command'
New-Item -Path $registration -Force|Out-Null
$registeredCommand='"{0}" "%1"' -f (Join-Path $target 'current\LinoBrowser.exe')
Set-Item -Path $registration -Value $registeredCommand
$upgradeLog=Join-Path $root 'upgrade.log'
if((Run-Silent $second $null $upgradeLog) -ne 0){if(Test-Path -LiteralPath $upgradeLog){Get-Content -LiteralPath $upgradeLog -Tail 20};throw 'Same-location upgrade failed.'}
Assert-Installed $target '0.1.14';Test-Shortcuts $target $true
if((Get-Item -LiteralPath $registration).GetValue('') -cne $registeredCommand){throw 'Same-root upgrade changed explicit browser protocol registration.'}
if((Run-Silent $first $null $null) -eq 0){throw 'Older package was not refused.'}
Assert-Installed $target '0.1.14'
Write-Host 'PASS previous path read-only, Cancel unchanged, alternate/downgrade refused, actual same-root Velopack upgrade, preserved browser data and protocol command.'

# Real registered updater owns uninstall. The browser data folder must remain.
$quit=Start-Process -FilePath (Join-Path $target 'Update.exe') -ArgumentList @('--uninstall','--silent') -WindowStyle Hidden -PassThru
if(!$quit.WaitForExit(120000) -or $quit.ExitCode -ne 0){throw 'Actual Velopack uninstall failed.'}
$null=Wait-Until { (!(Test-Path -LiteralPath $registry)) -and (!(Test-Path -LiteralPath (Join-Path $target 'current/LinoBrowser.exe'))) } 35 'registered uninstall and payload removal'
Test-Shortcuts $target $false
if([IO.File]::ReadAllText($sentinel) -ne $marker){throw 'Uninstall erased browser data sentinel.'}
Write-Host 'PASS actual Velopack quiet uninstall removes registration, payload and shortcuts, preserves browser data.'