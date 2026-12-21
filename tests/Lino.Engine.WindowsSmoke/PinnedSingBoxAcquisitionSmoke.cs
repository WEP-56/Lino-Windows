using System.IO;
using System.Text;
using Lino.Windows.Engine;

namespace Lino.Engine.WindowsSmoke;

internal static class PinnedSingBoxAcquisitionSmoke
{
    internal const string Switch="--hosted-runtime-acquisition";
    internal static async Task<int> RunAsync()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="WEP-56/Lino-Windows" ||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="workflow_dispatch" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!=
                "WEP-56/Lino-Windows/.github/workflows/windows-runtime-acquisition.yml@refs/heads/main")
            throw new InvalidOperationException("Requires its dedicated disposable GitHub-hosted main workflow.");
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token=limit.Token;
        foreach(var url in new[]{"https://example.com/asset","http://release-assets.githubusercontent.com/asset",
            "https://127.0.0.1/a","https://release-assets.githubusercontent.com:444/a",
            "https://user@release-assets.githubusercontent.com/a","https://release-assets.githubusercontent.com/a#x"})
            if(PinnedSingBoxDownload.IsOfficialAssetRedirect(new Uri(url)))
                throw new InvalidOperationException("Unexpected runtime redirect host/authority was allowed.");
        if(!PinnedSingBoxDownload.IsOfficialAssetRedirect(new Uri("https://release-assets.githubusercontent.com/fixture?synthetic=1")))
            throw new InvalidOperationException("Official GitHub release asset redirect was rejected.");
        var directory=Directory.CreateTempSubdirectory("Lino-Acquisition-Fixture-");
        try
        {
            string target=Path.Combine(directory.FullName,PinnedSingBoxDownload.ArchiveName);
            byte[] corrupt=Encoding.ASCII.GetBytes("owned corrupt fixture; not an archive");
            await File.WriteAllBytesAsync(target,corrupt,token);
            bool denied=false;
            try {await PinnedSingBoxDownload.AcquireInDirectoryAsync(directory,token);}
            catch(InvalidDataException) {denied=true;}
            if(!denied || !(await File.ReadAllBytesAsync(target,token)).AsSpan().SequenceEqual(corrupt) ||
                directory.EnumerateFileSystemInfos().Count()!=1)
                throw new InvalidOperationException("A corrupt existing archive was overwritten, accepted, or left staging bytes.");
            File.Delete(target);
            using(var cancel=new CancellationTokenSource())
            {
                cancel.Cancel();
                bool cancelled=false;
                try {await PinnedSingBoxDownload.AcquireInDirectoryAsync(directory,cancel.Token);}
                catch(OperationCanceledException) {cancelled=true;}
                if(!cancelled || directory.EnumerateFileSystemInfos().Any())
                    throw new InvalidOperationException("Pre-cancelled acquire created a file.");
            }
            string acquired=await PinnedSingBoxDownload.AcquireInDirectoryAsync(directory,token);
            if(acquired!=target || !File.Exists(target) || directory.EnumerateFileSystemInfos().Count()!=1)
                throw new InvalidOperationException("Pinned acquisition did not atomically publish one exact archive.");
            using(var verified=PinnedSingBoxRelease.OpenVerifiedArchive(acquired))
                if(verified.Length is <1 or >40_000_000)
                    throw new InvalidOperationException("Pinned runtime size/hash check did not succeed.");
            var write=File.GetLastWriteTimeUtc(target);
            string reused=await PinnedSingBoxDownload.AcquireInDirectoryAsync(directory,token);
            if(reused!=target || File.GetLastWriteTimeUtc(target)!=write ||
                directory.EnumerateFileSystemInfos().Count()!=1)
                throw new InvalidOperationException("Using verified cache rewrote its archive or created a second file.");
            Console.WriteLine("PASS explicit runtime acquisition: official GitHub HTTPS release, pinned ZIP SHA, atomic publication, exact cache reuse, corrupt no overwrite, cancel no file");
            return 0;
        }
        finally {directory.Delete(recursive:true);}
    }
}
