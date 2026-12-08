using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Tostatronic.Cnc.Produccion;

/// <summary>Cómo terminó una llamada al servidor.</summary>
public enum EstadoRespuesta
{
    Ok,
    /// <summary>409: alguien más cambió el registro; <see cref="RespuestaServidor{T}.Conflicto"/> trae su versión.</summary>
    Conflicto,
    /// <summary>No hubo red, no respondió a tiempo o el servidor no está (502/503/504): se reintenta después.</summary>
    SinConexion,
    /// <summary>401/403 aun después de volver a iniciar sesión, o login rechazado.</summary>
    NoAutorizado,
    /// <summary>404.</summary>
    NoEncontrado,
    /// <summary>Cualquier otro error (400, 413, 500…), con el mensaje del servidor.</summary>
    Error,
}

/// <summary>Resultado de una llamada: nunca se lanza por errores de red o del servidor.</summary>
public sealed class RespuestaServidor<T>
{
    public EstadoRespuesta Estado { get; init; }
    public T? Valor { get; init; }

    /// <summary>Mensaje en español para mostrar ("" si salió bien).</summary>
    public string Mensaje { get; init; } = "";

    /// <summary>Código HTTP (0 si no hubo respuesta).</summary>
    public int Codigo { get; init; }

    /// <summary>La versión del servidor, cuando <see cref="Estado"/> es Conflicto.</summary>
    public ConflictoServidor? Conflicto { get; init; }

    public bool Ok => Estado == EstadoRespuesta.Ok;

    internal static RespuestaServidor<T> Bien(T valor, int codigo = 200) => new() { Estado = EstadoRespuesta.Ok, Valor = valor, Codigo = codigo };

    internal static RespuestaServidor<T> Falla(EstadoRespuesta e, string msg, int codigo = 0, ConflictoServidor? c = null) =>
        new() { Estado = e, Mensaje = msg, Codigo = codigo, Conflicto = c };
}

/// <summary>Cuerpo de un 409: la versión vigente en el servidor.</summary>
public sealed class ConflictoServidor
{
    public string? Message { get; set; }
    public long Rev { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Datos { get; set; }

    public bool Eliminado { get; set; }
}

/// <summary>GET Cnc/estado-servidor.</summary>
public sealed class EstadoServidor
{
    public bool Ok { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Version { get; set; }

    public long Rev { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Hora { get; set; }
}

/// <summary>Un trabajo en GET Cnc/cambios.</summary>
public sealed class CambioTrabajo
{
    public Guid Id { get; set; }
    public long Rev { get; set; }
    public bool Eliminado { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Sucursal { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Usuario { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Modificado { get; set; }

    public bool TieneOriginal { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? NombreOriginal { get; set; }

    /// <summary>El JSON del trabajo (texto).</summary>
    [JsonConverter(typeof(TextoFlexible))]
    public string? Datos { get; set; }
}

/// <summary>Un gasto en GET Cnc/cambios.</summary>
public sealed class CambioGasto
{
    public Guid Id { get; set; }
    public long Rev { get; set; }
    public bool Eliminado { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Sucursal { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Usuario { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Modificado { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Datos { get; set; }
}

/// <summary>Un documento compartido ("configuracion", "desgaste") en GET Cnc/cambios.</summary>
public sealed class CambioDocumento
{
    [JsonConverter(typeof(TextoFlexible))]
    public string? Clave { get; set; }

    public long Rev { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Sucursal { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Usuario { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Modificado { get; set; }

    [JsonConverter(typeof(TextoFlexible))]
    public string? Datos { get; set; }
}

/// <summary>GET Cnc/cambios?desde=rev.</summary>
public sealed class CambiosServidor
{
    public long Rev { get; set; }
    public List<CambioTrabajo>? Trabajos { get; set; }
    public List<CambioGasto>? Gastos { get; set; }
    public List<CambioDocumento>? Documentos { get; set; }
}

/// <summary>Cuerpo de PUT Cnc/trabajos/{id}.</summary>
public sealed class PeticionTrabajo
{
    public long RevBase { get; set; }
    public string Datos { get; set; } = "";
    public bool Eliminado { get; set; }
    public string Folio { get; set; } = "";
    public string Cliente { get; set; } = "";
    public string Telefono { get; set; } = "";
    public string Placa { get; set; } = "";
    public string Estado { get; set; } = "";
    public int Orden { get; set; }
    public decimal Total { get; set; }
}

/// <summary>Cuerpo de PUT Cnc/gastos/{id}.</summary>
public sealed class PeticionGasto
{
    public long RevBase { get; set; }
    public string Datos { get; set; } = "";
    public bool Eliminado { get; set; }
}

/// <summary>Cuerpo de PUT Cnc/documentos/{clave}.</summary>
public sealed class PeticionDocumento
{
    public long RevBase { get; set; }
    public string Datos { get; set; } = "";
}

/// <summary>El ZIP original de un trabajo bajado del servidor.</summary>
public sealed record ArchivoOriginal(byte[] Bytes, string? Nombre);

/// <summary>
/// Cliente HTTP del contrato del servidor de producción ({base}/Auth/login, {base}/Cnc/…). Todo es async,
/// con tiempo límite (15 s; 60 s para el ZIP) y nunca lanza por errores de red o del servidor: regresa
/// <see cref="RespuestaServidor{T}"/> con el estado y un mensaje en español. Solo lanza
/// OperationCanceledException si el llamador cancela. Se puede usar desde varios hilos.
/// </summary>
public sealed class ClienteServidor : IDisposable
{
    public static readonly TimeSpan TiempoLimite = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan TiempoLimiteArchivo = TimeSpan.FromSeconds(60);

    /// <summary>Lo más grande que acepta el servidor para un original.</summary>
    public const long MaxBytesOriginal = 15L * 1024 * 1024;

    internal static readonly JsonSerializerOptions JsonWeb = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpClient _http;
    private readonly Uri? _base;
    private readonly string _sucursal;
    private readonly AutenticacionServidor _auth;
    private readonly string _usuario;
    private readonly string? _secreto;
    private readonly SemaphoreSlim _login = new(1, 1);
    private volatile string? _token;

    /// <remarks>Los id viajan como GUID en minúsculas con guiones (Guid.ToString()).</remarks>
    /// <param name="url">Dirección base, p. ej. "http://host:5100/api".</param>
    /// <param name="secreto">La contraseña (usuario y contraseña) o la llave.</param>
    /// <param name="handler">Para pruebas (servidor falso); null = red de verdad.</param>
    public ClienteServidor(string url, string sucursal, AutenticacionServidor auth, string usuario, string? secreto,
                           HttpMessageHandler? handler = null)
    {
        Url = ConfiguracionProduccion.NormalizarUrl(url);
        _base = Url.Length > 0 ? new Uri(Url + "/") : null;
        _sucursal = (sucursal ?? "").Trim();
        _auth = auth;
        _usuario = (usuario ?? "").Trim();
        _secreto = secreto;
        _http = handler != null
            ? new HttpClient(handler, disposeHandler: false)
            : new HttpClient(new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            }, disposeHandler: true);
        _http.Timeout = Timeout.InfiniteTimeSpan; // cada llamada lleva su propio tiempo límite
    }

    /// <summary>El cliente para la configuración (dirección, sucursal, acceso) y el secreto guardado.</summary>
    public static ClienteServidor Crear(ConfiguracionProduccion cfg, IAlmacenSecretos? secretos, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        string? secreto = secretos?.Leer(SecretosServidor.Nombre(cfg.ServidorAutenticacion));
        return new ClienteServidor(cfg.ServidorUrl, cfg.ServidorSucursal, cfg.ServidorAutenticacion, cfg.ServidorUsuario, secreto, handler);
    }

    /// <summary>La dirección normalizada ("" si no es válida).</summary>
    public string Url { get; }

    public string Sucursal => _sucursal;

    public void Dispose()
    {
        _http.Dispose();
        _login.Dispose();
    }

    // ==================== contrato ====================

    public async Task<RespuestaServidor<EstadoServidor>> EstadoServidorAsync(CancellationToken ct = default)
    {
        var r = await LlamarAsync(() => new HttpRequestMessage(HttpMethod.Get, "Cnc/estado-servidor"), TiempoLimite, ct).ConfigureAwait(false);
        return Json<EstadoServidor>(r);
    }

    /// <summary>Todo lo que cambió después de la revisión <paramref name="desde"/> (0 = todo).</summary>
    public async Task<RespuestaServidor<CambiosServidor>> CambiosAsync(long desde, CancellationToken ct = default)
    {
        var r = await LlamarAsync(() => new HttpRequestMessage(HttpMethod.Get, $"Cnc/cambios?desde={desde}"), TiempoLimite, ct)
            .ConfigureAwait(false);
        return Json<CambiosServidor>(r);
    }

    /// <summary>Reserva (atómicamente, en el servidor) el siguiente número de folio.</summary>
    public async Task<RespuestaServidor<int>> ReservarFolioAsync(CancellationToken ct = default)
    {
        var r = await LlamarAsync(() => new HttpRequestMessage(HttpMethod.Post, "Cnc/folio") { Content = CuerpoJson(new JsonObject()) },
                                  TiempoLimite, ct).ConfigureAwait(false);
        if (r.Estado != EstadoRespuesta.Ok) return RespuestaServidor<int>.Falla(r.Estado, r.Mensaje, r.Codigo);
        return LeerNumero(r, "numero") is { } n && n > 0 && n <= int.MaxValue
            ? RespuestaServidor<int>.Bien((int)n, r.Codigo)
            : RespuestaServidor<int>.Falla(EstadoRespuesta.Error, "El servidor no regresó un número de folio válido.", r.Codigo);
    }

    /// <summary>Crea (revBase 0) o actualiza un trabajo; regresa su revisión nueva.</summary>
    public Task<RespuestaServidor<long>> GuardarTrabajoAsync(Guid id, PeticionTrabajo p, CancellationToken ct = default) =>
        PutRevAsync($"Cnc/trabajos/{id}", p, ct);

    public Task<RespuestaServidor<long>> GuardarGastoAsync(Guid id, PeticionGasto p, CancellationToken ct = default) =>
        PutRevAsync($"Cnc/gastos/{id}", p, ct);

    public Task<RespuestaServidor<long>> GuardarDocumentoAsync(string clave, PeticionDocumento p, CancellationToken ct = default) =>
        PutRevAsync($"Cnc/documentos/{Uri.EscapeDataString(clave)}", p, ct);

    /// <summary>Sube el ZIP original del trabajo; regresa la revisión NUEVA del trabajo.</summary>
    public async Task<RespuestaServidor<long>> SubirOriginalAsync(Guid id, byte[] zip, string nombreArchivo, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(zip);
        if (zip.LongLength > MaxBytesOriginal)
            return RespuestaServidor<long>.Falla(EstadoRespuesta.Error,
                $"El original pesa {zip.LongLength / 1024.0 / 1024.0:0.0} MB y el servidor acepta hasta 15 MB.", 413);
        var r = await LlamarAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Put, $"Cnc/trabajos/{id}/original") { Content = new ByteArrayContent(zip) };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            req.Headers.TryAddWithoutValidation("X-Nombre-Archivo", Uri.EscapeDataString(nombreArchivo ?? "original.zip"));
            return req;
        }, TiempoLimiteArchivo, ct).ConfigureAwait(false);
        if (r.Codigo == 413)
            return RespuestaServidor<long>.Falla(EstadoRespuesta.Error, "El original pasa de 15 MB: el servidor no lo aceptó.", 413);
        return Rev(r);
    }

    /// <summary>Baja el ZIP original del trabajo (NoEncontrado si el servidor no lo tiene).</summary>
    public async Task<RespuestaServidor<ArchivoOriginal>> BajarOriginalAsync(Guid id, CancellationToken ct = default)
    {
        var r = await LlamarAsync(() => new HttpRequestMessage(HttpMethod.Get, $"Cnc/trabajos/{id}/original"), TiempoLimiteArchivo, ct)
            .ConfigureAwait(false);
        if (r.Estado != EstadoRespuesta.Ok) return RespuestaServidor<ArchivoOriginal>.Falla(r.Estado, r.Mensaje, r.Codigo);
        if (r.Cuerpo.Length == 0) return RespuestaServidor<ArchivoOriginal>.Falla(EstadoRespuesta.NoEncontrado, "El servidor regresó el original vacío.", r.Codigo);
        return RespuestaServidor<ArchivoOriginal>.Bien(new ArchivoOriginal(r.Cuerpo, r.NombreArchivo), r.Codigo);
    }

    /// <summary>
    /// Inicia sesión (si aplica) y pide el estado del servidor. Regresa un texto para mostrar: «Conectado:
    /// servidor en rev 42», «No se pudo conectar: …», «Usuario o contraseña incorrectos»…
    /// </summary>
    public async Task<string> ProbarConexionAsync(CancellationToken ct = default)
    {
        if (_base == null)
            return "No se pudo conectar: la dirección del servidor no es válida (debe empezar con http:// o https://).";
        if (_sucursal.Length == 0)
            return "Falta la clave de sucursal: el servidor la exige para registrar y guardar cambios.";
        _token = null; // probar de verdad el usuario y la contraseña
        var r = await EstadoServidorAsync(ct).ConfigureAwait(false);
        return r.Estado switch
        {
            EstadoRespuesta.Ok => $"Conectado: servidor en rev {r.Valor!.Rev}" +
                                  (string.IsNullOrWhiteSpace(r.Valor.Version) ? "" : $" (versión {r.Valor.Version})") + ".",
            EstadoRespuesta.NoAutorizado => r.Mensaje,
            EstadoRespuesta.SinConexion => "No se pudo conectar: " + r.Mensaje,
            EstadoRespuesta.NoEncontrado => "No se pudo conectar: en esa dirección no está el servidor de producción (404). " +
                                            "Revisa la dirección (suele terminar en /api).",
            _ => "El servidor respondió con un error: " + r.Mensaje,
        };
    }

    // ==================== internos ====================

    private sealed class Crudo
    {
        public EstadoRespuesta Estado;
        public int Codigo;
        public byte[] Cuerpo = Array.Empty<byte>();
        public string Mensaje = "";
        public string? NombreArchivo;
    }

    private static Crudo Falla(EstadoRespuesta e, string msg, int codigo = 0) => new() { Estado = e, Mensaje = msg, Codigo = codigo };

    private string TextoNoAutorizado =>
        _auth == AutenticacionServidor.Llave ? "Llave incorrecta: el servidor no la aceptó." : "Usuario o contraseña incorrectos.";

    private async Task<Crudo> LlamarAsync(Func<HttpRequestMessage> crear, TimeSpan limite, CancellationToken ct)
    {
        if (_base == null)
            return Falla(EstadoRespuesta.Error, "La dirección del servidor no es válida (debe empezar con http:// o https://).");
        if (string.IsNullOrEmpty(_secreto))
            return Falla(EstadoRespuesta.NoAutorizado, _auth == AutenticacionServidor.Llave
                ? "Falta la llave del servidor: escríbela en Configuración."
                : "Falta la contraseña del servidor: escríbela en Configuración.");

        if (_auth == AutenticacionServidor.UsuarioContrasena && _token == null)
        {
            var l = await IniciarSesionAsync(null, ct).ConfigureAwait(false);
            if (l != null) return l;
        }
        string? tokenUsado = _token;
        var r = await EnviarAsync(crear, limite, ct).ConfigureAwait(false);
        if (r.Codigo == 401 && _auth == AutenticacionServidor.UsuarioContrasena)
        {
            // el token caducó: un re-login y un reintento
            var l = await IniciarSesionAsync(tokenUsado, ct).ConfigureAwait(false);
            if (l != null) return l;
            r = await EnviarAsync(crear, limite, ct).ConfigureAwait(false);
        }
        if (r.Codigo is 401 or 403)
            return Falla(EstadoRespuesta.NoAutorizado,
                r.Codigo == 403 ? "El servidor no permite esta operación a este usuario (403)." : TextoNoAutorizado, r.Codigo);
        return r;
    }

    /// <summary>Login; null si salió bien. <paramref name="tokenViejo"/>: solo se repite si nadie lo renovó ya.</summary>
    private async Task<Crudo?> IniciarSesionAsync(string? tokenViejo, CancellationToken ct)
    {
        await _login.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token != null && _token != tokenViejo) return null; // otro hilo ya inició sesión
            _token = null;
            var cuerpo = new JsonObject { ["NombreUsuario"] = _usuario, ["Contraseña"] = _secreto };
            var r = await EnviarAsync(() => new HttpRequestMessage(HttpMethod.Post, "Auth/login") { Content = CuerpoJson(cuerpo) },
                                      TiempoLimite, ct, conAutenticacion: false).ConfigureAwait(false);
            if (r.Estado == EstadoRespuesta.SinConexion) return r;
            if (r.Codigo is 400 or 401 or 403)
                return Falla(EstadoRespuesta.NoAutorizado, TextoNoAutorizado, r.Codigo);
            if (r.Estado != EstadoRespuesta.Ok)
                return Falla(r.Estado == EstadoRespuesta.NoEncontrado ? EstadoRespuesta.Error : r.Estado,
                             "No se pudo iniciar sesión en el servidor: " + r.Mensaje, r.Codigo);
            string? token = null;
            try
            {
                using var doc = JsonDocument.Parse(r.Cuerpo);
                token = BuscarToken(doc.RootElement, 0);
            }
            catch (JsonException) { }
            if (string.IsNullOrWhiteSpace(token))
                return Falla(EstadoRespuesta.Error, "El servidor no regresó un token al iniciar sesión.", r.Codigo);
            _token = token;
            return null;
        }
        finally { _login.Release(); }
    }

    /// <summary>La propiedad "token" (sin distinguir mayúsculas), en la raíz o un nivel adentro (p. ej. data.token).</summary>
    internal static string? BuscarToken(JsonElement e, int nivel)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        foreach (var p in e.EnumerateObject())
            if (p.Name.Equals("token", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                return p.Value.GetString();
        if (nivel == 0)
            foreach (var p in e.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object && BuscarToken(p.Value, 1) is { } t)
                    return t;
        return null;
    }

    private async Task<Crudo> EnviarAsync(Func<HttpRequestMessage> crear, TimeSpan limite, CancellationToken ct, bool conAutenticacion = true)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(limite);
        try
        {
            using var req = crear();
            req.RequestUri = new Uri(_base!, req.RequestUri!.OriginalString);
            if (conAutenticacion)
            {
                if (_auth == AutenticacionServidor.Llave) req.Headers.TryAddWithoutValidation("X-Api-Key", _secreto);
                else if (_token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            }
            if (_sucursal.Length > 0) req.Headers.TryAddWithoutValidation("X-Sucursal-Id", _sucursal);

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
            byte[] cuerpo = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            int codigo = (int)resp.StatusCode;
            var c = new Crudo { Codigo = codigo, Cuerpo = cuerpo };
            if (resp.Headers.TryGetValues("X-Nombre-Archivo", out var nombres) || resp.Content.Headers.TryGetValues("X-Nombre-Archivo", out nombres))
                c.NombreArchivo = nombres.FirstOrDefault() is { Length: > 0 } n ? Uri.UnescapeDataString(n) : null;
            if (resp.IsSuccessStatusCode) { c.Estado = EstadoRespuesta.Ok; return c; }

            string msg = MensajeDe(cuerpo);
            c.Estado = codigo switch
            {
                409 => EstadoRespuesta.Conflicto,
                404 => EstadoRespuesta.NoEncontrado,
                401 or 403 => EstadoRespuesta.NoAutorizado,
                502 or 503 or 504 => EstadoRespuesta.SinConexion,
                _ => EstadoRespuesta.Error,
            };
            c.Mensaje = c.Estado == EstadoRespuesta.SinConexion
                ? $"el servidor no está disponible ({codigo}{(msg.Length > 0 ? ": " + msg : "")})."
                : $"{(msg.Length > 0 ? msg : resp.ReasonPhrase ?? "error")} ({codigo}).";
            return c;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Falla(EstadoRespuesta.SinConexion, $"el servidor no respondió en {limite.TotalSeconds:0} s.");
        }
        catch (HttpRequestException ex)
        {
            return Falla(EstadoRespuesta.SinConexion, "no hay conexión con el servidor (" + Raiz(ex) + ").");
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
        {
            return Falla(EstadoRespuesta.SinConexion, "no hay conexión con el servidor (" + Raiz(ex) + ").");
        }
    }

    private static string Raiz(Exception ex)
    {
        while (ex.InnerException != null) ex = ex.InnerException;
        return ex.Message.TrimEnd('.');
    }

    private static string MensajeDe(byte[] cuerpo)
    {
        if (cuerpo.Length == 0) return "";
        try
        {
            using var doc = JsonDocument.Parse(cuerpo);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Name.Equals("message", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                        return p.Value.GetString() ?? "";
            return "";
        }
        catch (JsonException)
        {
            string texto = Encoding.UTF8.GetString(cuerpo).Trim();
            return texto.Length > 200 ? texto[..200] : texto;
        }
    }

    private static StringContent CuerpoJson(JsonNode nodo) => new(nodo.ToJsonString(JsonWeb), Encoding.UTF8, "application/json");

    private async Task<RespuestaServidor<long>> PutRevAsync(string ruta, object cuerpo, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(cuerpo, cuerpo.GetType(), JsonWeb);
        var r = await LlamarAsync(() => new HttpRequestMessage(HttpMethod.Put, ruta)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }, TiempoLimite, ct).ConfigureAwait(false);
        return Rev(r);
    }

    private static RespuestaServidor<long> Rev(Crudo r)
    {
        if (r.Estado == EstadoRespuesta.Conflicto)
        {
            ConflictoServidor? c = null;
            try { c = JsonSerializer.Deserialize<ConflictoServidor>(r.Cuerpo, JsonWeb); }
            catch (JsonException) { }
            return RespuestaServidor<long>.Falla(EstadoRespuesta.Conflicto, c?.Message ?? r.Mensaje, r.Codigo, c ?? new ConflictoServidor());
        }
        if (r.Estado != EstadoRespuesta.Ok) return RespuestaServidor<long>.Falla(r.Estado, r.Mensaje, r.Codigo);
        return LeerNumero(r, "rev") is { } rev
            ? RespuestaServidor<long>.Bien(rev, r.Codigo)
            : RespuestaServidor<long>.Falla(EstadoRespuesta.Error, "El servidor no regresó la revisión (rev).", r.Codigo);
    }

    private static long? LeerNumero(Crudo r, string propiedad)
    {
        try
        {
            using var doc = JsonDocument.Parse(r.Cuerpo);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Name.Equals(propiedad, StringComparison.OrdinalIgnoreCase))
                {
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out long n)) return n;
                    if (p.Value.ValueKind == JsonValueKind.String && long.TryParse(p.Value.GetString(), out n)) return n;
                }
        }
        catch (JsonException) { }
        return null;
    }

    private static RespuestaServidor<T> Json<T>(Crudo r) where T : class
    {
        if (r.Estado != EstadoRespuesta.Ok) return RespuestaServidor<T>.Falla(r.Estado, r.Mensaje, r.Codigo);
        try
        {
            var v = JsonSerializer.Deserialize<T>(r.Cuerpo, JsonWeb);
            return v != null ? RespuestaServidor<T>.Bien(v, r.Codigo)
                : RespuestaServidor<T>.Falla(EstadoRespuesta.Error, "El servidor regresó una respuesta vacía.", r.Codigo);
        }
        catch (JsonException ex)
        {
            return RespuestaServidor<T>.Falla(EstadoRespuesta.Error, "El servidor regresó algo que no se entiende: " + ex.Message, r.Codigo);
        }
    }
}

/// <summary>
/// Lee como texto un string, un número o un booleano; un objeto o arreglo se guarda como su JSON. Así
/// "datos" funciona aunque el servidor lo mande como objeto y "sucursal" aunque sea un número.
/// </summary>
internal sealed class TextoFlexible : JsonConverter<string?>
{
    public override bool HandleNull => true;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        using var d = JsonDocument.ParseValue(ref reader);
        return d.RootElement.GetRawText();
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value == null) writer.WriteNullValue();
        else writer.WriteStringValue(value);
    }
}
