using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Lino.Core;
namespace Lino.Windows;

public partial class MainWindow
{
    private Popup? addressPopup;
    private StackPanel? addressSuggestionList;
    private List<(SuggestionRow Row,string Url)> addressRows=[];
    private int addressIndex=-1;
    private void CloseAddressSuggestions(){if(addressPopup!=null)addressPopup.IsOpen=false;addressPopup=null;addressSuggestionList=null;addressRows=[];addressIndex=-1;}
    private IReadOnlyList<HistoryEntry> RankedLauncherHistory(string query)
    {
        const int limit = 5;
        if (query.Length == 0) return store.GetHistory(Space.Id, limit:limit);
        var ranked = LauncherHistoryRanker.Rank(store.GetHistory(Space.Id,limit:LauncherHistoryRanker.CandidateLimit),
            query,limit,DateTimeOffset.UtcNow);
        // Preserve previous literal lookup for older hits outside the ranking window.
        return ranked.Count > 0 ? ranked : store.GetHistory(Space.Id,query,limit);
    }

    private void RefreshAddressSuggestions(){
        if(AddressEdit.Visibility!=Visibility.Visible){CloseAddressSuggestions();return;}
        var query=AddressEdit.Text.Trim();var matches=store.GetBookmarks(Space.Id,query,3).Select(b=>(Icon:"Bookmark",b.Title,b.Url))
            .Concat(RankedLauncherHistory(query).Select(h=>(Icon:"History",h.Title,h.Url))).DistinctBy(r=>r.Url).Take(6).ToList();
        if(AddressBar.AISuggestions(query,settings,Space).FirstOrDefault() is {Url:{ } aiUrl,Engine:var engine} &&
            !matches.Any(m=>m.Url.Equals(aiUrl.AbsoluteUri,StringComparison.OrdinalIgnoreCase)))
            matches.Add(("Search",L("Ask ","问 ")+engine,aiUrl.AbsoluteUri));
        if(matches.Count==0){CloseAddressSuggestions();return;}
        var list=addressSuggestionList??=new StackPanel();
        list.Children.Clear();
        addressRows.Clear();
        addressIndex=-1;
        if(addressPopup is null)
        {
            var scroll=new ScrollViewer{Content=list,MaxHeight=312,Focusable=false,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            var surface=new Border{Child=scroll,CornerRadius=new CornerRadius(0),
                Padding=new Thickness(4),BorderThickness=new Thickness(1),SnapsToDevicePixels=true};
            // Separate HWND: paint its entire rectangular client area with an opaque brush.
            surface.Background=(Brush)FindResource("LinoSurfaceFlyout");
            surface.SetResourceReference(Border.BorderBrushProperty,"LinoCardStroke");
            surface.SetBinding(WidthProperty,new System.Windows.Data.Binding(nameof(ActualWidth)){Source=AddressWell});
            surface.MinWidth=170;
            addressPopup=new Popup{
                Placement=PlacementMode.Custom,PlacementTarget=AddressWell,Child=surface,
                CustomPopupPlacementCallback=LinoPopupChrome.Lead,
                AllowsTransparency=false,StaysOpen=true,PopupAnimation=PopupAnimation.None
            };
        }
        foreach(var r in matches)
        {
            var row=MakeSuggestionRow(r.Icon,r.Title,r.Url,()=>SubmitInlineAddress(r.Url));
            list.Children.Add(row.Button);
            addressRows.Add((row,r.Url));
        }
        addressPopup.IsOpen=true;
    }
    private bool HandleAddressSuggestions(Key key){
        if(addressPopup?.IsOpen!=true||addressRows.Count==0)return false;
        if(key==Key.Enter&&addressIndex>=0){SubmitInlineAddress(addressRows[addressIndex].Url);return true;}
        if(key is not (Key.Up or Key.Down))return false;
        addressIndex=key==Key.Down?(addressIndex+1)%addressRows.Count:addressIndex<=0?addressRows.Count-1:addressIndex-1;
        for(int i=0;i<addressRows.Count;i++)PaintSuggestion(addressRows[i].Row,i==addressIndex,scrollIntoView:i==addressIndex);
        return true;
    }
    private sealed record SuggestionRow(Button Button,Border Indicator);
    private SuggestionRow MakeSuggestionRow(string icon,string title,string subtitle,Action select)
    {
        var row=new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(10)});
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(27)});
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var indicator=new Border{Width=3,Height=18,CornerRadius=new CornerRadius(1.5),Opacity=0,
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        indicator.SetResourceReference(BackgroundProperty,"LinoAccent");row.Children.Add(indicator);
        var symbol=Glyph(icon,16,"LinoTextSecondary");
        symbol.HorizontalAlignment=HorizontalAlignment.Left;
        Grid.SetColumn(symbol,1);row.Children.Add(symbol);
        var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var lead=Label(string.IsNullOrWhiteSpace(title)?subtitle:title,13,"LinoTextPrimary");
        lead.FontWeight=FontWeights.Medium;labels.Children.Add(lead);
        if(subtitle.Length>0 && subtitle!=lead.Text)labels.Children.Add(Label(subtitle,11,"LinoTextSecondary"));
        Grid.SetColumn(labels,2);row.Children.Add(labels);
        var button=new Button{Content=row,Padding=new Thickness(5,3,9,3),Focusable=false,MinHeight=40,
            HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,1,0,0)};
        button.SetResourceReference(StyleProperty,"ChromeButton");
        AutomationProperties.SetName(button,subtitle.Length==0 || subtitle==lead.Text?lead.Text:lead.Text+" · "+subtitle);
        button.Click+=(_,_)=>select();
        return new(button,indicator);
    }

    private static void PaintSuggestion(SuggestionRow row,bool selected,bool scrollIntoView=false)
    {
        if(selected)row.Button.SetResourceReference(BackgroundProperty,"LinoStateSelected");
        else row.Button.Background=Brushes.Transparent;
        if(row.Indicator.Opacity!=(selected?1:0))LinoMotion.FadeTo(row.Indicator,selected?1:0);
        if(scrollIntoView)row.Button.BringIntoView();
    }
}
