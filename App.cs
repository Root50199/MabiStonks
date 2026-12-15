using System.Windows;
using System.IO;
using Companion;

namespace TuanTimer;

internal static class App
{
    [STAThread]
    private static void Main()
    {
        var application = new Application();
        CompanionErrorTrace.Attach(application);
        SingleInstance? instance;
        try
        {
            instance = SingleInstance.Start("MabiStonks", application);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            CompanionErrorTrace.Report("startup", ex);
            MessageBox.Show("MabiStonks could not start or activate its existing instance.\n\n" + ex.Message,
                "MabiStonks", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (instance is null) return;
        using (instance)
        {
            application.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/MabiStonks;component/Theme.xaml", UriKind.Relative)
            });
            application.Run(new MainWindow());
        }
    }
}
