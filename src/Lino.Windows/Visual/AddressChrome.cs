using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Lino.Core;

namespace Lino.Windows;

public partial class MainWindow
{
    private Button? compactAddressField,compactAddressCopy;
    private (Guid Space,Guid Tab,string Url,bool Copied)? addressFeedback;
    private DispatcherTimer? addressFeedbackTimer;

    private void BindAddressActions()
    {
        AddressEdit.SetValue(Border.CornerRadiusProperty,new CornerRadius(16));
        ToolbarLayout.SizeChanged+=(_,_)=>UpdateAddressCapsuleInsets();
        NavButtons.SizeChanged+=(_,_)=>UpdateAddressCapsuleInsets();
        ToolbarActions.SizeChanged+=(_,_)=>UpdateAddressCapsuleInsets();
        AddressCopy.Click+=(_,_)=>CopyActiveAddress();
        AutomationProperties.SetName(AddressCopy,L("Copy URL","复制网址"));
        AutomationProperties.SetLiveSetting(CaptionAddressFeedback,AutomationLiveSetting.Polite);
        addressFeedbackTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};
        addressFeedbackTimer.Tick+=(_,_)=>{
            addressFeedbackTimer.Stop();
            addressFeedback=null;
            if(ready)RefreshAddressChrome(Active);
        };
        Closed+=(_,_)=>addressFeedbackTimer.Stop();
    }

    private void UpdateAddressCapsuleInsets()
    {
        // Center within this browser lane, including its reserved caption area.
        // Under space pressure, favor editing width over perfect centering.
        double caption=ReferenceEquals(Toolbar.Parent,ToolbarDock)?Math.Max(0,ToolbarDock.Margin.Right-ToolbarDock.Margin.Left):0;
        double navigation=NavButtons.ActualWidth+NavButtons.Margin.Left+NavButtons.Margin.Right;
        double actions=ToolbarActions.ActualWidth+ToolbarActions.Margin.Left+ToolbarActions.Margin.Right;
        bool expandedSidebar=ReferenceEquals(Toolbar.Parent,ToolbarDock)&&EffectiveSidebar&&!fullscreen;
        double maxField=AddressCapsuleLayout.MaxAddressWidth(expandedSidebar);
        if(AddressWell.MaxWidth!=maxField)AddressWell.MaxWidth=maxField;
        if(navigation>0&&actions>0)
        {
            double maxGroup=maxField+navigation+actions;
            if(AddressCommandGroup.MaxWidth!=maxGroup)AddressCommandGroup.MaxWidth=maxGroup;
        }
        var (left,right)=AddressCapsuleLayout.Insets(ToolbarLayout.ActualWidth,navigation,actions,caption,expandedSidebar);
        var insets=new Thickness(left,0,right,0);
        if(AddressCommandGroup.Margin!=insets)AddressCommandGroup.Margin=insets;
    }

    private void ToggleFullAddress()
    {
        settings.ShowFullAddress=!settings.ShowFullAddress;
        SaveSettings();
    }

    private void CopyActiveAddress()
    {
        if(Active is not {} tab||IsNewTab(tab))return;
        var (url,_)=LocalDetails(tab);
        if(string.IsNullOrWhiteSpace(url))return;
        bool copied;
        try{Clipboard.SetText(url,TextDataFormat.UnicodeText);copied=true;}
        catch(ExternalException){copied=false;}
        addressFeedback=(Space.Id,tab.Id,url,copied);
        RefreshAddressChrome(tab);
        if(CaptionAddressFeedback.IsVisible)
            UIElementAutomationPeer.FromElement(CaptionAddressFeedback)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        addressFeedbackTimer?.Stop();
        addressFeedbackTimer?.Start();
    }

    private void BuildCompactAddress()
    {
        var panel=new Grid{MinHeight=32};
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        panel.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        compactAddressField=new Button{HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(8,0,3,0)};
        compactAddressField.SetResourceReference(StyleProperty,"AddressFieldButton");
        compactAddressField.Click+=(_,_)=>OpenLauncher(edit:true);
        panel.Children.Add(compactAddressField);
        compactAddressCopy=IconButton("Link",L("Copy URL","复制网址"),CopyActiveAddress);
        compactAddressCopy.Width=24;compactAddressCopy.Height=24;compactAddressCopy.MinHeight=0;
        compactAddressCopy.Margin=new Thickness(0,0,4,0);
        Grid.SetColumn(compactAddressCopy,1);panel.Children.Add(compactAddressCopy);
        var well=new Border{Child=panel,CornerRadius=new CornerRadius(8),Margin=new Thickness(0,4,0,12)};
        well.SetResourceReference(StyleProperty,"AddressRecess");
        BindLinkDrop(well);
        CompactAddressSlot.Children.Add(well);
    }

    private void RefreshAddressChrome(TabState? tab)
    {
        var details=IsHomePage(tab)?default:LocalDetails(tab!);
        bool showNotice=tab!=null&&addressFeedback is {} feedback&&feedback.Space==Space.Id&&feedback.Tab==tab.Id&&feedback.Url==details.Url;
        bool copied=showNotice&&addressFeedback!.Value.Copied;
        string? message=showNotice
            ?copied?L("Link copied","已复制链接"):L("Clipboard unavailable","剪贴板暂不可用")
            :null;
        var placeholder=L("Search the web or enter URL…","搜索网页或输入网址…");
        var visual=details.Url==null?new AddressPresentation(placeholder,null)
            :AddressPresentation.Format(details.Url,details.Title,settings.ShowFullAddress);
        string glyph=tab==null?"Search":details.Url?.StartsWith("https://",StringComparison.OrdinalIgnoreCase)==true?"Lock":"Globe";
        if(copied)glyph="Check";
        string copyHint=L("Copy URL  ·  ","复制网址  ·  ")+ShortcutBindings.Hint(settings.ShortcutOverrides,"Ctrl+Shift+C");

        void SetField(Button field)
        {
            var body=new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            body.ColumnDefinitions.Add(new ColumnDefinition());
            var icon=Glyph(glyph,14,"Secondary");icon.Margin=new Thickness(0,0,8,0);body.Children.Add(icon);
            var label=Label(message??visual.Primary,13,tab==null?"Secondary":"Ink");
            if(message==null&&visual.Title is {} title)
            {
                label.Text="";
                label.Inlines.Add(new Run(visual.Primary));
                var secondary=new Run(" / "+title);
                secondary.SetResourceReference(TextElement.ForegroundProperty,"Secondary");
                label.Inlines.Add(secondary);
            }
            Grid.SetColumn(label,1);body.Children.Add(label);
            field.Content=body;field.ToolTip=details.Url;
            AutomationProperties.SetName(field,L("Address bar","地址栏"));
            AutomationProperties.SetHelpText(field,details.Url??placeholder);
        }
        SetField(AddressDisplay);
        if(compactAddressField!=null)SetField(compactAddressField);
        AddressCopy.ToolTip=copyHint;
        AddressCopy.Content=Glyph(copied?"Check":"Link",14,"Secondary");
        AddressCopy.Visibility=!IsHomePage(tab)&&AddressEdit.Visibility!=Visibility.Visible?Visibility.Visible:Visibility.Collapsed;
        if(compactAddressCopy!=null){
            compactAddressCopy.ToolTip=copyHint;
            compactAddressCopy.Content=Glyph(copied?"Check":"Link",14,"Secondary");
            compactAddressCopy.Visibility=!IsHomePage(tab)?Visibility.Visible:Visibility.Collapsed;
        }
        CaptionAddressFeedback.Text=message??"";
        CaptionAddressFeedback.Visibility=message!=null&&!AddressDisplay.IsVisible&&compactAddressField?.IsVisible!=true
            ?Visibility.Visible:Visibility.Collapsed;
    }
}
