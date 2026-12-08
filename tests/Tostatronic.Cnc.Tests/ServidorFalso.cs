using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tostatronic.Cnc.Tests;

/// <summary>
/// Servidor de producción falso, en memoria, que implementa el contrato completo (login, cambios, folio,
/// trabajos, gastos, documentos, original) como HttpMessageHandler. Igual que el real: guarda y devuelve los id
/// en minúsculas, exige X-Sucursal-Id para escribir (400), puede contestar 503 y tiene un interruptor «sin red».
/// </summary>
internal sealed class ServidorFalso : HttpMessageHandler
{
    public sealed record Peticion(string Metodo, string Ruta, string Cuerpo, string? Sucursal);

    private sealed class Reg
    {
        public long Rev;
        public bool Eliminado;
        public string Datos = "";
        public string Sucursal = "";
        public bool TieneOriginal;
        public string? NombreOriginal;
        public byte[]? Original;
        public DateTime Modificado;
    }

    private readonly object _lock = new();
    private readonly HashSet<string> _tokens = new();
    private readonly Dictionary<string, Reg> _trabajos = new();
    private readonly Dictionary<string, Reg> _gastos = new();
    private readonly Dictionary<string, Reg> _documentos = new();
    private long _rev;
    private int _folio;

    public ServidorFalso(string baseUrl = "http://servidor-falso:5100/api") => Base = baseUrl;

    public string Base { get; }
    public string Usuario { get; set; } = "taller";
    public string Contrasena { get; set; } = "secreta";
    public string Llave { get; set; } = "llave-123";

    /// <summary>Simula que no hay red (lanza HttpRequestException).</summary>
    public bool SinRed { get; set; }

    /// <summary>Simula "base ocupada": todo contesta 503 {message}.</summary>
    public bool Ocupado { get; set; }

    public int Logins { get; private set; }
    public List<Peticion> Peticiones { get; } = new();

    /// <summary>Se llama (fuera del candado) justo después de servir un GET cambios.</summary>
    public Action? DespuesDeCambios { get; set; }

    public long Rev { get { lock (_lock) return _rev; } }

    public void InvalidarTokens() { lock (_lock) _tokens.Clear(); }

    public string? DatosTrabajo(Guid id) { lock (_lock) return _trabajos.TryGetValue(Id(id), out var r) ? r.Datos : null; }

    public int CuantosTrabajos { get { lock (_lock) return _trabajos.Count(t => !t.Value.Eliminado); } }

    public bool TieneOriginal(Guid id) { lock (_lock) return _trabajos.TryGetValue(Id(id), out var r) && r.Original != null; }

    /// <summary>Otra sucursal cambia un trabajo directamente (para provocar un 409).</summary>
    public void CambiarTrabajo(Guid id, Action<JsonObject> cambio)
    {
        lock (_lock)
        {
            var r = _trabajos[Id(id)];
            var n = JsonNode.Parse(r.Datos)!.AsObject();
            cambio(n);
            r.Datos = n.ToJsonString();
            r.Rev = ++_rev;
        }
    }

    private static string Id(Guid g) => g.ToString();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (SinRed) throw new HttpRequestException("No se puede establecer una conexión (prueba: sin red).");
        string cuerpo = req.Content == null ? "" : req.Content.ReadAsStringAsync(ct).Result;
        byte[] bytes = req.Content == null ? Array.Empty<byte>() : req.Content.ReadAsByteArrayAsync(ct).Result;
        string url = req.RequestUri!.ToString();
        if (!url.StartsWith(Base + "/", StringComparison.Ordinal))
            return Task.FromResult(Responder(HttpStatusCode.NotFound, new JsonObject { ["message"] = "otra dirección" }));
        string ruta = url[(Base.Length + 1)..];
        string? sucursal = req.Headers.TryGetValues("X-Sucursal-Id", out var v) ? v.First() : null;
        HttpResponseMessage resp;
        bool cambios = false;
        lock (_lock)
        {
            Peticiones.Add(new Peticion(req.Method.Method, ruta, req.Content?.Headers.ContentType?.MediaType == "application/zip" ? "" : cuerpo, sucursal));
            resp = Atender(req, ruta, cuerpo, bytes, sucursal, ref cambios);
        }
        if (cambios) DespuesDeCambios?.Invoke();
        return Task.FromResult(resp);
    }

    private HttpResponseMessage Atender(HttpRequestMessage req, string ruta, string cuerpo, byte[] bytes, string? sucursal, ref bool cambios)
    {
        if (Ocupado) return Error(HttpStatusCode.ServiceUnavailable, "La base de datos está ocupada.");
        string metodo = req.Method.Method;

        if (ruta == "Auth/login" && metodo == "POST")
        {
            var b = JsonNode.Parse(cuerpo)!.AsObject();
            if ((string?)b["NombreUsuario"] != Usuario || (string?)b["Contraseña"] != Contrasena)
                return Error(HttpStatusCode.Unauthorized, "Credenciales inválidas.");
            Logins++;
            string tok = Guid.NewGuid().ToString("N");
            _tokens.Add(tok);
            return Responder(HttpStatusCode.OK, new JsonObject { ["data"] = new JsonObject { ["Token"] = tok, ["expira"] = 3600 } });
        }

        bool autorizado = req.Headers.TryGetValues("X-Api-Key", out var k) ? k.First() == Llave
            : req.Headers.Authorization is { Scheme: "Bearer" } a && _tokens.Contains(a.Parameter ?? "");
        if (!autorizado) return Error(HttpStatusCode.Unauthorized, "No autorizado.");
        if (metodo is "PUT" or "POST" && string.IsNullOrWhiteSpace(sucursal))
            return Error(HttpStatusCode.BadRequest, "Falta la cabecera X-Sucursal-Id.");

        string sinQuery = ruta.Split('?')[0];
        var partes = sinQuery.Split('/');
        if (metodo == "GET" && sinQuery == "Cnc/estado-servidor")
            return Responder(HttpStatusCode.OK, new JsonObject { ["ok"] = true, ["version"] = "falso-1", ["rev"] = _rev, ["hora"] = Hora(DateTime.UtcNow) });
        if (metodo == "GET" && sinQuery == "Cnc/cambios")
        {
            long desde = long.Parse(ruta.Split("desde=")[1], CultureInfo.InvariantCulture);
            var o = new JsonObject
            {
                ["rev"] = _rev,
                ["trabajos"] = new JsonArray(_trabajos.Where(x => x.Value.Rev > desde).Select(x => (JsonNode)new JsonObject
                {
                    ["id"] = x.Key, ["rev"] = x.Value.Rev, ["eliminado"] = x.Value.Eliminado, ["sucursal"] = x.Value.Sucursal,
                    ["usuario"] = Usuario, ["modificado"] = Hora(x.Value.Modificado), ["tieneOriginal"] = x.Value.TieneOriginal,
                    ["nombreOriginal"] = x.Value.NombreOriginal, ["datos"] = x.Value.Datos,
                }).ToArray()),
                ["gastos"] = new JsonArray(_gastos.Where(x => x.Value.Rev > desde).Select(x => (JsonNode)new JsonObject
                {
                    ["id"] = x.Key, ["rev"] = x.Value.Rev, ["eliminado"] = x.Value.Eliminado, ["sucursal"] = x.Value.Sucursal,
                    ["usuario"] = Usuario, ["modificado"] = Hora(x.Value.Modificado), ["datos"] = x.Value.Datos,
                }).ToArray()),
                ["documentos"] = new JsonArray(_documentos.Where(x => x.Value.Rev > desde).Select(x => (JsonNode)new JsonObject
                {
                    ["clave"] = x.Key, ["rev"] = x.Value.Rev, ["sucursal"] = x.Value.Sucursal, ["usuario"] = Usuario,
                    ["modificado"] = Hora(x.Value.Modificado), ["datos"] = x.Value.Datos,
                }).ToArray()),
            };
            cambios = true;
            return Responder(HttpStatusCode.OK, o);
        }
        if (metodo == "POST" && sinQuery == "Cnc/folio")
            return Responder(HttpStatusCode.OK, new JsonObject { ["numero"] = ++_folio });

        if (partes.Length >= 3 && partes[0] == "Cnc" && partes[1] is "trabajos" or "gastos")
        {
            if (!Guid.TryParse(partes[2], out var g) || partes[2] != g.ToString())
                return Error(HttpStatusCode.BadRequest, "El id debe ser un GUID en minúsculas.");
            var tabla = partes[1] == "trabajos" ? _trabajos : _gastos;
            if (partes.Length == 4 && partes[3] == "original" && partes[1] == "trabajos")
            {
                if (!tabla.TryGetValue(partes[2], out var t)) return Error(HttpStatusCode.NotFound, "No existe el trabajo.");
                if (metodo == "GET")
                {
                    if (t.Original == null) return Error(HttpStatusCode.NotFound, "Sin original.");
                    var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(t.Original) };
                    r.Headers.TryAddWithoutValidation("X-Nombre-Archivo", Uri.EscapeDataString(t.NombreOriginal ?? "original.zip"));
                    return r;
                }
                if (bytes.Length > 15 * 1024 * 1024) return Error(HttpStatusCode.RequestEntityTooLarge, "Muy grande.");
                t.Original = bytes;
                t.TieneOriginal = true;
                t.NombreOriginal = req.Headers.TryGetValues("X-Nombre-Archivo", out var n) ? Uri.UnescapeDataString(n.First()) : null;
                t.Rev = ++_rev;
                return Responder(HttpStatusCode.OK, new JsonObject { ["rev"] = t.Rev, ["bytes"] = bytes.Length });
            }
            if (metodo == "PUT") return Guardar(tabla, partes[2], cuerpo, sucursal!);
        }
        if (partes.Length == 3 && partes[0] == "Cnc" && partes[1] == "documentos" && metodo == "PUT")
            return Guardar(_documentos, partes[2], cuerpo, sucursal!);
        return Error(HttpStatusCode.NotFound, "Ruta desconocida: " + ruta);
    }

    private HttpResponseMessage Guardar(Dictionary<string, Reg> tabla, string clave, string cuerpo, string sucursal)
    {
        var b = JsonNode.Parse(cuerpo)!.AsObject();
        long revBase = (long)b["revBase"]!;
        tabla.TryGetValue(clave, out var r);
        if ((r?.Rev ?? 0) != revBase)
            return Responder(HttpStatusCode.Conflict, new JsonObject
            {
                ["message"] = "Otra sucursal cambió el registro.", ["rev"] = r?.Rev ?? 0, ["datos"] = r?.Datos, ["eliminado"] = r?.Eliminado ?? false,
            });
        r ??= tabla[clave] = new Reg();
        r.Datos = (string)b["datos"]!;
        r.Eliminado = (bool?)b["eliminado"] ?? false;
        r.Sucursal = sucursal;
        r.Modificado = DateTime.UtcNow;
        r.Rev = ++_rev;
        return Responder(HttpStatusCode.OK, new JsonObject { ["rev"] = r.Rev });
    }

    private static string Hora(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static HttpResponseMessage Error(HttpStatusCode c, string msg) => Responder(c, new JsonObject { ["message"] = msg });

    private static HttpResponseMessage Responder(HttpStatusCode c, JsonNode o) =>
        new(c) { Content = new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json") };
}
