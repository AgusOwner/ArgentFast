using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace ArgentFast;

/// <summary>
/// Comprueba la licencia contra el servidor Fast (/api/client). Cada respuesta llega firmada con la
/// clave Ed25519 de la aplicación y repite el nonce enviado: un servidor falso o una respuesta
/// repetida se rechazan.
/// </summary>
public static class License
{
    const string Server = "https://fastauth.site/api/client/";
    const string OwnerId = "2FPeiaHyzw";

    /// <summary>Una aplicación del panel de Fast. La versión es la del panel, no la del programa; vacía no se
    /// comprueba. La clave es pública: solo sirve para verificar firmas.</summary>
    sealed record App(string Name, string Version, string PublicKey);

    static readonly App Own = new("ArgentFast", "1.0", "rV19S4w1el6RR7alQzKH3QpDHyKK+o7FmDYUUz5rfEw=");
    /// <summary>Las licencias de ArgentWin con suscripción sub2 o sub3 también abren ArgentFast.</summary>
    static readonly App Win = new("ArgentWin", "", "zaZXjo3XKX2PeOKhQn5Iv0XYimJr39v2yoYVpAMeQsI=");
    const string WinStoreKey = @"Software\Argent\ArgentWin";
    const string SkipValue = "SkipShared";
    /// <summary>Diferencia máxima entre el reloj del servidor y el del equipo, en segundos.</summary>
    const long MaxSkew = 120;

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 64 * 1024 };

    /// <summary>El resultado de una comprobación. Offline: no se llegó al servidor.</summary>
    public sealed record Result(bool Ok, bool Offline, string Message)
    {
        /// <summary>El panel de Fast ya pide otra versión: esta queda sin servicio.</summary>
        public bool Outdated { get; init; }
        /// <summary>La licencia de ArgentWin es válida pero su suscripción no incluye ArgentFast.</summary>
        public bool NotIncluded { get; init; }
        /// <summary>Esa licencia no existe en la aplicación consultada.</summary>
        public bool Unknown { get; init; }
    }

    static readonly Result Valid = new(true, false, "");
    static Result Refused(string message) => new(false, false, Translate(message))
    {
        Outdated = message.StartsWith("Update required", StringComparison.Ordinal),
        Unknown = message == "Invalid or already used license",
    };

    const string StoreKey = @"Software\Argent\ArgentFast";
    const string StoreValue = "Activation";

    /// <summary>Donde se guardaba antes, sin cifrar. Se traslada y se borra.</summary>
    static string OldPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArgentFast", "license.key");

    /// <summary>La licencia va cifrada con DPAPI: solo la lee este usuario en este equipo.</summary>
    public static string SavedKey()
    {
        try
        {
            using var store = Registry.CurrentUser.OpenSubKey(StoreKey);
            if (store?.GetValue(StoreValue) is byte[] sealedKey)
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(sealedKey, null, DataProtectionScope.CurrentUser));
            if (!File.Exists(OldPath)) return "";
            var old = File.ReadAllText(OldPath).Trim();
            if (old.Length > 0) Remember(old);
            return old;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return ""; }
    }

    /// <summary>La licencia con la que ArgentWin entró en este equipo, si hay y no se cerró sesión aquí.</summary>
    public static string SharedKey()
    {
        try
        {
            using (var own = Registry.CurrentUser.OpenSubKey(StoreKey))
                if (own?.GetValue(SkipValue) is 1) return "";
            using var store = Registry.CurrentUser.OpenSubKey(WinStoreKey);
            return store?.GetValue(StoreValue) is byte[] sealedKey
                ? Encoding.UTF8.GetString(ProtectedData.Unprotect(sealedKey, null, DataProtectionScope.CurrentUser))
                : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or System.Security.SecurityException) { return ""; }
    }

    /// <summary>Cerrar sesión: este equipo deja de recordar la licencia.</summary>
    public static bool Forget()
    {
        try
        {
            using (var store = Registry.CurrentUser.OpenSubKey(StoreKey, writable: true))
                store?.DeleteValue(StoreValue, throwOnMissingValue: false);
            // Si no, volvería a entrar solo con la de ArgentWin.
            using (var own = Registry.CurrentUser.CreateSubKey(StoreKey))
                own.SetValue(SkipValue, 1, RegistryValueKind.DWord);
            if (File.Exists(OldPath)) File.Delete(OldPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Write("No se pudo cerrar la sesión (" + ex.GetType().Name + ").");
            return false;
        }
    }

    public static void Remember(string key)
    {
        try
        {
            using var store = Registry.CurrentUser.CreateSubKey(StoreKey);
            var sealedKey = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser);
            store.SetValue(StoreValue, sealedKey, RegistryValueKind.Binary);
            store.DeleteValue(SkipValue, throwOnMissingValue: false);
            if (File.Exists(OldPath)) File.Delete(OldPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Log.Write("Licencia no guardada (" + ex.GetType().Name + ").");
        }
    }

    /// <summary>Una licencia escrita a mano: puede ser de ArgentFast o de ArgentWin.</summary>
    public static async Task<Result> CheckAsync(string key)
    {
        var result = await CheckAsync(key, Own);
        if (!result.Unknown) return result;
        var shared = await CheckAsync(key, Win);
        return shared.Unknown ? result : shared;
    }

    /// <summary>La licencia guardada por ArgentWin.</summary>
    public static Task<Result> CheckSharedAsync(string key) => CheckAsync(key, Win);

    /// <summary>Abre una sesión, presenta la licencia y cierra la sesión.</summary>
    static async Task<Result> CheckAsync(string key, App app)
    {
        try
        {
            if (Hwid() is not { } hwid) return Refused("No se pudo identificar este equipo.");
            var (started, error) = await CallAsync(app, "init", new()
            {
                ["owner_id"] = OwnerId, ["name"] = app.Name, ["version"] = app.Version, ["hwid"] = hwid,
            });
            if (error is not null) return error;
            var session = started.TryGetProperty("session", out var s) ? s.GetString() ?? "" : "";
            var (answer, denied) = await CallAsync(app, "license", new() { ["session"] = session, ["license"] = key });
            if (denied is not null) return denied;
            // Para no agotar el límite de sesiones simultáneas de la aplicación.
            try { await CallAsync(app, "logout", new() { ["session"] = session }); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
            if (app == Win && !IncludesArgentFast(answer))
                return new Result(false, false, "Tu suscripción no incluye ArgentFast.") { NotIncluded = true };
            return Valid;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new Result(false, true, "No hay conexión con el servidor de licencias.");
        }
        catch (Exception ex)
        {
            Log.Write("Licencia: " + ex.GetType().Name);
            return Refused("No se pudo comprobar la licencia.");
        }
    }

    /// <summary>Una petición. Solo acepta la respuesta si la firma, el nonce y la hora son correctos.</summary>
    static async Task<(JsonElement Answer, Result? Error)> CallAsync(App app, string endpoint, Dictionary<string, string> body)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        body["nonce"] = nonce;
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync(Server + endpoint, content);
        var bytes = await response.Content.ReadAsByteArrayAsync();

        // Los errores sin firma solo pueden rechazar, nunca aceptar.
        if (response.StatusCode != System.Net.HttpStatusCode.OK)
            return (default, Refused(MessageOf(bytes) ?? $"El servidor respondió con el error {(int)response.StatusCode}."));

        var signature = response.Headers.TryGetValues("X-Signature", out var values) ? values.First() : "";
        if (!IsSigned(bytes, signature, app.PublicKey)) return (default, Refused("La respuesta del servidor no es auténtica."));

        using var doc = JsonDocument.Parse(bytes);
        var answer = doc.RootElement.Clone();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!answer.TryGetProperty("ts", out var ts) || !ts.TryGetInt64(out var time) || Math.Abs(now - time) > MaxSkew
            || !answer.TryGetProperty("nonce", out var n) || n.GetString() != nonce)
            return (default, Refused("Revisa la fecha y la hora de tu equipo."));
        if (!answer.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            return (default, Refused(MessageOf(bytes) ?? "Licencia rechazada."));
        return (answer, null);
    }

    static bool IncludesArgentFast(JsonElement answer) =>
        answer.TryGetProperty("user", out var user) && user.TryGetProperty("subscription", out var plan)
        && plan.GetString()?.Replace(" ", "").ToLowerInvariant() is "sub2" or "sub3";

    static bool IsSigned(byte[] body, string signature, string publicKey)
    {
        try
        {
            var sig = Convert.FromBase64String(signature.Trim());
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(Convert.FromBase64String(publicKey), 0));
            verifier.BlockUpdate(body, 0, body.Length);
            return verifier.VerifySignature(sig);
        }
        catch (FormatException) { return false; }
    }

    static string? MessageOf(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("message", out var m)
                && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    static string Translate(string message) => message switch
    {
        "Invalid or already used license" => "La licencia no es válida o ya se usó.",
        "HWID mismatch" => "La licencia está vinculada a otro equipo.",
        "Subscription expired" => "Tu licencia venció.",
        "Subscription paused" => "Tu licencia está en pausa.",
        "Blacklisted" => "Este equipo está bloqueado.",
        "Application is disabled" => "ArgentFast está desactivado por ahora.",
        _ when message.StartsWith("Update required", StringComparison.Ordinal) =>
            "Esta versión ya no es válida. Necesitas la versión nueva.",
        _ => message,
    };

    /// <summary>Identificador estable de esta instalación de Windows, con hash.</summary>
    static string? Hwid()
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        if (key?.GetValue("MachineGuid") is not string guid) return null;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(guid));
        return "HW-" + Convert.ToHexString(hash, 0, 20).ToLowerInvariant();
    }
}
