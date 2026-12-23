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
    /// <summary>Versión nueva publicada: mientras exista, esta copia solo sirve para actualizarse.</summary>
    Updater.Release? _newer;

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
        _activate.Click += async (_, _) => { if (_newer is null) await ActivateAsync(); else await InstallNewerAsync(); };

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
            if (await RequireLatestAsync()) return;
            if (await EnterWithArgentWinAsync()) return;
            _key.Focus();
            if (_key.Text.Length > 0) await ActivateAsync(Attempts);
        };
    }

    /// <summary>Solo se puede usar la última versión publicada. Si no hay respuesta, se deja pasar
    /// para no bloquear a todos por una caída.</summary>
    async Task<bool> RequireLatestAsync()
    {
        var hint = _status.Text;
        _activate.IsEnabled = _key.IsEnabled = false;
        _status.Text = "Buscando actualizaciones…";
        try { _newer = await Updater.CheckAsync(); }
        catch (Exception ex) { Log.Write("No se pudo buscar actualizaciones (" + ex.GetType().Name + ")."); }
        _activate.IsEnabled = true;
        if (_newer is null)
        {
            _key.IsEnabled = true;
            _status.Text = hint;
            return false;
        }
        _key.Visibility = Visibility.Collapsed;
        _activate.Content = "Actualizar";
        _status.Text = $"Hay una versión nueva ({_newer.Version}) y esta ya no se puede usar. Pulsa «Actualizar».";
        return true;
    }

    async Task InstallNewerAsync()
    {
        _activate.IsEnabled = false;
        try
        {
            await Updater.InstallAsync(_newer!, new Progress<double>(p => _status.Text = $"Descargando la versión nueva… {p:P0}"));
            DialogResult = false; // cierra esta copia; la nueva ya se abrió
        }
        catch (Exception ex)
        {
            Log.Write("Error al actualizar (" + ex.GetType().Name + ").");
            _status.Text = "No se pudo actualizar. Revisa tu conexión y vuelve a intentarlo.";
            _activate.IsEnabled = true;
        }
    }

    /// <summary>Con la suscripción sub2 o sub3 no hace falta escribir nada.</summary>
    async Task<bool> EnterWithArgentWinAsync()
    {
        var key = License.SharedKey();
        if (key.Length == 0) return false;
        var hint = _status.Text;
        _activate.IsEnabled = _key.IsEnabled = false;
        _status.Text = "Entrando con tu licencia de ArgentWin…";
        var result = await License.CheckSharedAsync(key);
        for (int i = 1; i < Attempts && result.Offline; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            result = await License.CheckSharedAsync(key);
        }
        if (!IsVisible) return true;
        if (result.Ok)
        {
            DialogResult = true;
            return true;
        }
        _status.Text = result.Unknown ? hint : result.Message;
        _activate.IsEnabled = _key.IsEnabled = true;
        return false;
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
