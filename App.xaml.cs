using System.Text;
using System.Windows;

namespace ArgentFast;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Necesario para leer la salida de cmd/sc/powercfg en la página de códigos OEM (850 en español).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write("Error inesperado: " + args.Exception);
            MessageBox.Show(args.Exception.Message, "ArgentFast", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error("Error fatal: " + args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Error("Error en segundo plano: " + args.Exception.GetBaseException().Message); args.SetObserved(); };
        Log.Write($"ArgentFast {typeof(App).Assembly.GetName().Version?.ToString(3)} iniciado · {Environment.OSVersion.VersionString}");
        // Tras una actualización queda el ejecutable anterior como .old: se borra en segundo plano.
        Task.Run(Updater.CleanupOld);
        base.OnStartup(e);

        // Sin licencia válida no se abre la ventana principal. Mientras tanto, cerrar el diálogo no cierra la app.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (new LicenseWindow().ShowDialog() != true)
        {
            Shutdown();
            return;
        }
        Shortcut.CreateOnce();
        MainWindow = null; // la ventana principal la crea StartupUri
        ShutdownMode = ShutdownMode.OnMainWindowClose;
    }
}
