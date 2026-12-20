using Lino.Windows.Engine;

var state=new FindQueryState();
int checks=0;
void Check(bool ok,string what)
{
    if(!ok)throw new Exception(what);
    checks++;
}
Check(!state.Ready&&!state.IsCurrent(0),"no session before a search");
long a=state.Request("f");
long b=state.Request("fin");
Check(a!=b&&!state.IsCurrent(a)&&state.IsCurrent(b),"typed update invalidates pending request");
Check(!state.Complete(a)&&!state.Ready,"stale native completion cannot become ready");
Check(state.Complete(b)&&state.Ready,"current completion opens native reporting");
Check(state.Request("fin")==b&&state.Ready,"repeated highlights do not restart or advance");
state.Reset();
Check(state.Text==""&&!state.Ready&&!state.Complete(b),"close resets and rejects late completion");
long c=state.Request("fin");
Check(c!=b&&!state.Ready,"reopening the same text starts a new search");
var other=new FindQueryState();
long local=other.Request("other tab");
Check(other.Complete(local)&&!state.Ready,"tabs share no find readiness");
Check(state.Complete(c)&&state.Ready,"new query remains usable");
Check(FindQueryState.MatchOrdinal(1,2)==1,"first native match is already one-based");
Check(FindQueryState.MatchOrdinal(2,2)==2,"last native match keeps its ordinal");
Check(FindQueryState.MatchOrdinal(-1,0)==0,"nothing is shown active with zero matches");
Console.WriteLine($"{checks} find query state checks passed.");
