using Lino.Windows;

int passed=0;
void Check(bool assertion,string caption){
    if(!assertion)throw new InvalidOperationException(caption);
    Console.WriteLine($"PASS {++passed}: {caption}");
}
var home=LauncherLayout.Measure(1180,823,true);
Check(home.HeroTop+96==home.Top&&home.ShortcutsTop==home.Top+64,"full-size Home separates the mark, editor and shortcuts");
Check(home.Inset==24&&home.Width==560,"full-size Home caps the native editor at a readable 560 DIPs");
var modal=LauncherLayout.Measure(1180,820,false);
Check(modal.Top==236&&modal.Width==home.Width,"modal and inline share the compact width with independent vertical placement");
Check(modal.ResultsHeight==320&&home.ResultsHeight==320,"suggestions have a bounded viewport");
var shortHome=LauncherLayout.Measure(225,305,true);
Check(shortHome.HeroTop+82<shortHome.Top,"small Home keeps its title above search rather than covering the editor");
Check(shortHome.Top+54<305&&shortHome.ShortcutsTop>shortHome.Top+54,"small Home retains the field with room before the shortcut tiles");
Check(shortHome.Width+2*shortHome.Inset<=225&&shortHome.Width>=185,"minimum-size docked shell has a usable launcher without overflow");
var shortModal=LauncherLayout.Measure(225,265,false);
Check(shortModal.Top<250&&shortModal.Top+54+shortModal.ResultsHeight<265,"short page modal remains on-screen including suggestions");
var invalid=LauncherLayout.Measure(double.NaN,double.PositiveInfinity,true);
Check(invalid.Width==0&&invalid.Top>=0&&invalid.ResultsHeight>=28,"early/invalid WPF layout produces finite fallback geometry");
Console.WriteLine($"{passed} production launcher geometry checks passed.");
