using System.Runtime.InteropServices;
using Lino.Windows.Agent;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    internal bool NavigateAgentPage(AgentPageDocument document,string destination,Func<bool> admitted)
    {
        VerifyAccess();
        // No awaited work or queued callback between the final consent/context
        // check and native dispatch. This is a fresh GET navigation, not history
        // traversal, POST replay, or a page-script redirect.
        if(!admitted() || !IsAgentDocumentCurrent(document) ||
            !AgentContract.PageAddressAllowedFrom(document.Url,destination) || selected?.Core is not { } core)
            return false;
        try
        {
            // Browser navigation may follow normal site redirects. Never
            // automatically read or act on the resulting document.
            core.Navigate(destination);
            return true;
        }
        catch(Exception e) when(e is COMException or InvalidOperationException or ArgumentException or NotImplementedException)
        {return false;}
    }
}
