namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    public Func<string,bool>? RestrictNonProxiedWebRtcForSpace { get; set; }
    public Action<string>? WebRtcPolicyVerificationFailed { get; set; }
}
