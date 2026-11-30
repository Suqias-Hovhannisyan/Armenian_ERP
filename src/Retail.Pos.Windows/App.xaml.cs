using System.Windows;

namespace Retail.Pos.Windows;

public partial class App : Application
{
    private Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(false, @"Local\ArmeniaRetailERP.WindowsPos", out var first);
        if (!first)
        {
            MessageBox.Show("Դրամարկղն արդեն բաց է։", "ArmeniaRetailERP");
            Shutdown();
            return;
        }
        try { new MainWindow().Show(); }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "ArmeniaRetailERP");
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
