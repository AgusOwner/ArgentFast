using System.Diagnostics.Eventing.Reader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ArgentFast;

// ======================= Problemas de pantalla =======================
// Busca la causa de los pantallazos negros breves y parpadeos: reinicios del driver de la GPU (TDR),
// errores del driver, cierres del compositor (DWM), pantallazos azules de vídeo y ajustes que
// suelen provocarlos. Si Windows no registró nada, el corte es casi siempre de la señal (cable, puerto, monitor).

public enum VideoKind { Tdr, GpuDriver, Dwm, Bsod, Power, DisplayChange, Mark }

public sealed record VideoEvent(DateTime At, VideoKind Kind, string Source, string Title, string Detail)
{
    public string KindName => VideoDiag.KindName(Kind);
}

/// <summary>Un hallazgo del análisis. <see cref="Action"/> es opcional: «tweak:id», «nav:seccion» o un destino de Shortcuts.Open.</summary>
public sealed record VideoFinding(Severity Level, string Title, string Detail, string? Advice = null, string? Action = null, string? ActionText = null);

public sealed class VideoReport
{
    public DateTime At { get; init; } = DateTime.Now;
    public int Days { get; init; }
    public Severity Level { get; set; }
    public string Verdict { get; set; } = "";
    public string VerdictDetail { get; set; } = "";
    public List<string> Steps { get; } = new();
    public List<VideoFinding> Findings { get; } = new();
    public List<VideoEvent> Events { get; } = new();
    public List<string> Gpus { get; } = new();
    public List<string> Monitors { get; } = new();

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ArgentFast · Informe de problemas de pantalla · {At:dd/MM/yyyy HH:mm}");
        sb.AppendLine(new string('=', 64));
        sb.AppendLine($"Veredicto: {Verdict}");
        sb.AppendLine(VerdictDetail);
        if (Steps.Count > 0)
        {
            sb.AppendLine().AppendLine("Qué hacer, en orden:");
            for (int i = 0; i < Steps.Count; i++) sb.AppendLine($"  {i + 1}. {Steps[i]}");
        }
        sb.AppendLine().AppendLine("Tarjetas gráficas:");
        foreach (var g in Gpus) sb.AppendLine("  - " + g);
        sb.AppendLine().AppendLine("Pantallas:");
        foreach (var m in Monitors) sb.AppendLine("  - " + m);
        sb.AppendLine().AppendLine("Comprobaciones:");
        foreach (var f in Findings)
        {
            sb.AppendLine($"  [{VideoDiag.LevelName(f.Level)}] {f.Title}: {f.Detail}");
            if (!string.IsNullOrEmpty(f.Advice)) sb.AppendLine($"        → {f.Advice}");
        }
        sb.AppendLine().AppendLine($"Eventos de vídeo de los últimos {Days} días ({Events.Count}):");
        foreach (var e in Events)
            sb.AppendLine($"  {e.At:dd/MM/yyyy HH:mm:ss}  {e.KindName,-22} {e.Source}: {e.Title}{(e.Detail.Length > 0 ? " — " + e.Detail : "")}");
        return sb.ToString();
    }
}

public static class VideoDiag
{
    // Proveedores de los drivers gráficos en el registro System.
    static readonly string[] GpuProviders = { "nvlddmkm", "amdkmdag", "amdkmdap", "amdwddmg", "igfx", "igfxn", "igfxnd", "iigd_dch" };
    // Pantallazos azules relacionados con la GPU.
    static readonly Dictionary<string, string> VideoBugchecks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x00000116"] = "VIDEO_TDR_FAILURE", ["0x00000117"] = "VIDEO_TDR_TIMEOUT_DETECTED", ["0x00000119"] = "VIDEO_SCHEDULER_INTERNAL_ERROR",
        ["0x0000010e"] = "VIDEO_MEMORY_MANAGEMENT_INTERNAL", ["0x00000113"] = "VIDEO_DXGKRNL_FATAL_ERROR", ["0x000000ea"] = "THREAD_STUCK_IN_DEVICE_DRIVER",
        ["0x00000141"] = "VIDEO_ENGINE_TIMEOUT_DETECTED", ["0x000001a8"] = "VIDEO_DWMINIT_TIMEOUT_FALLBACK_BDD",
    };

    public static string KindName(VideoKind k) => k switch
    {
        VideoKind.Tdr => "Reinicio del driver",
        VideoKind.GpuDriver => "Error del driver GPU",
        VideoKind.Dwm => "Cierre del escritorio",
        VideoKind.Bsod => "Pantallazo azul",
        VideoKind.Power => "Apagado inesperado",
        VideoKind.DisplayChange => "Cambio de pantalla",
        _ => "Marcado por ti",
    };

    public static string LevelName(Severity s) => s switch { Severity.Ok => "OK", Severity.Info => "INFO", Severity.Warn => "AVISO", _ => "PROBLEMA" };

    // ---------- Lectura de eventos ----------

    internal static string SystemXPath(long? ms)
    {
        var gpu = string.Join(" or ", GpuProviders.Select(p => $"Provider[@Name='{p}']"));
        var time = ms is null ? "" : $" and TimeCreated[timediff(@SystemTime) <= {ms}]";
        return "*[System[((Provider[@Name='Display'] and EventID=4101)" +
               $" or (({gpu}) and (Level=1 or Level=2 or Level=3))" +
               " or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)" +
               " or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001))" + time + "]]";
    }

    internal static string AppXPath(long? ms)
    {
        var time = ms is null ? "" : $" and TimeCreated[timediff(@SystemTime) <= {ms}]";
        return "*[System[((Provider[@Name='Windows Error Reporting'] and EventID=1001)" +
               " or (Provider[@Name='Application Error'] and EventID=1000))" + time + "]]";
    }

    internal static EventLogQuery SystemQuery(long? ms) => new("System", PathType.LogName, SystemXPath(ms)) { ReverseDirection = true };
    internal static EventLogQuery AppQuery(long? ms) => new("Application", PathType.LogName, AppXPath(ms)) { ReverseDirection = true };

    public static List<VideoEvent> ReadEvents(int days, int max = 400)
    {
        long ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        var list = new List<VideoEvent>();
        foreach (var (log, q) in new[] { ("System", SystemQuery(ms)), ("Application", AppQuery(ms)) })
        {
            try
            {
                using var reader = new EventLogReader(q);
                int n = 0;
                for (var rec = reader.ReadEvent(); rec is not null && n < 5000; rec = reader.ReadEvent(), n++)
                    using (rec) { var e = Classify(rec); if (e is not null) list.Add(e); }
            }
            catch (Exception ex) { Log.Warn($"Pantalla: no se pudo leer el registro {log}: {ex.Message}"); }
        }
        return list.OrderByDescending(e => e.At).Take(max).ToList();
    }

    /// <summary>Convierte un evento en <see cref="VideoEvent"/>, o null si no tiene que ver con el vídeo.</summary>
    internal static VideoEvent? Classify(EventRecord rec)
    {
        var at = rec.TimeCreated ?? DateTime.Now;
        var provider = rec.ProviderName ?? "";
        var props = Props(rec);
        string Msg() => Short(Describe(rec));

        if (provider == "Display" && rec.Id == 4101)
            return new(at, VideoKind.Tdr, "Display", "El driver de la tarjeta gráfica dejó de responder y se recuperó", Msg());
        if (GpuProviders.Contains(provider, StringComparer.OrdinalIgnoreCase))
        {
            var title = provider.StartsWith("nvl", StringComparison.OrdinalIgnoreCase) ? $"Error del driver de NVIDIA (evento {rec.Id})"
                      : provider.StartsWith("amd", StringComparison.OrdinalIgnoreCase) ? $"Error del driver de AMD (evento {rec.Id})"
                      : $"Error del driver de Intel (evento {rec.Id})";
            var xid = Regex.Match(string.Join(" ", props), @"Xid[^\d]*(\d+)", RegexOptions.IgnoreCase);
            if (xid.Success) title += $" · Xid {xid.Groups[1].Value}";
            return new(at, VideoKind.GpuDriver, provider, title, Msg());
        }
        if (provider == "Microsoft-Windows-Kernel-Power" && rec.Id == 41)
            return new(at, VideoKind.Power, "Kernel-Power", "El equipo se apagó o reinició sin cerrarse bien", "");
        if (provider == "Microsoft-Windows-WER-SystemErrorReporting" && rec.Id == 1001)
        {
            var code = props.Count > 0 ? props[0].Trim() : "";
            var norm = Regex.Match(code, @"0x[0-9a-fA-F]+").Value;
            if (norm.Length > 0 && norm.Length < 10) norm = "0x" + norm[2..].PadLeft(8, '0');
            if (VideoBugchecks.TryGetValue(norm, out var name))
                return new(at, VideoKind.Bsod, "BugCheck", $"Pantallazo azul de vídeo: {name}", code);
            return new(at, VideoKind.Bsod, "BugCheck", "Pantallazo azul (no es de vídeo)", code);
        }
        if (provider == "Windows Error Reporting" && rec.Id == 1001)
        {
            var all = string.Join("|", props);
            if (!all.Contains("LiveKernelEvent", StringComparison.OrdinalIgnoreCase)) return null;
            // P1 es el código del evento en vivo: 141/117 = la GPU se colgó y Windows la reinició.
            var p1 = props.Count > 5 ? props[5].Trim().ToLowerInvariant() : "";
            return p1 switch
            {
                "141" or "117" => new(at, VideoKind.Tdr, "LiveKernelEvent", $"La GPU se colgó y Windows la reinició (LiveKernelEvent {p1})", ""),
                "1a8" or "193" or "1b8" => new(at, VideoKind.GpuDriver, "LiveKernelEvent", $"Fallo del subsistema gráfico (LiveKernelEvent {p1})", ""),
                _ => null,
            };
        }
        if (provider == "Application Error" && rec.Id == 1000)
        {
            var app = props.Count > 0 ? props[0] : "";
            if (!app.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase)) return null;
            var module = props.Count > 3 ? props[3] : "";
            return new(at, VideoKind.Dwm, "dwm.exe", "El Administrador de ventanas del escritorio (DWM) se cerró", module.Length > 0 ? $"Módulo: {module}" : "");
        }
        return null;
    }

    static List<string> Props(EventRecord rec)
    {
        try { return rec.Properties.Select(p => p.Value?.ToString() ?? "").ToList(); } catch { return new(); }
    }

    static string Describe(EventRecord rec)
    {
        try { return rec.FormatDescription() ?? ""; } catch { return ""; }
    }

    static string Short(string s)
    {
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 220 ? s[..217] + "…" : s;
    }

    // ---------- Análisis completo ----------

    public static VideoReport Run(int days, Action<string> progress)
    {
        var r = new VideoReport { Days = days };

        progress("Leyendo los registros de eventos de Windows");
        r.Events.AddRange(ReadEvents(days));
        int tdr = r.Events.Count(e => e.Kind == VideoKind.Tdr);
        int gpuErr = r.Events.Count(e => e.Kind == VideoKind.GpuDriver);
        int dwm = r.Events.Count(e => e.Kind == VideoKind.Dwm);
        int bsodVideo = r.Events.Count(e => e.Kind == VideoKind.Bsod && e.Title.StartsWith("Pantallazo azul de vídeo"));
        int power = r.Events.Count(e => e.Kind == VideoKind.Power);

        Add(r, () => tdr > 0
            ? new(tdr >= 3 ? Severity.Bad : Severity.Warn, "El driver de la gráfica se ha reiniciado",
                  $"{tdr} veces en {days} días. Último: {r.Events.First(e => e.Kind == VideoKind.Tdr).At:dd/MM HH:mm}. Es justo lo que se ve como «la pantalla se va a negro un instante y vuelve».",
                  "Actualiza o reinstala limpio el driver de la GPU, quita cualquier overclock o undervolt de la gráfica y vigila su temperatura.",
                  "nav:drivers", "Ir a Drivers")
            : new(Severity.Ok, "Sin reinicios del driver de la gráfica", $"Ningún TDR registrado en {days} días."));

        Add(r, () => gpuErr > 0
            ? new(gpuErr >= 5 ? Severity.Bad : Severity.Warn, "El driver de la GPU registra errores",
                  $"{gpuErr} errores. Último: {r.Events.First(e => e.Kind == VideoKind.GpuDriver).Title}.",
                  "Errores repetidos del driver suelen deberse a un driver dañado, overclock inestable, falta de energía (fuente o cable PCIe) o la gráfica mal asentada.")
            : new(Severity.Ok, "El driver de la GPU no registra errores", $"Nada en {days} días."));

        if (dwm > 0)
            Add(r, () => new(Severity.Warn, "El escritorio de Windows se cerró",
                $"dwm.exe se cerró {dwm} veces: la pantalla parpadea en negro mientras se reinicia.",
                "Suele venir de un driver de vídeo o de programas que se inyectan en el escritorio (overlays, grabadores, temas). Desactivar MPO también ayuda."));
        if (bsodVideo > 0)
            Add(r, () => new(Severity.Bad, "Pantallazos azules por la gráfica",
                $"{bsodVideo} pantallazos azules con código de vídeo en {days} días.",
                "Es la versión grave del mismo problema: reinstala el driver de cero (DDU en modo seguro) y prueba la gráfica sin overclock."));
        if (power > 0)
            Add(r, () => new(power >= 3 ? Severity.Warn : Severity.Info, "Apagados inesperados",
                $"{power} en {days} días (Kernel-Power 41).",
                "Si coinciden con los pantallazos, revisa la fuente de alimentación y los cables de corriente de la gráfica."));

        progress("Buscando informes de cuelgue de la GPU");
        Add(r, () =>
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "LiveKernelReports");
            if (!Directory.Exists(dir)) return new(Severity.Ok, "Sin informes de cuelgue de la GPU", "No existe la carpeta LiveKernelReports.");
            var since = DateTime.Now.AddDays(-days);
            var dumps = Directory.EnumerateFiles(dir, "*.dmp", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                                 .Select(f => new FileInfo(f)).Where(f => f.LastWriteTime >= since).ToList();
            var watchdog = dumps.Count(f => f.DirectoryName?.Contains("WATCHDOG", StringComparison.OrdinalIgnoreCase) == true);
            return dumps.Count == 0
                ? new(Severity.Ok, "Sin informes de cuelgue de la GPU", $"Ningún volcado en LiveKernelReports en {days} días.")
                : new(Severity.Warn, "Windows guardó informes de cuelgue",
                      $"{dumps.Count} volcados ({watchdog} de WATCHDOG, típicos de la GPU). Último: {dumps.Max(f => f.LastWriteTime):dd/MM HH:mm}.",
                      "Confirman que la gráfica se colgó. Si contactas con soporte del fabricante, adjunta el informe de esta página.",
                      dir, "Abrir carpeta");
        });

        progress("Revisando la tarjeta gráfica y su driver");
        Add(r, () =>
        {
            var (_, o) = Shell.PowerShell(
                "Get-CimInstance Win32_VideoController | ForEach-Object { \"$($_.Name)|$($_.DriverVersion)|$(if($_.DriverDate){$_.DriverDate.ToString('yyyy-MM-dd')})|$($_.Status)|$($_.ConfigManagerErrorCode)\" }", 60_000);
            var gpus = o.Split('\n').Select(l => l.Trim().Split('|')).Where(p => p.Length == 5 && p[0].Length > 0).ToList();
            foreach (var g in gpus) r.Gpus.Add($"{g[0]} · driver {g[1]} ({(g[2].Length > 0 ? g[2] : "fecha desconocida")})");
            if (gpus.Count == 0) return new(Severity.Info, "Tarjeta gráfica", "No se pudo leer la información de la GPU.");
            if (gpus.Any(g => g[0].Contains("Basic Display", StringComparison.OrdinalIgnoreCase) || g[0].Contains("Básico", StringComparison.OrdinalIgnoreCase)))
                return new(Severity.Bad, "La gráfica funciona sin driver", "Windows usa el «Adaptador de pantalla básico de Microsoft».",
                    "Instala el driver de NVIDIA, AMD o Intel desde su web o desde Drivers.", "nav:drivers", "Ir a Drivers");
            var broken = gpus.Where(g => g[4] != "0" && g[4].Length > 0).ToList();
            if (broken.Count > 0)
                return new(Severity.Bad, "La gráfica tiene un problema de dispositivo", $"{broken[0][0]}: código de error {broken[0][4]} en el Administrador de dispositivos.",
                    "Reinstala el driver. Si persiste, prueba la gráfica en otra ranura o equipo.", "devmgmt.msc", "Administrador de dispositivos");
            var old = gpus.Where(g => DateTime.TryParse(g[2], out var d) && d < DateTime.Now.AddMonths(-12)).ToList();
            return old.Count > 0
                ? new(Severity.Warn, "Driver de la gráfica antiguo", string.Join(" · ", old.Select(g => $"{g[0]}: {g[2]}")),
                      "Los drivers de más de un año suelen tener fallos ya corregidos. Descarga el último de la web del fabricante.", "nav:drivers", "Ir a Drivers")
                : new(Severity.Ok, "Driver de la gráfica reciente", string.Join(" · ", gpus.Select(g => $"{g[0]} ({g[2]})")));
        });
        bool nvidia = r.Gpus.Any(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));

        progress("Revisando tus pantallas y la conexión");
        bool hdmiHighHz = false;
        Add(r, () =>
        {
            var mons = Display.Monitors();
            foreach (var m in mons) r.Monitors.Add($"{m.Title} · {m.Mode} · {(m.Internal ? "interna" : m.Connection)}{(m.HdrOn ? " · HDR" : "")}");
            if (mons.Count == 0) return new(Severity.Info, "Pantallas", "No se pudo leer la configuración de pantallas.");
            hdmiHighHz = mons.Any(m => m.Connection == "HDMI" && (m.Hz >= 120 || m.Width >= 3840));
            var hdr = mons.Where(m => m.HdrOn).ToList();
            if (hdmiHighHz)
                return new(Severity.Warn, "HDMI con mucho ancho de banda",
                    string.Join(" · ", mons.Where(m => m.Connection == "HDMI").Select(m => $"{m.Name}: {m.Mode}")),
                    "A 120 Hz o más (o en 4K) un cable HDMI que no es «Ultra High Speed» pierde la señal un instante: justo un pantallazo negro. Usa DisplayPort o un cable certificado, o baja un poco los Hz para probar.");
            if (hdr.Count > 0)
                return new(Severity.Info, "HDR activado", string.Join(" · ", hdr.Select(m => m.Name)),
                    "Si los cortes empezaron al activar HDR, desactívalo para probar: algunos monitores renegocian la señal al cambiar de contenido.");
            return new(Severity.Ok, $"{mons.Count} pantalla{(mons.Count > 1 ? "s" : "")} conectada{(mons.Count > 1 ? "s" : "")}", string.Join(" · ", r.Monitors));
        });

        progress("Revisando ajustes que causan parpadeos");
        Add(r, () =>
        {
            using var lm = Reg.Base("HKLM");
            using var k = lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm");
            bool mpoOff = k?.GetValue("OverlayTestMode") is int v && v == 5;
            if (mpoOff) return new(Severity.Ok, "MPO desactivado", "Multi-Plane Overlay está desactivado (OverlayTestMode = 5).");
            bool flickers = tdr + dwm + gpuErr > 0;
            return new(flickers && nvidia ? Severity.Warn : Severity.Info, "Multi-Plane Overlay (MPO) activado",
                "Es una función del escritorio de Windows que con algunos drivers (sobre todo NVIDIA y varios monitores) provoca parpadeos negros.",
                "Desactivarlo es inofensivo y suele quitar el parpadeo. Requiere reiniciar.", "tweak:perf_mpo_off", "Desactivar MPO");
        });

        Add(r, () =>
        {
            long aspm = Power.GetAc("501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5");
            return aspm == 0
                ? new(Severity.Ok, "Ahorro de energía PCIe desactivado", "La gráfica no entra en modos de bajo consumo del bus con el equipo enchufado.")
                : new(Severity.Info, "Ahorro de energía PCIe activo", $"Administración de energía del estado de vínculo: {(aspm == 1 ? "moderada" : "máxima")}.",
                      "En algunos equipos la gráfica tarda en despertar y la pantalla se va a negro un instante. Desactívalo para probar.",
                      "tweak:cpu_pcie_aspm_off", "Desactivar ASPM");
        });

        Add(r, () =>
        {
            using var lm = Reg.Base("HKLM");
            using var k = lm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            var level = k?.GetValue("TdrLevel") as int?;
            var delay = k?.GetValue("TdrDelay") as int?;
            if (level == 0)
                return new(Severity.Warn, "La recuperación del driver está desactivada", "TdrLevel = 0: si la GPU se cuelga, el equipo se queda congelado en vez de recuperarse.",
                    "Borra el valor TdrLevel de HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers salvo que te lo haya pedido un desarrollador.");
            return delay is > 2
                ? new(Severity.Info, "Tiempo de espera del driver ampliado", $"TdrDelay = {delay} s (por defecto 2 s). Oculta cuelgues cortos pero no los arregla.")
                : new(Severity.Ok, "Recuperación del driver normal", "Windows reinicia la GPU si se cuelga más de 2 segundos (valor por defecto).");
        });

        Add(r, () =>
        {
            using var lm = Reg.Base("HKLM");
            using var k = lm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            bool hags = k?.GetValue("HwSchMode") is int v && v == 2;
            return hags && tdr > 0
                ? new(Severity.Info, "Programación de GPU acelerada por hardware activada",
                      "Con algunos drivers coincide con reinicios del driver.", "Prueba a desactivarla en Configuración de gráficos y reinicia.",
                      "ms-settings:display-advancedgraphics", "Configuración de gráficos")
                : new(Severity.Ok, "Programación de GPU por hardware", hags ? "Activada, sin problemas asociados." : "Desactivada.");
        });

        // ---------- Veredicto ----------
        if (bsodVideo > 0 || tdr >= 3 || gpuErr >= 5)
        {
            r.Level = Severity.Bad;
            r.Verdict = "La tarjeta gráfica se cuelga y Windows la reinicia";
            r.VerdictDetail = "Cada pantallazo negro coincide con un reinicio del driver de la GPU. El cable y el monitor no son la causa.";
            r.Steps.Add("Instala el último driver de la gráfica (mejor una instalación limpia).");
            r.Steps.Add("Quita overclock, undervolt o perfiles de MSI Afterburner y similares.");
            r.Steps.Add("Vigila la temperatura de la GPU y limpia el polvo del equipo.");
            if (nvidia) r.Steps.Add("Desactiva MPO (botón en la lista) y reinicia.");
            r.Steps.Add("Si sigue: revisa la fuente de alimentación y que los cables PCIe de la gráfica estén bien conectados.");
        }
        else if (tdr + gpuErr + dwm > 0)
        {
            r.Level = Severity.Warn;
            r.Verdict = dwm > tdr + gpuErr ? "El escritorio de Windows se reinicia de vez en cuando" : "El driver de la gráfica falla de vez en cuando";
            r.VerdictDetail = "Windows registró algunos fallos de vídeo. Compara sus horas con los pantallazos que hayas visto, o usa la vigilancia en vivo para confirmarlo.";
            r.Steps.Add("Actualiza el driver de la gráfica.");
            r.Steps.Add("Desactiva MPO y reinicia: es la solución más habitual a los parpadeos negros.");
            r.Steps.Add("Cierra overlays (Discord, GeForce Experience, Afterburner…) y comprueba si se repite.");
        }
        else
        {
            r.Level = hdmiHighHz ? Severity.Warn : Severity.Info;
            r.Verdict = "Windows no registró ningún fallo de vídeo: apunta a la señal";
            r.VerdictDetail = "Cuando el driver o el escritorio fallan, Windows lo anota. Si la pantalla se va a negro y no hay nada, el corte suele estar entre la gráfica y el monitor.";
            r.Steps.Add("Prueba otro cable (DisplayPort, o HDMI «Ultra High Speed» certificado) y otro puerto de la gráfica.");
            r.Steps.Add("Desactiva FreeSync / G-Sync / Adaptive Sync en el menú del monitor para probar.");
            r.Steps.Add("Baja la frecuencia un escalón (por ejemplo de 165 a 144 Hz) y comprueba si desaparece.");
            r.Steps.Add("En el menú del monitor, desactiva la detección automática de entrada y el ahorro de energía.");
            r.Steps.Add("Activa «Vigilar en vivo» y pulsa «Pasó ahora» cuando ocurra para confirmarlo.");
        }

        Log.Write($"Pantalla: análisis de {days} días · {tdr} reinicios del driver · {gpuErr} errores GPU · {dwm} cierres de DWM · veredicto: {r.Verdict}");
        r.Findings.Sort((a, b) => b.Level.CompareTo(a.Level));
        return r;
    }

    static void Add(VideoReport r, Func<VideoFinding> f)
    {
        try { r.Findings.Add(f()); }
        catch (Exception ex) { r.Findings.Add(new(Severity.Info, "Comprobación no disponible", ex.Message)); Log.Warn("Pantalla: " + ex.Message); }
    }

    /// <summary>Explica qué pasó alrededor de un momento marcado por el usuario.</summary>
    public static (Severity Level, string Title, string Detail) ExplainMark(DateTime mark, IEnumerable<VideoEvent> events)
    {
        var near = events.Where(e => e.Kind != VideoKind.Mark && e.At >= mark.AddSeconds(-90) && e.At <= mark.AddSeconds(30)).ToList();
        if (near.Any(e => e.Kind is VideoKind.Tdr or VideoKind.Bsod))
            return (Severity.Bad, "Causa: la gráfica se colgó y el driver se reinició",
                    "Justo en ese momento Windows reinició el driver de la GPU. Revisa driver, overclock y temperatura.");
        if (near.Any(e => e.Kind == VideoKind.GpuDriver))
            return (Severity.Bad, "Causa: error del driver de la gráfica", near.First(e => e.Kind == VideoKind.GpuDriver).Title);
        if (near.Any(e => e.Kind == VideoKind.Dwm))
            return (Severity.Warn, "Causa: el escritorio de Windows (DWM) se reinició", "Prueba a desactivar MPO y a cerrar overlays.");
        if (near.Any(e => e.Kind == VideoKind.DisplayChange))
            return (Severity.Warn, "Causa: el monitor se desconectó y reconectó",
                    "Windows vio la pantalla desaparecer y volver: cable, puerto, ahorro de energía del monitor o HDMI sin ancho de banda suficiente.");
        return (Severity.Info, "Windows no vio nada: el corte fue en la señal",
                "Ni el driver ni el escritorio fallaron. Casi seguro es el cable, el puerto o el propio monitor (FreeSync/G-Sync, overdrive, Hz).");
    }
}

/// <summary>Vigila en vivo los eventos de vídeo y los cambios de pantalla mientras está activo.</summary>
public sealed class VideoWatcher : IDisposable
{
    readonly List<EventLogWatcher> _watchers = new();
    int _monitorCount = MonitorCount();
    public event Action<VideoEvent>? Detected;
    public DateTime Started { get; } = DateTime.Now;

    public VideoWatcher()
    {
        // EventLogWatcher no admite timediff: mismas consultas sin filtro de tiempo.
        foreach (var (log, xpath) in new[] { ("System", VideoDiag.SystemXPath(null)), ("Application", VideoDiag.AppXPath(null)) })
        {
            try
            {
                var w = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, xpath));
                w.EventRecordWritten += (_, e) =>
                {
                    if (e.EventRecord is null) return;
                    using var rec = e.EventRecord;
                    var ev = VideoDiag.Classify(rec);
                    if (ev is not null) Detected?.Invoke(ev);
                };
                w.Enabled = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { Log.Warn($"Pantalla: no se pudo vigilar {log}: {ex.Message}"); }
        }
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
    static int MonitorCount() => GetSystemMetrics(80); // SM_CMONITORS

    void OnDisplayChanged(object? sender, EventArgs e)
    {
        int now = MonitorCount();
        string detail = now != _monitorCount ? $"Pantallas conectadas: {_monitorCount} → {now}" : "Resolución, frecuencia o reconexión del monitor";
        _monitorCount = now;
        Detected?.Invoke(new VideoEvent(DateTime.Now, VideoKind.DisplayChange, "Windows", "Cambió la configuración de pantalla", detail));
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        foreach (var w in _watchers) { try { w.Enabled = false; w.Dispose(); } catch { } }
        _watchers.Clear();
    }
}
