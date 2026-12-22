using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ArgentFast;

/// <summary>Icono de la ventana en la barra de tareas elegido por el usuario.</summary>
public static class TaskbarIcon
{
    const int Side = 256;

    static string FilePath => Path.Combine(TweakEngine.DataDir, "taskbar-icon.png");

    /// <summary>Pone el icono guardado, si lo hay.</summary>
    public static void Apply(Window window)
    {
        try
        {
            if (File.Exists(FilePath)) window.Icon = Load(FilePath);
        }
        catch (Exception ex) { Log.Write("No se pudo cargar tu icono (" + ex.GetType().Name + ")."); }
    }

    /// <summary>Menú que se abre al pulsar el logo.</summary>
    public static void ShowMenu(Window window, FrameworkElement logo)
    {
        var choose = new MenuItem { Header = "Cambiar icono de la barra de tareas…" };
        choose.Click += (_, _) => Choose(window);
        var reset = new MenuItem { Header = "Usar el icono original", IsEnabled = File.Exists(FilePath) };
        reset.Click += (_, _) => Reset(window);

        var menu = new ContextMenu { PlacementTarget = logo, Foreground = Brushes.Black };
        menu.Items.Add(choose);
        menu.Items.Add(reset);
        menu.IsOpen = true;
    }

    static void Choose(Window window)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Elige una imagen",
            Filter = "Imágenes (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
        };
        if (dialog.ShowDialog(window) != true) return;
        try
        {
            Save(Load(dialog.FileName));
            Apply(window);
        }
        catch (Exception ex)
        {
            Log.Write("No se pudo usar la imagen (" + ex.GetType().Name + ").");
            MessageBox.Show(window, "No se pudo usar esa imagen. Prueba con un PNG o un JPG.", "ArgentFast",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static void Reset(Window window)
    {
        try
        {
            File.Delete(FilePath);
            window.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/ArgentFast.ico"));
        }
        catch (Exception ex) { Log.Write("No se pudo restaurar el icono (" + ex.GetType().Name + ")."); }
    }

    /// <summary>Lee la imagen entera en memoria, para no dejar el archivo bloqueado.</summary>
    static BitmapImage Load(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>La centra en un cuadrado sin deformarla y la guarda como PNG.</summary>
    static void Save(BitmapSource image)
    {
        var scale = Math.Min((double)Side / image.PixelWidth, (double)Side / image.PixelHeight);
        double width = image.PixelWidth * scale, height = image.PixelHeight * scale;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(image, new Rect((Side - width) / 2, (Side - height) / 2, width, height));
        var square = new RenderTargetBitmap(Side, Side, 96, 96, PixelFormats.Pbgra32);
        square.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(square));
        Directory.CreateDirectory(TweakEngine.DataDir);
        using var file = File.Create(FilePath);
        encoder.Save(file);
    }
}
