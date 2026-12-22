using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace ArgentFast;

// Sección «Problemas de pantalla» y controles del registro de actividad.
public partial class MainWindow
{
    // ---------- Problemas de pantalla ----------

    VideoReport? _videoReport;
    int _videoDays = 30;
    VideoWatcher? _videoWatcher;
    readonly ObservableCollection<VideoEventVM> _liveEvents = new();
    readonly List<VideoEvent> _liveRaw = new();
    HwndSource? _hotkeySource;
    const int MarkHotkeyId = 0xB10D;

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    async void RunVideo_Click(object sender, RoutedEventArgs e)
    {
        VideoReport? report = null;
        await RunBusy("Analizando la pantalla…", async progress =>
        {
            progress("Buscando reinicios del driver, errores de la GPU y cortes de señal");
            report = await Task.Run(() => VideoDiag.Run(_videoDays, progress));
        });
        if (report is null) return;
        _videoReport = report;
        ShowVideoReport(report);
    }

    void ShowVideoReport(VideoReport r)
    {
        VideoVerdictCard.Visibility = Visibility.Visible;
        VideoVerdict.Text = r.Verdict;
        VideoVerdictDetail.Text = r.VerdictDetail;
        VideoSteps.ItemsSource = r.Steps.Select((s, i) => $"{i + 1}. {s}").ToList();
        var vm = new VideoFindingVM(new VideoFinding(r.Level, "", ""));
        VideoVerdictIcon.Text = vm.Glyph;
        VideoVerdictIcon.Foreground = vm.IconFg;
        VideoVerdictIconBg.Background = vm.IconBg;

        VideoFindingsLabel.Visibility = Visibility.Visible;
        VideoFindings.ItemsSource = r.Findings.Select(f => new VideoFindingVM(f)).ToList();
        VideoEventsLabel.Visibility = Visibility.Visible;
        VideoEventsLabel.Text = r.Events.Count == 0
            ? $"HISTORIAL DE EVENTOS DE VÍDEO · NINGUNO EN {r.Days} DÍAS"
            : $"HISTORIAL DE EVENTOS DE VÍDEO · {r.Events.Count} EN {r.Days} DÍAS";
        VideoEvents.ItemsSource = r.Events.Select(ev => new VideoEventVM(ev)).ToList();
        VideoExportBtn.IsEnabled = true;

        int bad = r.Findings.Count(f => f.Level == Severity.Bad), warn = r.Findings.Count(f => f.Level == Severity.Warn);
        VideoSummary.Text = $"Analizado {r.At:HH:mm} · últimos {r.Days} días · {bad} problemas · {warn} avisos · {r.Events.Count} eventos de vídeo";
        Motion.RevealChildren(VideoFindings, 40);
        VideoScroll.ScrollToTop();
    }

    void VideoDays_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string t } && int.TryParse(t, out var d)) _videoDays = d;
        UpdateVideoChips();
    }

    void UpdateVideoChips()
    {
        SetChip(_videoDays switch { 7 => VideoDays7, 90 => VideoDays90, _ => VideoDays30 }, VideoDays7, VideoDays30, VideoDays90);
        if (_videoReport is null && _videoWatcher is null && VideoSummary.Text.Length == 0)
            VideoSummary.Text = "Pulsa «Analizar pantalla» para revisar lo que Windows registró. Si el problema aparece de vez en cuando, activa «Vigilar en vivo» y marca el momento cuando ocurra.";
    }

    void SetChip(Button active, params Button[] group)
    {
        foreach (var b in group)
            if (b == active) b.Style = (Style)FindResource("Primary");
            else b.ClearValue(StyleProperty);
    }

    void VideoWatch_Click(object sender, RoutedEventArgs e)
    {
        if (_videoWatcher is not null) { StopVideoWatch(); ShowToast("Vigilancia de pantalla detenida."); return; }
        try
        {
            _videoWatcher = new VideoWatcher();
            _videoWatcher.Detected += ev => Dispatcher.BeginInvoke(() => OnLiveVideoEvent(ev));
        }
        catch (Exception ex)
        {
            Log.Error("Pantalla: no se pudo iniciar la vigilancia: " + ex.Message);
            ShowToast("No se pudo iniciar la vigilancia: " + ex.Message);
            return;
        }
        _liveEvents.Clear();
        _liveRaw.Clear();
        VideoLiveList.ItemsSource = _liveEvents;
        VideoLiveCard.Visibility = Visibility.Visible;
        VideoMarkCard.Visibility = Visibility.Collapsed;
        VideoMarkBtn.IsEnabled = true;
        VideoMarkBtn.Style = (Style)FindResource("Primary");
        VideoWatchText.Text = "Detener vigilancia";
        bool hotkey = RegisterMarkHotkey();
        VideoLiveStatus.Text = $"Vigilando desde las {_videoWatcher.Started:HH:mm}" + (hotkey ? " · Ctrl+Mayús+F12 marca el momento" : " · el atajo Ctrl+Mayús+F12 lo usa otro programa");
        Log.Write("Pantalla: vigilancia en vivo iniciada");
        VideoScroll.ScrollToTop();
    }

    void StopVideoWatch()
    {
        if (_videoWatcher is null) return;
        _videoWatcher.Dispose();
        _videoWatcher = null;
        UnregisterMarkHotkey();
        VideoMarkBtn.IsEnabled = false;
        VideoMarkBtn.ClearValue(StyleProperty);
        VideoWatchText.Text = "Vigilar en vivo";
        VideoLiveStatus.Text = $"Vigilancia detenida · {_liveRaw.Count(x => x.Kind != VideoKind.Mark)} eventos detectados";
        Log.Write("Pantalla: vigilancia en vivo detenida");
    }

    void OnLiveVideoEvent(VideoEvent ev)
    {
        _liveRaw.Add(ev);
        _liveEvents.Insert(0, new VideoEventVM(ev));
        while (_liveEvents.Count > 200) _liveEvents.RemoveAt(_liveEvents.Count - 1);
        if (ev.Kind != VideoKind.Mark)
        {
            Log.Warn($"Pantalla: {ev.KindName} · {ev.Title}{(ev.Detail.Length > 0 ? " · " + ev.Detail : "")}");
            // Si ya había un momento marcado hace poco, el evento puede llegar después: se vuelve a explicar.
            var lastMark = _liveRaw.LastOrDefault(x => x.Kind == VideoKind.Mark);
            if (lastMark is not null && (ev.At - lastMark.At).TotalSeconds is > -90 and < 30) ExplainLastMark();
        }
    }

    async void VideoMark_Click(object sender, RoutedEventArgs e) => await MarkVideoMomentAsync();

    async Task MarkVideoMomentAsync()
    {
        if (_videoWatcher is null) return;
        var mark = new VideoEvent(DateTime.Now, VideoKind.Mark, "Tú", "Marcaste que la pantalla falló", "");
        OnLiveVideoEvent(mark);
        Log.Write("Pantalla: el usuario marcó un fallo de pantalla");
        VideoMarkCard.Visibility = Visibility.Visible;
        VideoMarkTitle.Text = $"Momento marcado a las {mark.At:HH:mm:ss} · comprobando…";
        VideoMarkDetail.Text = "Windows tarda unos segundos en anotar los fallos del driver.";
        await Task.Delay(6000);
        ExplainLastMark();
        ShowToast(VideoMarkTitle.Text);
    }

    void ExplainLastMark()
    {
        var mark = _liveRaw.LastOrDefault(x => x.Kind == VideoKind.Mark);
        if (mark is null) return;
        // Junta lo visto en vivo con lo que haya en el registro alrededor del momento (por si el vigilante se perdió algo).
        var events = _liveRaw.ToList();
        try { events.AddRange(VideoDiag.ReadEvents(1, 50).Where(x => Math.Abs((x.At - mark.At).TotalMinutes) < 3)); } catch { }
        var (level, title, detail) = VideoDiag.ExplainMark(mark.At, events);
        VideoMarkTitle.Text = $"{mark.At:HH:mm:ss} · {title}";
        VideoMarkDetail.Text = detail;
        VideoMarkTitle.Foreground = new VideoFindingVM(new VideoFinding(level, "", "")).IconFg;
        Log.Write(level >= Severity.Warn ? LogLevel.Warn : LogLevel.Info, $"Pantalla: momento {mark.At:HH:mm:ss} → {title}");
    }

    bool RegisterMarkHotkey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        _hotkeySource ??= HwndSource.FromHwnd(hwnd);
        _hotkeySource?.AddHook(HotkeyHook);
        // MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, VK_F12
        return RegisterHotKey(hwnd, MarkHotkeyId, 0x0002 | 0x0004 | 0x4000, 0x7B);
    }

    void UnregisterMarkHotkey()
    {
        UnregisterHotKey(new WindowInteropHelper(this).Handle, MarkHotkeyId);
        _hotkeySource?.RemoveHook(HotkeyHook);
    }

    IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        if (msg == WM_HOTKEY && wParam.ToInt32() == MarkHotkeyId)
        {
            handled = true;
            System.Media.SystemSounds.Asterisk.Play(); // confirmación aunque estés en un juego a pantalla completa
            _ = MarkVideoMomentAsync();
        }
        return IntPtr.Zero;
    }

    void VideoExport_Click(object sender, RoutedEventArgs e)
    {
        if (_videoReport is null) return;
        var text = new StringBuilder(_videoReport.ToText());
        if (_liveRaw.Count > 0)
        {
            text.AppendLine().AppendLine("Vigilancia en vivo:");
            foreach (var ev in _liveRaw) text.AppendLine($"  {ev.At:dd/MM/yyyy HH:mm:ss}  {ev.KindName,-22} {ev.Title}{(ev.Detail.Length > 0 ? " — " + ev.Detail : "")}");
        }
        SaveToDesktop($"ArgentFast-pantalla-{DateTime.Now:yyyyMMdd-HHmm}.txt", text.ToString());
    }

    async void VideoAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VideoFindingVM vm } || vm.F.Action is not { } action) return;
        try
        {
            if (action.StartsWith("nav:")) { NavList.SelectedItem = _nav.FirstOrDefault(n => n.Key == action[4..]); return; }
            if (action.StartsWith("tweak:"))
            {
                var t = _all.FirstOrDefault(v => v.T.Id == action[6..]);
                if (t is null) { ShowToast("Ese ajuste no está disponible en esta versión."); return; }
                if (t.IsApplied) { ShowToast($"«{t.Title}» ya está aplicado."); return; }
                await ApplyTweaksAsync(new List<TweakVM> { t });
                return;
            }
            if (Directory.Exists(action)) { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{action}\"") { UseShellExecute = true }); return; }
            Shortcuts.Open(action);
        }
        catch (Exception ex) { Log.Error($"Pantalla: no se pudo abrir {action}: {ex.Message}"); ShowToast("No se pudo abrir: " + ex.Message); }
    }

    void SaveToDesktop(string fileName, string content)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), fileName);
            File.WriteAllText(path, content, new UTF8Encoding(true));
            Log.Write("Informe guardado: " + path);
            ShowToast($"Guardado en el Escritorio: {fileName}");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("No se pudo guardar el informe: " + ex.Message); ShowToast("No se pudo guardar: " + ex.Message); }
    }

    // ---------- Registro de actividad ----------

    bool _logAllHistory;
    string _logLevel = "all";

    bool LogPasses(LogLevel level, string text)
    {
        if (_logLevel == "warn" && level == LogLevel.Info) return false;
        if (_logLevel == "error" && level != LogLevel.Error) return false;
        var q = LogSearch.Text.Trim();
        return q.Length == 0 || text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    static LogLevel LevelOf(string fileLine) =>
        fileLine.Contains("] ERROR: ") || fileLine.Contains("] Error") ? LogLevel.Error
        : fileLine.Contains("] AVISO: ") || fileLine.Contains("] No se pudo") ? LogLevel.Warn : LogLevel.Info;

    void OnLogLine(LogLine line)
    {
        if (_logAllHistory || !LogPasses(line.Level, line.Text)) return;
        LogBox.AppendText(line.Text + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    void RenderLog()
    {
        SetChip(_logAllHistory ? LogScopeAll : LogScopeSession, LogScopeSession, LogScopeAll);
        SetChip(_logLevel switch { "warn" => LogLevelWarn, "error" => LogLevelError, _ => LogLevelAll }, LogLevelAll, LogLevelWarn, LogLevelError);
        List<string> lines;
        int errors, warns;
        if (_logAllHistory)
        {
            var all = Log.Tail(4000).Select(l => (Level: LevelOf(l), Text: l)).ToList();
            errors = all.Count(x => x.Level == LogLevel.Error);
            warns = all.Count(x => x.Level == LogLevel.Warn);
            lines = all.Where(x => LogPasses(x.Level, x.Text)).Select(x => x.Text).ToList();
        }
        else
        {
            var all = Log.Session;
            errors = all.Count(x => x.Level == LogLevel.Error);
            warns = all.Count(x => x.Level == LogLevel.Warn);
            lines = all.Where(x => LogPasses(x.Level, x.Text)).Select(x => x.Text).ToList();
        }
        LogBox.Text = lines.Count == 0 ? "(nada que mostrar con este filtro)" : string.Join(Environment.NewLine, lines) + Environment.NewLine;
        LogBox.ScrollToEnd();
        LogCount.Text = $"{lines.Count} líneas · {errors} errores · {warns} avisos";
    }

    void LogScope_Click(object sender, RoutedEventArgs e)
    {
        _logAllHistory = sender is Button { Tag: "all" };
        RenderLog();
    }

    void LogLevel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string t }) _logLevel = t;
        RenderLog();
    }

    void LogSearch_Changed(object sender, TextChangedEventArgs e)
    {
        LogSearchHint.Visibility = LogSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded) RenderLog();
    }

    void LogCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(LogBox.Text); ShowToast("Registro copiado al portapapeles."); }
        catch (Exception ex) { ShowToast("No se pudo copiar: " + ex.Message); }
    }

    void LogFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{TweakEngine.DataDir}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowToast("No se pudo abrir la carpeta: " + ex.Message); }
    }

    async void SupportReport_Click(object sender, RoutedEventArgs e)
    {
        string text = "";
        await RunBusy("Preparando el informe para soporte…", async progress =>
        {
            progress("Reuniendo datos del equipo, diagnósticos y registro");
            var diag = _insights.Diag;
            var video = _videoReport;
            text = await Task.Run(() =>
            {
                var sb = new StringBuilder();
                sb.AppendLine($"ArgentFast {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)} · Informe para soporte · {DateTime.Now:dd/MM/yyyy HH:mm}");
                sb.AppendLine(new string('=', 64));
                try
                {
                    var i = SystemTools.SystemInfo();
                    sb.AppendLine($"Sistema: {i.Os} · {i.Build}");
                    sb.AppendLine($"CPU: {i.Cpu} · {i.Threads}");
                    sb.AppendLine($"RAM: {i.Ram} ({i.RamPct:0} %) · Disco: {i.Disk} · Encendido: {i.Uptime}");
                }
                catch (Exception ex) { sb.AppendLine("Sistema: no disponible (" + ex.Message + ")"); }
                sb.AppendLine($"Ajustes aplicados: {_all.Count(v => v.IsApplied)} de {_all.Count}");

                sb.AppendLine().AppendLine(diag.Count == 0 ? "Diagnóstico: no se ha ejecutado." : $"Diagnóstico ({_insights.DiagAt:dd/MM HH:mm}):");
                foreach (var d in diag) sb.AppendLine($"  [{VideoDiag.LevelName(d.Level)}] {d.Title}: {d.Detail}");

                sb.AppendLine();
                sb.AppendLine(video is null ? "Problemas de pantalla: no se ha analizado." : video.ToText());

                sb.AppendLine().AppendLine("Registro de actividad (últimas 800 líneas):");
                foreach (var l in Log.Tail(800)) sb.AppendLine("  " + l);
                return sb.ToString();
            });
        });
        if (text.Length > 0) SaveToDesktop($"ArgentFast-soporte-{DateTime.Now:yyyyMMdd-HHmm}.txt", text);
    }
}
