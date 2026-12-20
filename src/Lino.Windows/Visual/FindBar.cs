using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Lino.Windows.Engine;

namespace Lino.Windows;

public partial class MainWindow
{
    private TextBlock findCount = null!;
    private TabPageState? agentFindDocument;
    private Button findPrevious = null!, findNext = null!;
    private readonly DispatcherTimer findDebounce = new() { Interval=TimeSpan.FromMilliseconds(110) };

    private void BindFindBar()
    {
        var label=L("Find in page","在页面中查找");
        FindText.ToolTip=label;
        FindText.Margin=new Thickness(0,0,8,0);
        AutomationProperties.SetName(FindText,label);

        findCount=Label("",12,"Secondary");
        findCount.MinWidth=56;findCount.MaxWidth=100;
        findCount.Margin=new Thickness(8,0,4,0);
        findCount.TextAlignment=TextAlignment.Center;
        AutomationProperties.SetLiveSetting(findCount,AutomationLiveSetting.Polite);
        FindActions.Children.Add(findCount);
        findPrevious=IconButton("Up",L("Previous match","上一个匹配项"),()=>RunFindStep(true));
        findNext=IconButton("Down",L("Next match","下一个匹配项"),()=>RunFindStep(false));
        FindActions.Children.Add(findPrevious);
        FindActions.Children.Add(findNext);
        FindActions.Children.Add(IconButton("Close",L("Close find bar","关闭查找"),()=>CloseFind(restoreFocus:true)));
        UpdateFindCount("");
        findDebounce.Tick+=(_,_)=>{
            findDebounce.Stop();
            if(FindBar.IsVisible && FindText.Text.Length>0 && EnsureAgentFindDocument())_=Surface.HighlightFindAsync(FindText.Text);
        };
        FindText.TextChanged+=(_,_)=>QueueFind();
        FindText.PreviewKeyDown+=(_,e)=>{
            switch(e.Key)
            {
                case Key.Enter: RunFindStep(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); break;
                case Key.Up: RunFindStep(true); break;
                case Key.Down: RunFindStep(false); break;
                case Key.Escape: CloseFind(restoreFocus:true); break;
                default: return;
            }
            e.Handled=true;
        };
        Surface.FindChanged+=state=>{
            if(!FindBar.IsVisible||Active?.Id.ToString()!=state.TabId||FindText.Text!=state.Text)return;
            UpdateFindCount(
                state.Text.Length==0?"":!state.Available?L("Unavailable","不可用"):
                state.Count==0?L("No matches","无匹配"):$"{state.Index} / {state.Count}",
                state.Available&&state.Count>0);
        };
        Closed+=(_,_)=>findDebounce.Stop();
    }

    private void OpenFind()
    {
        if(Active==null)return;
        bool opening=!FindBar.IsVisible;
        FindBar.Visibility=Visibility.Visible;
        if(opening)LinoMotion.RevealOpacity(FindBar,.65,LinoMotion.Control);
        FindText.Focus();
        FindText.SelectAll();
    }

    private void OpenAgentFind(TabPageState document,string query)
    {
        CloseFind();
        agentFindDocument=document;
        OpenFind();
        FindText.Text=query;
        FindText.SelectAll();
    }

    private bool EnsureAgentFindDocument()
    {
        if(agentFindDocument is not { } document ||
           Active is { } tab && ReferenceEquals(ReadAgentTabDocument(tab.Id),document))return true;
        CloseFind();
        return false;
    }

    private void QueueFind()
    {
        if(!FindBar.IsVisible)return;
        findDebounce.Stop();
        if(FindText.Text.Length==0)
        {
            Surface.StopFind();
            UpdateFindCount("");
        }
        else
        {
            UpdateFindCount("…");
            findDebounce.Start();
        }
    }

    private void RunFindStep(bool backwards)
    {
        if(!FindBar.IsVisible||FindText.Text.Length==0||!EnsureAgentFindDocument())return;
        findDebounce.Stop();
        _=Surface.FindAsync(FindText.Text,backwards);
    }

    private void UpdateFindCount(string text,bool canStep=false)
    {
        findCount.Text=text;
        findPrevious.IsEnabled=findNext.IsEnabled=canStep;
    }

    private void SyncFindNavigation(TabPageState current,TabPageState? prior)
    {
        if(!FindBar.IsVisible||FindText.Text.Length==0||!EnsureAgentFindDocument())return;
        if(current.IsLoading)
        {
            findDebounce.Stop();
            UpdateFindCount("…");
        }
        else if(!string.IsNullOrEmpty(current.Error))UpdateFindCount(L("Unavailable","不可用"));
        else if(prior?.IsLoading==true)QueueFind();
    }

    private void CloseFind(bool restoreFocus=false)
    {
        agentFindDocument=null;
        if(FindBar.Visibility!=Visibility.Visible)return;
        findDebounce.Stop();
        FindBar.Visibility=Visibility.Collapsed;
        Surface.StopFind();
        FindText.Clear();
        UpdateFindCount("");
        if(restoreFocus&&!Surface.FocusSelectedPage())AddressDisplay.Focus();
    }
}
