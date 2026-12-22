namespace ArgentFast;

/// <summary>Acceso directo en el Escritorio. Se crea una sola vez: si el usuario lo borra, no vuelve.</summary>
public static class Shortcut
{
    public static void CreateOnce()
    {
        try
        {
            var mark = Path.Combine(TweakEngine.DataDir, "shortcut.done");
            var exe = Environment.ProcessPath;
            if (exe is null || File.Exists(mark)) return;
            if (Type.GetTypeFromProgID("WScript.Shell") is not { } type) return;

            dynamic shell = Activator.CreateInstance(type)!;
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            dynamic link = shell.CreateShortcut(Path.Combine(desktop, "ArgentFast.lnk"));
            link.TargetPath = exe;
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.IconLocation = exe + ",0";
            link.Save();

            Directory.CreateDirectory(TweakEngine.DataDir);
            File.WriteAllText(mark, "");
        }
        catch (Exception ex) { Log.Write("No se pudo crear el acceso directo (" + ex.GetType().Name + ")."); }
    }
}
