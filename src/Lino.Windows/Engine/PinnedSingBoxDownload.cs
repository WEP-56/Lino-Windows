using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace Lino.Windows.Engine;

// The only automatic source is the exact official pinned archive, fetched
// solely after the user's explicit Get runtime action. Downloading it does
// not launch a process or change the system proxy or installed trust.
internal static class PinnedSingBoxDownload
{
    internal const string ArchiveName="sing-box-1.14.7-windows-amd64.zip";
    private const string Source="https://github.com/SagerNet/sing-box/releases/download/v1.14.7/"+ArchiveName;
    private const int MaxArchiveBytes=40_000_000;

    internal static async Task<string> AcquireAsync(CancellationToken caller)
    {
        if(!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new PlatformNotSupportedException("The pinned runtime is Windows x64 only.");
        caller.ThrowIfCancellationRequested();
        // An explicitly packaged archive takes priority if present; it still
        // goes through the exact same SHA-256/path checks on every selection.
        string bundled=Path.Combine(AppContext.BaseDirectory,"Runtime",ArchiveName);
        if(File.Exists(bundled))
        {
            await VerifyAsync(bundled,caller).ConfigureAwait(false);
            return bundled;
        }
        var local=PinnedSingBoxRelease.ValidateDirectory(
            new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        var app=PinnedSingBoxRelease.ValidateDirectory(Directory.CreateDirectory(Path.Combine(local.FullName,"LinoBrowser")));
        var cache=PinnedSingBoxRelease.ValidateDirectory(Directory.CreateDirectory(Path.Combine(app.FullName,"Runtime")));
        return await AcquireInDirectoryAsync(cache,caller).ConfigureAwait(false);
    }

    // The product calls this only with its validated local Runtime cache;
    // hosted tests can pass their own freshly created disposable directory.
    internal static async Task<string> AcquireInDirectoryAsync(DirectoryInfo directory,CancellationToken caller)
    {
        directory=PinnedSingBoxRelease.ValidateDirectory(directory);
        string target=Path.Combine(directory.FullName,ArchiveName);
        caller.ThrowIfCancellationRequested();
        if(File.Exists(target))
        {
            // Never overwrite an existing invalid or untrusted file.
            await VerifyAsync(target,caller).ConfigureAwait(false);
            return target;
        }
        string staging=Path.Combine(directory.FullName,".sing-box-download-"+Guid.NewGuid().ToString("N")+".partial");
        bool created=false;
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(caller);
            limit.CancelAfter(TimeSpan.FromSeconds(100));
            var token=limit.Token;
            using var handler=new HttpClientHandler
            {
                AllowAutoRedirect=false,UseCookies=false,Credentials=null,
                DefaultProxyCredentials=null,PreAuthenticate=false,AutomaticDecompression=DecompressionMethods.None
            };
            using var http=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
            Uri current=new(Source);
            for(int redirects=0;;redirects++)
            {
                token.ThrowIfCancellationRequested();
                using var request=new HttpRequestMessage(HttpMethod.Get,current);
                request.Headers.UserAgent.ParseAdd("Lino-Windows-Runtime/1");
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
                if(response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if(redirects>=3 || response.Headers.Location is not { } location ||
                        !Uri.TryCreate(current,location,out var redirected) || !IsOfficialAssetRedirect(redirected))
                        throw new InvalidDataException("The official release returned an unexpected redirect.");
                    current=redirected;
                    continue;
                }
                if(response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count!=0 ||
                    response.Content.Headers.ContentLength is <1 or >MaxArchiveBytes)
                    throw new InvalidDataException("The official runtime download returned an invalid response.");
                using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                    64*1024,FileOptions.Asynchronous|FileOptions.SequentialScan))
                {
                    created=true;
                    using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    byte[] bytes=new byte[64*1024];
                    long size=0;
                    for(;;)
                    {
                        int count=await input.ReadAsync(bytes.AsMemory(),token).ConfigureAwait(false);
                        if(count==0) break;
                        size+=count;
                        if(size>MaxArchiveBytes) throw new InvalidDataException("The runtime download exceeded its size limit.");
                        await output.WriteAsync(bytes.AsMemory(0,count),token).ConfigureAwait(false);
                    }
                    if(size==0 || (response.Content.Headers.ContentLength is long declared && size!=declared))
                        throw new InvalidDataException("The runtime download was incomplete.");
                    await output.FlushAsync(token).ConfigureAwait(false);
                }
                await VerifyAsync(staging,token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                PinnedSingBoxRelease.ValidateDirectory(directory);
                try
                {
                    File.Move(staging,target,overwrite:false); // Atomic same-directory publication; no replacement.
                    created=false;
                }
                catch(IOException) when(File.Exists(target)) { /* A concurrent valid acquire won; verify below. */ }
                await VerifyAsync(target,token).ConfigureAwait(false);
                return target;
            }
        }
        catch(OperationCanceledException) when(caller.IsCancellationRequested) {throw;}
        catch(Exception error) when(error is HttpRequestException or IOException or OperationCanceledException or
            InvalidOperationException)
        {
            // GitHub asset redirects may carry time-limited authentication query
            // values. Never surface the original network exception or URI.
            throw new InvalidDataException("The pinned official runtime could not be downloaded or verified.");
        }
        finally
        {
            // Remove only this attempt's uniquely named temporary file.
            if(created && File.Exists(staging)) File.Delete(staging);
        }
    }

    internal static bool IsOfficialAssetRedirect(Uri location) =>
        location.IsAbsoluteUri && location.Scheme==Uri.UriSchemeHttps && location.Port==443 &&
        location.UserInfo.Length==0 && location.Fragment.Length==0 &&
        location.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";

    private static Task VerifyAsync(string path,CancellationToken caller)=>Task.Run(()=>{
        caller.ThrowIfCancellationRequested();
        using var verified=PinnedSingBoxRelease.OpenVerifiedArchive(path);
        caller.ThrowIfCancellationRequested();
    },caller);
}
