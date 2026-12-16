using System.Windows.Interop;

namespace CodexLimitsWidget;

public partial class MainWindow
{
    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        AuxiliaryWindowPolicy.Apply(new WindowInteropHelper(this).Handle);
    }
}
