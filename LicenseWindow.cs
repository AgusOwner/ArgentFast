using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArgentFast;

/// <summary>Ventana de activación. DialogResult es true cuando el servidor acepta la licencia.</summary>
public sealed class LicenseWindow : Window
{
    /// <summary>Intentos con la licencia guardada: al iniciar sesión la red puede tardar.</summary>
    const int Attempts = 5;

    readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MinHeight = 40 };
    readonly TextBox _key = new() { FontSize = 14, Padding = new Thickness(8, 6, 8, 6), MaxLength = 120 };
    readonly Button _activate = new() { Content = "Activar", IsDefault = true, MinWidth = 110 };

    public LicenseWindow()
    {
        Title = "ArgentFast - Licencia";
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/ArgentFast.ico"));
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = (Brush)FindResource("Bg");
        _status.Foreground = (Brush)FindResource("Sub");
        _key.Background = (Brush)FindResource("Card");
        _key.Foreground = _key.CaretBrush = (Brush)FindResource("Text");
        _key.BorderBrush = (Brush)FindResource("Accent");

        var exit = new Button { Content = "Salir", IsCancel = true, MinWidth = 90, Margin = new Thickness(10, 0, 0, 0) };
        var discord = new Button { Content = "Discord", Style = (Style)FindResource("Link"), HorizontalAlignment = HorizontalAlignment.Center };
        discord.Click += (_, _) => Links.OpenDiscord();
        _activate.Style = (Style)FindResource("Primary");
        _activate.Click += async (_, _) => await ActivateAsync();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 12) };
        buttons.Children.Add(_activate);
        buttons.Children.Add(exit);

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/logo.png")), Width = 96, Height = 96, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(_status);
        panel.Children.Add(_key);
        panel.Children.Add(buttons);
        panel.Children.Add(discord);
        Content = panel;

        _status.Text = "Escribe tu licencia para usar ArgentFast.";
        _key.Text = License.SavedKey();
        Loaded += async (_, _) =>
        {
            _key.Focus();
            if (_key.Text.Length > 0) await ActivateAsync(Attempts);
        };
    }

    async Task ActivateAsync(int attempts = 1)
    {
        var key = _key.Text.Trim();
        if (key.Length == 0 || !_activate.IsEnabled) return;
        _activate.IsEnabled = _key.IsEnabled = false;
        _status.Text = "Comprobando la licencia…";

        var result = await License.CheckAsync(key);
        for (int i = 1; i < attempts && result.Offline; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            result = await License.CheckAsync(key);
        }

        if (!IsVisible) return; // se cerró mientras se comprobaba
        if (result.Ok)
        {
            License.Remember(key);
            DialogResult = true;
            return;
        }
        _status.Text = result.Message;
        if (result.Outdated && await UpdateAsync()) return;
        _activate.IsEnabled = _key.IsEnabled = true;
        _key.Focus();
    }

    /// <summary>Una versión retirada no llega a la ventana principal: se actualiza desde aquí.</summary>
    async Task<bool> UpdateAsync()
    {
        if (Environment.GetCommandLineArgs().Contains("--updated")) return false; // sin bucles
        try
        {
            if (await Updater.CheckAsync() is not { } release) return false;
            await Updater.InstallAsync(release, new Progress<double>(p => _status.Text = $"Descargando la versión nueva… {p:P0}"));
            DialogResult = false; // cierra esta copia; la nueva ya se abrió
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Error al actualizar (" + ex.GetType().Name + ").");
            _status.Text = "Esta versión ya no es válida. Pide la versión nueva en nuestro Discord.";
            return false;
        }
    }
}
