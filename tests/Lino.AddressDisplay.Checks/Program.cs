using System.Text.Json;
using Lino.Core;
using Lino.Windows;

int passed=0;
void Check(bool condition,string detail){
    if(!condition)throw new InvalidOperationException(detail);
    Console.WriteLine($"PASS {++passed}: {detail}");
}

string exact="https://WWW.Example.net:8443/path%20with%20spaces?q=x%25#frag";
var full=AddressPresentation.Format(exact," A title ",true);
Check(full.Primary==exact&&full.Title==null,"full mode leaves the precise loaded URL and has no repeated title");
var compact=AddressPresentation.Format(exact," A title  ",false);
Check(compact.Primary=="example.net"&&compact.Title=="A title","compact mode removes www., port/path and trims the title like upstream");
Check(AddressPresentation.Format("https://www2.example.net/a","",false).Primary=="www2.example.net","www2 subdomain is not confused with www.");
Check(AddressPresentation.Format("https://api.example.net/a"," \t ",false).Title==null,"empty and whitespace-only titles are omitted");
Check(AddressPresentation.Format("about:blank",null,false)==new AddressPresentation("about:blank",null),"internal address without a host stays visible");
Check(AddressPresentation.Format("https://[::1]:8080/a",null,false).Primary=="[::1]","local IPv6 label stays a host");
Check(JsonSerializer.Deserialize<BrowserSettings>("{}")!.ShowFullAddress,"old settings preserve the full-address default");
var path=Path.Combine(Path.GetTempPath(),"Lino-AddressPresentation-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(path);
try{
    string db=Path.Combine(path,"browser.db");
    using(var store=new BrowserStore(db)){
        var preferences=store.LoadSettings();
        Check(preferences.ShowFullAddress,"newly opened profile uses the upstream renderer's full-address mode");
        preferences.ShowFullAddress=false;
        store.SaveSettings(preferences);
    }
    using var reopened=new BrowserStore(db);
    Check(!reopened.LoadSettings().ShowFullAddress,"compact selection persists through real SQLite close/reopen");
}finally{Directory.Delete(path,true);}
var browserWide=AddressCapsuleLayout.Insets(1120,130,40,158);
Check(browserWide.Left==158+browserWide.Right,"wide toolbar centers the combined navigation and address against caption reserve");
var expanded=AddressCapsuleLayout.Insets(1120,96,40,158,expandedSidebar:true);
Check(expanded==(6,6),"expanded sidebar centers in visible content lane without caption compensation");
Check(AddressCapsuleLayout.MaxAddressWidth(true)==560&&AddressCapsuleLayout.MaxAddressWidth(false)==620,
    "expanded sidebar narrows the field cap while hidden sidebar retains existing width");
var floating=AddressCapsuleLayout.Insets(720,128,36,0);
Check(floating.Left==floating.Right,"floating toolbar centers the combined group without a caption reserve");
Check(AddressCapsuleLayout.Insets(360,128,40,158)==(6,6),"compact row gives the field all available space");
var medium=AddressCapsuleLayout.Insets(414,128,40,158);
Check(414-128-40-medium.Left-medium.Right==210,"partial centering preserves usable editing width");
Check(NavigationFailureText.Format("HostNameNotResolved",false).Contains("address could not be found") &&
    NavigationFailureText.Format("HostNameNotResolved",false).EndsWith("WebView2 error code: HostNameNotResolved"),
    "network error explains the cause and retains the engine status");
Check(NavigationFailureText.Format("Timeout",true).StartsWith("等待网站响应超时") &&
    NavigationFailureText.Format("Timeout",true).EndsWith("WebView2 错误代码：Timeout"),
    "Chinese navigation error retains the same engine status");
Check(NavigationFailureText.Format("CertificateExpired",false).Contains("secure connection stopped") &&
    NavigationFailureText.Format("CertificateExpired",false).EndsWith("CertificateExpired"),
    "certificate errors explain the stopped connection without an override");
Check(NavigationFailureText.Format("ValidProxyAuthenticationRequired",true).StartsWith("此代理需要身份验证"),
    "proxy authentication is distinguished from website authentication");
const string routingDetail="Lino cannot start an isolated tab.";
Check(NavigationFailureText.Format(routingDetail,true)==routingDetail,
    "pre-existing non-navigation diagnostics are not lost");
Console.WriteLine($"{passed} address presentation checks passed.");
