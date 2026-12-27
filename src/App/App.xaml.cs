using System.Windows;

namespace Wp81Signer
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // Файл можно бросить и на значок программы.
            new MainWindow(e.Args.Length > 0 ? e.Args[0] : null).Show();
        }
    }
}
