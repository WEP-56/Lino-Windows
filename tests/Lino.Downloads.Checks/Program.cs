using Lino.Core;
using System.Globalization;
int checks=0;
void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);checks++;Console.WriteLine("PASS "+label);}
using var db=new BrowserStore(":memory:");
var a=new SpaceState{Name="A"};var b=new SpaceState{Name="B"};
db.SaveSession(new BrowserSession{Spaces=[a,b],SelectedSpaceId=a.Id});
string file=Path.Combine(Path.GetTempPath(),"lino-retain-"+Guid.NewGuid().ToString("N")+".txt");
File.WriteAllText(file,"explicit sentinel");
try {
    Guid Add(SpaceState s,string state,string path)
    {var id=Guid.NewGuid();db.SaveDownload(id,s.Id,path,"https://files.example/get/%E4%B9%A6",state,13,20);return id;}
    var completed=Add(a,"Completed",file);
    var interrupted=Add(a,"Interrupted",@"C:\private-directory\书.txt");
    var running=Add(a,"InProgress","running.txt");var paused=Add(a,"Paused","paused.txt");var resumable=Add(a,"Resumable","resumable.txt");
    var elsewhere=Add(b,"Completed","retained.txt");
    Check(db.GetDownloads(a.Id,query:"书").Single().Id==interrupted&&db.GetDownloads(a.Id,query:"private-directory").Count==0,"search matches Windows file name, not parent directories");
    Check(db.GetDownloads(a.Id,query:"files.example").Count==5&&db.GetDownloads(a.Id,query:"%_").Count==0,"URL query is local and literal");
    Check(db.HasDownloadHistory(a.Id)&&db.HasDownloadHistory(b.Id),"history detected across two isolated spaces");
    db.ForgetDownloadHistory(b.Id,completed);
    Check(db.GetDownloads(a.Id).Any(d=>d.Id==completed)&&db.GetDownloads(b.Id).Single().Id==elsewhere,"wrong Space cannot forget a row");
    foreach(var live in new[]{running,paused,resumable})db.ForgetDownloadHistory(a.Id,live);
    Check(db.GetDownloads(a.Id).Count==5,"single delete guard rejects running, paused and resumable");
    db.ForgetDownloadHistory(a.Id,completed);
    Check(!db.GetDownloads(a.Id).Any(d=>d.Id==completed)&&File.ReadAllText(file)=="explicit sentinel","forget completed only removes metadata");
    db.ForgetDownloadHistory(a.Id);
    Check(!db.HasDownloadHistory(a.Id)&&db.GetDownloads(a.Id).Select(d=>d.Id).ToHashSet().SetEquals([running,paused,resumable]),"clear only ended rows");
    Check(db.GetDownloads(b.Id).Single().Id==elsewhere&&File.Exists(file),"bulk clear preserves other spaces and downloaded files");
    db.RecoverInterruptedDownloads();
    Check(db.GetDownloads(a.Id).All(d=>d.State=="Interrupted")&&db.HasDownloadHistory(a.Id),"restart marks orphaned running, paused and resumable rows interrupted");
    db.ForgetDownloadHistory(a.Id);
    Check(db.GetDownloads(a.Id).Count==0,"recovered rows are forgettable");
    for(int i=0;i<105;i++)Add(a,"Canceled",$"page-{i}.txt");
    var p1=db.GetDownloads(a.Id,50);var p2=db.GetDownloads(a.Id,50,50);var p3=db.GetDownloads(a.Id,50,100);
    Check(p1.Count==50&&p2.Count==50&&p3.Count==5&&p1.Concat(p2).Concat(p3).Select(d=>d.Id).Distinct().Count()==105,"pagination reaches oldest rows with stable order");
    var now=new DateTime(2026,12,18);
    Check(DownloadHistory.DateGroup(now.AddDays(-1),now,DayOfWeek.Monday)==DownloadDateGroup.Yesterday,"yesterday wins over this week");
    Check(DownloadHistory.DateGroup(now.AddDays(-3),now,DayOfWeek.Monday)==DownloadDateGroup.ThisWeek&&DownloadHistory.DateGroup(now.AddDays(-7),now,DayOfWeek.Monday)==DownloadDateGroup.LastWeek,"relative group follows local week");
    Check(DownloadHistory.DateGroup(now.AddYears(-2),now,DayOfWeek.Monday)==DownloadDateGroup.Older,"old archive grouping");
    Check(DownloadHistory.Fraction(30,20)==1&&DownloadHistory.Fraction(-10,20)==0&&DownloadHistory.Fraction(1,null)==0,"progress never overflows indeterminate or reset transfers");
    CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
    Check(DownloadHistory.FormatBytes(1536)=="1.5 KB"&&DownloadHistory.FormatBytes(1_073_741_824)=="1 GB","status formats size for small and large files");
} finally { File.Delete(file); }
Console.WriteLine($"{checks} download history checks passed.");
