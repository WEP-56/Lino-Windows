using Lino.Core;
using Lino.Core.Privacy;

internal static class ManagedProxyNodeCatalogChecks
{
    internal static int Run()
    {
        int checks=0;
        void Need(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);checks++;}
        using var store=new BrowserStore(":memory:");
        var original=store.LoadManagedProxyNodes();
        Need(original.Revision==0 && original.Nodes.Count==0,"Old store did not open an empty managed node catalog.");
        var node=new SavedManagedProxyNode(Guid.NewGuid(),"Owned typed VLESS","Vless","https://owned-node.invalid:443",
            "owned-node.invalid",null,Convert.ToBase64String(new byte[]{1,2,3,4}));
        string digest=SavedManagedProxyNodes.BindingDigest(node);
        foreach(var modified in new[]{
            node with {Id=Guid.NewGuid()},node with {Name="Changed label"},
            node with {Endpoint="https://different-node.invalid:443"},node with {TlsServerName="different-name.invalid"},
            node with {Protocol="VMess"}
        })
            Need(SavedManagedProxyNodes.BindingDigest(modified)!=digest,"Protected binding did not change with route/identity metadata.");
        var ss=node with {Id=Guid.NewGuid(),Name="Owned SS",Protocol="Shadowsocks",TlsServerName=null,Cipher="aes-128-gcm"};
        Need(SavedManagedProxyNodes.BindingDigest(ss)!=SavedManagedProxyNodes.BindingDigest(ss with {Cipher="aes-256-gcm"}),
            "Shadowsocks cipher not bound to protected payload.");
        var saved=store.SaveManagedProxyNodes(original,[node,ss]);
        Need(saved.Revision==1 && store.LoadManagedProxyNodes().Nodes.SequenceEqual([node,ss]),"Protected node catalog CAS roundtrip failed.");
        bool stale=false;
        try {store.SaveManagedProxyNodes(original,[]);}catch(BrowserStateConflictException){stale=true;}
        Need(stale && store.LoadManagedProxyNodes().Nodes.SequenceEqual([node,ss]),"Stale draft erased protected nodes.");
        foreach(var invalid in new[]{
            node with {Id=Guid.Empty},node with {Endpoint="https://user:secret@wrong.invalid:443"},
            node with {Protocol="custom-json"},node with {TlsServerName=null},node with {ProtectedPayload="plain-secret"},
            ss with {Cipher="none"},ss with {TlsServerName="unexpected.invalid"}
        })
        {
            bool rejected=false;
            try {store.SaveManagedProxyNodes(saved,[invalid]);}catch(FormatException){rejected=true;}
            Need(rejected && store.LoadManagedProxyNodes().Nodes.SequenceEqual([node,ss]),"Invalid protected node metadata changed the catalog.");
        }
        var ordinary=store.LoadSettings();
        var route=SavedProxyProfiles.Create("Ordinary","socks5://ordinary.invalid:1080",[]);
        ordinary.SavedProxies=[route];
        store.SaveSettings(ordinary);
        var removed=store.SaveManagedProxyNodes(saved,[]);
        Need(removed.Nodes.Count==0 && store.LoadSettings().SavedProxies.SequenceEqual([route]),
            "Removing saved advanced nodes changed ordinary proxy settings.");
        Console.WriteLine($"PASS {checks} protected advanced proxy node metadata/CAS/binding assertions");
        return checks;
    }
}
