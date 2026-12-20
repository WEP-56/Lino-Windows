using Lino.Windows;

int checks=0;
void Check(bool condition,string caption){
    if(!condition)throw new InvalidOperationException(caption);
    Console.WriteLine($"PASS {++checks}: {caption}");
}

Check(RailPeekPolicy.Width(40,1200)==260,"minimum preview width");
Check(RailPeekPolicy.Width(500,1200)==420,"ceiling is 35% of the window at this width");
Check(RailPeekPolicy.Width(900,1800)==480,"preview never exceeds upstream static maximum");
Check(RailPeekPolicy.Width(999,500)==260,"small windows retain the 260 DIP rail");
Check(RailPeekPolicy.Width(double.NaN,double.PositiveInfinity)==260,"missing/transient dimensions do not resolve to zero");
Check(RailPeekPolicy.X(1000,260,false)==6 && RailPeekPolicy.X(1000,260,true)==734,"left/right placement uses 6 DIP insets");
Check(RailPeekPolicy.AtEdge(1,40,1000,500,false) && !RailPeekPolicy.AtEdge(24,40,1000,500,false),"left edge observes 10 DIP without mapping the page center");
Check(RailPeekPolicy.AtEdge(999,40,1000,500,true) && !RailPeekPolicy.AtEdge(980,40,1000,500,true),"mirrored right edge");
Check(!RailPeekPolicy.AtEdge(1,-1,1000,500,false)&&!RailPeekPolicy.AtEdge(999,530,1000,500,true),"caption and taskbar areas never arm the popup");
Check(RailPeekPolicy.InReach(266,490,1000,500,260,false) && !RailPeekPolicy.InReach(315,490,1000,500,260,false),"left hover remains within rail plus slack, not elsewhere in the page");
Check(RailPeekPolicy.InReach(734,490,1000,500,260,true) && !RailPeekPolicy.InReach(693,490,1000,500,260,true),"right hover uses matching slack");
Check(!RailPeekPolicy.Elapsed(null,1000,90)&&!RailPeekPolicy.Elapsed(910,999,90)&&RailPeekPolicy.Elapsed(910,1000,90),"hover only activates after dwell, leaving resets it");
Check(!RailPeekPolicy.Elapsed(860,999,140)&&RailPeekPolicy.Elapsed(860,1000,140),"brief crossing waits before dismissal");
Check(AddressPeekPolicy.IsAvailable(true,false,true,false,true),"hidden toolbar and a right sidebar allow top reveal");
Check(!AddressPeekPolicy.IsAvailable(true,false,false,false,true),"left sidebar retains the compact omnibox path");
Check(!AddressPeekPolicy.IsAvailable(true,true,true,false,true),"pinned toolbar does not duplicate itself in a popup");
Check(!AddressPeekPolicy.IsAvailable(false,false,true,false,true),"empty Home is not covered by an empty floating omnibox");
Check(!AddressPeekPolicy.IsAvailable(true,false,true,true,true) && !AddressPeekPolicy.IsAvailable(true,false,true,false,false),
    "fullscreen, minimized and unready windows do not arm the top reveal");
Check(AddressPeekPolicy.AtTop(120,13,800,580)&&!AddressPeekPolicy.AtTop(120,14,800,580),
    "address hover uses upstream's 14 DIP top band");
Check(!AddressPeekPolicy.AtTop(120,-1,800,580)&&!AddressPeekPolicy.AtTop(800,5,800,580),
    "caption and adjacent windows remain outside its top band");
Check(AddressPeekPolicy.InReach(410,52,800,580)&&!AddressPeekPolicy.InReach(410,70,800,580),
    "address hold allows only the top 50 DIP and edge slack");
Check(!AddressPeekPolicy.InReach(-12,10,800,580),"toolbar does not claim another window's pointer");
Console.WriteLine($"{checks} floating chrome geometry, eligibility, and timing checks passed.");
