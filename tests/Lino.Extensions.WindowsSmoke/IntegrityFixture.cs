using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Lino.Windows.Extensions;

internal static partial class Program
{
    static void TamperProof(ControlledExtensionStore store,InstalledControlledExtension package)
    {
        var metadata=Path.Combine(Directory.GetParent(package.AdaptedFolder)!.FullName,"package.json");
        var file=Path.Combine(package.AdaptedFolder,"popup.html");
        var original=File.ReadAllBytes(file);
        var originalMeta=File.ReadAllBytes(metadata);
        void Rejected(string check)
        {
            try { _=store.GetInstalledImmersiveTranslate(); }
            catch(InvalidDataException) { Pass(check); return; }
            throw new InvalidOperationException(check+": altered package was accepted");
        }
        try
        {
            File.AppendAllText(file,"<!-- synthetic tamper -->");
            var json=JsonNode.Parse(originalMeta)!.AsObject();
            json["AdaptedSha256"]=DirectoryDigest(package.AdaptedFolder);
            File.WriteAllText(metadata,json.ToJsonString());
            Rejected("tampered adapted publisher file refused even with recomputed metadata digest");
        }
        finally { File.WriteAllBytes(file,original); File.WriteAllBytes(metadata,originalMeta); }
        string unexpected=Path.Combine(package.AdaptedFolder,"synthetic-unexpected");
        Directory.CreateDirectory(unexpected);
        try { Rejected("unlisted empty extension directory refused"); }
        finally { Directory.Delete(unexpected); }
        Require(store.GetInstalledImmersiveTranslate()!=null,"Restored test package not valid");
    }
    static string DirectoryDigest(string root)
    {
        var files=Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)
            .Select(p=>(file:p,name:Path.GetRelativePath(root,p).Replace('\\','/')))
            .OrderBy(p=>p.name,StringComparer.Ordinal);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var p in files)
        {
            using var stream=File.OpenRead(p.file);
            digest.AppendData(Encoding.UTF8.GetBytes(p.name+"\n"+stream.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\n"));
            digest.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }
}
