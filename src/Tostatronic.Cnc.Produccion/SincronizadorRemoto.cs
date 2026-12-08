using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tostatronic.Cnc.Cam.Jobs;

namespace Tostatronic.Cnc.Produccion;

/// <summary>Lo que pasó en una sincronización.</summary>
public sealed class ResultadoSincronizacion
{
    /// <summary>¿Se pudo hablar con el servidor?</summary>
    public bool Conectado { get; set; }

    /// <summary>Registros que llegaron del servidor y se aplicaron aquí.</summary>
    public int Bajados { get; set; }

    /// <summary>Registros (y originales) que se subieron.</summary>
    public int Subidos { get; set; }

    /// <summary>Cambios de esta computadora que siguen sin subir.</summary>
    public int Pendientes { get; set; }

    /// <summary>Cambios locales que se descartaron porque otra sucursal cambió lo mismo (gana el servidor).</summary>
    public List<string> Conflictos { get; } = new();

    /// <summary>Otros avisos (folios renumerados, configuración compartida que llegó, original muy grande…).</summary>
    public List<string> Avisos { get; } = new();

    /// <summary>Por qué no se pudo sincronizar (o qué falló), null si todo bien.</summary>
    public string? Error { get; set; }

    /// <summary>¿Modo local? (no se intentó nada).</summary>
    public bool EsModoLocal { get; init; }

    /// <summary>¿Llegó una configuración compartida nueva? (la aplicación la guarda en produccion.json).</summary>
    public bool ConfiguracionCambiada { get; set; }

    public DateTime Hora { get; init; } = DateTime.Now;

    public static ResultadoSincronizacion ModoLocal() => new() { EsModoLocal = true };

    /// <summary>Una línea para mostrar.</summary>
    public string Resumen()
    {
        if (EsModoLocal) return "Modo local: no hay servidor.";
        var sb = new StringBuilder();
        sb.Append(Conectado && Error == null ? $"Sincronizado {Hora:HH:mm}" : "Sin conexión" + (Error != null ? ": " + Error : ""));
        if (Bajados > 0) sb.Append($" · {Bajados} recibido(s)");
        if (Subidos > 0) sb.Append($" · {Subidos} subido(s)");
        if (Pendientes > 0) sb.Append($" · {Pendientes} cambio(s) por subir");
        if (Conflictos.Count > 0) sb.Append($" · {Conflictos.Count} conflicto(s)");
        return sb.ToString();
    }
}

/// <summary>Resultado de asegurar los programas de un trabajo en esta computadora.</summary>
public sealed class ResultadoArchivos
{
    /// <summary>¿Están todos los programas (y el original)?</summary>
    public bool Listo { get; init; }

    public string Mensaje { get; init; } = "";

    /// <summary>Programas que se regeneraron aquí.</summary>
    public List<string> Regenerados { get; init; } = new();

    /// <summary>Programas que no se pudieron conseguir.</summary>
    public List<string> Faltantes { get; init; } = new();

    /// <summary>¿Se bajó el original del servidor?</summary>
    public bool OriginalBajado { get; init; }

    public static ResultadoArchivos Listos(string mensaje = "") => new() { Listo = true, Mensaje = mensaje };

    public static ResultadoArchivos Falla(string mensaje, List<string>? faltantes = null) =>
        new() { Listo = false, Mensaje = mensaje, Faltantes = faltantes ?? new() };
}

/// <summary>No se pudo hablar con el servidor para algo que lo necesita (p. ej. el folio al registrar).</summary>
public sealed class ServidorNoDisponibleException : InvalidOperationException
{
    public ServidorNoDisponibleException(string mensaje) : base(mensaje) { }
}

/// <summary>
/// Sincroniza un <see cref="AlmacenProduccion"/> (la copia local) con el servidor: baja lo que cambió, sube lo
/// que cambió aquí (registros cuya huella difiere de la última sincronizada) con control de concurrencia
/// optimista, y gana el servidor en los conflictos. El estado vive en sincronizacion.json, ligado a la
/// dirección del servidor. Las sincronizaciones no se enciman (SemaphoreSlim); la red se espera sin bloquear
/// y los cambios al almacén se hacen en el contexto del llamador.
/// </summary>
public sealed class SincronizadorRemoto
{
    public const string ArchivoEstado = "sincronizacion.json";
    public const string DocConfiguracion = "configuracion";
    public const string DocDesgaste = "desgaste";

    private readonly AlmacenProduccion _a;
    private readonly ClienteServidor _cli;
    private readonly SemaphoreSlim _sem = new(1, 1);
    private EstadoSync _st;

    internal SincronizadorRemoto(AlmacenProduccion almacen, ClienteServidor cliente)
    {
        _a = almacen;
        _cli = cliente;
        _st = CargarEstado();
    }

    public ClienteServidor Cliente => _cli;

    /// <summary>El resultado de la última sincronización (null si aún no hay).</summary>
    public ResultadoSincronizacion? UltimoResultado { get; private set; }

    /// <summary>Cuándo se sincronizó bien por última vez.</summary>
    public DateTime? UltimaSincronizacion => _st.UltimaSincronizacion;

    /// <summary>La revisión global del servidor que ya se vio.</summary>
    public long RevVisto => _st.RevVisto;

    /// <summary>¿Hay una sincronización en curso?</summary>
    public bool Sincronizando => _sem.CurrentCount == 0;

    /// <summary>Se aplicó una configuración compartida que llegó del servidor (hay que guardarla en produccion.json).</summary>
    public event Action? ConfiguracionRecibida;

    private string RutaEstado => Path.Combine(_a.Carpeta, ArchivoEstado);
    private ConfiguracionProduccion Cfg => _a.Configuracion;

    // ==================== sincronizar ====================

    public async Task<ResultadoSincronizacion> SincronizarAsync(CancellationToken ct = default)
    {
        await _sem.WaitAsync(ct);
        try
        {
            var r = new ResultadoSincronizacion();
            try
            {
                if (await BajarAsync(r, ct) && await ReconciliarFoliosAsync(r, ct))
                    await SubirAsync(r, ct);
            }
            finally
            {
                r.Pendientes = ContarPendientes();
                if (r.Conectado && r.Error == null) _st.UltimaSincronizacion = r.Hora;
                GuardarEstado();
                UltimoResultado = r;
            }
            if (r.ConfiguracionCambiada) ConfiguracionRecibida?.Invoke();
            return r;
        }
        finally { _sem.Release(); }
    }

    /// <summary>Anota un error de la llamada; regresa false si hay que dejar de intentar (sin conexión o sin acceso).</summary>
    private static bool Anotar<T>(ResultadoSincronizacion r, RespuestaServidor<T> resp, string que)
    {
        if (resp.Estado is EstadoRespuesta.SinConexion or EstadoRespuesta.NoAutorizado)
        {
            r.Conectado = false;
            r.Error = resp.Estado == EstadoRespuesta.SinConexion ? "Sin conexión con el servidor: " + resp.Mensaje : resp.Mensaje;
            return false;
        }
        r.Avisos.Add($"No se pudo {que}: {resp.Mensaje}");
        r.Error ??= $"No se pudo {que}: {resp.Mensaje}";
        return true;
    }

    // ---- bajar ----

    private async Task<bool> BajarAsync(ResultadoSincronizacion r, CancellationToken ct)
    {
        var resp = await _cli.CambiosAsync(_st.RevVisto, ct);
        if (!resp.Ok)
        {
            Anotar(r, resp, "bajar los cambios");
            r.Conectado = resp.Estado is not (EstadoRespuesta.SinConexion or EstadoRespuesta.NoAutorizado);
            return false;
        }
        r.Conectado = true;
        var c = resp.Valor!;
        _a.Silencioso(() =>
        {
            foreach (var t in c.Trabajos ?? new()) AplicarTrabajo(t, r);
            foreach (var g in c.Gastos ?? new()) AplicarGasto(g, r);
            foreach (var d in c.Documentos ?? new()) AplicarDocumento(d, r);
        });
        _st.RevVisto = Math.Max(_st.RevVisto, c.Rev);
        return true;
    }

    private void AplicarTrabajo(CambioTrabajo c, ResultadoSincronizacion r)
    {
        _st.Trabajos.TryGetValue(c.Id, out var reg);
        if (reg != null && reg.Rev >= c.Rev) return; // ya lo tenemos (o es nuestro propio cambio)
        var local = _a.Buscar(c.Id);
        bool sucio = local != null && (reg == null || Huella(AlmacenProduccion.DatosDe(local)) != reg.Huella);
        reg ??= _st.Trabajos[c.Id] = new RegistroSync();
        reg.Sucursal = c.Sucursal ?? reg.Sucursal;
        reg.TieneOriginal = c.TieneOriginal;
        reg.NombreOriginal = c.NombreOriginal ?? reg.NombreOriginal;

        if (c.Eliminado)
        {
            reg.Rev = c.Rev;
            reg.Eliminado = true;
            reg.Huella = "";
            if (local != null)
            {
                _a.QuitarTrabajo(c.Id);
                if (sucio) r.Conflictos.Add($"Otra sucursal eliminó {local.Folio}; se descartó tu cambio.");
            }
            r.Bajados++;
            return;
        }

        Trabajo nuevo;
        try { nuevo = _a.TrabajoDeDatos(c.Datos ?? "", local); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            r.Avisos.Add($"Un trabajo del servidor no se pudo leer ({ex.Message}); se ignoró.");
            reg.Rev = c.Rev;
            return;
        }
        if (string.IsNullOrEmpty(nuevo.Sucursal)) nuevo.Sucursal = c.Sucursal ?? "";
        _a.PonerTrabajo(nuevo);
        reg.Rev = c.Rev;
        reg.Eliminado = false;
        reg.Huella = Huella(AlmacenProduccion.DatosDe(nuevo));
        if (sucio) r.Conflictos.Add($"Otra sucursal cambió {nuevo.Folio}; se cargó su versión (tu cambio local se descartó).");
        r.Bajados++;
    }

    private void AplicarGasto(CambioGasto c, ResultadoSincronizacion r)
    {
        _st.Gastos.TryGetValue(c.Id, out var reg);
        if (reg != null && reg.Rev >= c.Rev) return;
        var local = _a.GastosSinOrden.FirstOrDefault(g => g.Id == c.Id);
        bool sucio = reg != null && !reg.Eliminado && (local == null || Huella(DatosGasto(local)) != reg.Huella);
        reg ??= _st.Gastos[c.Id] = new RegistroSync();
        reg.Sucursal = c.Sucursal ?? reg.Sucursal;

        if (c.Eliminado)
        {
            if (local != null) _a.QuitarGasto(c.Id);
            reg.Rev = c.Rev;
            reg.Eliminado = true;
            reg.Huella = "";
            if (sucio && local != null) r.Conflictos.Add($"Otra sucursal eliminó el gasto «{local.Concepto}»; se descartó tu cambio.");
            r.Bajados++;
            return;
        }
        Gasto g;
        try { g = JsonSerializer.Deserialize<Gasto>(c.Datos ?? "", ConfiguracionProduccion.Json) ?? throw new JsonException("gasto vacío"); }
        catch (JsonException ex)
        {
            r.Avisos.Add($"Un gasto del servidor no se pudo leer ({ex.Message}); se ignoró.");
            reg.Rev = c.Rev;
            return;
        }
        g.Id = c.Id;
        g.Concepto ??= "";
        _a.PonerGasto(g);
        reg.Rev = c.Rev;
        reg.Eliminado = false;
        reg.Datos = DatosGasto(g);
        reg.Huella = Huella(reg.Datos);
        if (sucio) r.Conflictos.Add($"Otra sucursal cambió el gasto «{g.Concepto}»; se cargó su versión (tu cambio local se descartó).");
        r.Bajados++;
    }

    private void AplicarDocumento(CambioDocumento c, ResultadoSincronizacion r)
    {
        string clave = c.Clave ?? "";
        if (clave != DocConfiguracion && clave != DocDesgaste) return; // documentos que esta versión no usa
        _st.Documentos.TryGetValue(clave, out var reg);
        if (reg != null && reg.Rev >= c.Rev) return;
        string local = DatosDocumento(clave);
        bool sucio = reg != null && Huella(local) != reg.Huella;
        bool primeraVez = reg == null;
        reg ??= _st.Documentos[clave] = new RegistroSync();
        try
        {
            if (clave == DocConfiguracion)
            {
                var copia = Cfg.Clone();
                copia.AplicarNegocio(c.Datos ?? "");
                string servidor = copia.NegocioJson();
                bool distinto = servidor != local;
                if (distinto)
                {
                    Cfg.AplicarNegocio(c.Datos ?? "");
                    r.ConfiguracionCambiada = true;
                    if (sucio) r.Conflictos.Add("Otra sucursal cambió la configuración (costos, tarifas…); se cargó su versión (tu cambio se descartó).");
                    else r.Avisos.Add(primeraVez
                        ? "Se cargó la configuración compartida del servidor (costos, tarifas, reglas del taller)."
                        : "Llegó la configuración compartida actualizada (costos, tarifas, reglas del taller).");
                }
                reg.Huella = Huella(Cfg.NegocioJson());
                reg.Datos = null;
            }
            else
            {
                var servidor = JsonSerializer.Deserialize<DesgasteBrocas>(c.Datos ?? "", ConfiguracionProduccion.Json)
                               ?? throw new JsonException("desgaste vacío");
                var aplicado = servidor;
                if (sucio && reg.Datos != null)
                    aplicado = MezclarDesgaste(servidor, _a.LeerDesgaste(),
                        JsonSerializer.Deserialize<DesgasteBrocas>(reg.Datos, ConfiguracionProduccion.Json) ?? new DesgasteBrocas());
                _a.PonerDesgaste(aplicado);
                reg.Datos = DatosDesgaste(servidor);
                reg.Huella = Huella(reg.Datos);
            }
        }
        catch (JsonException ex)
        {
            r.Avisos.Add($"El documento «{clave}» del servidor no se pudo leer ({ex.Message}); se ignoró.");
        }
        reg.Rev = c.Rev;
        r.Bajados++;
    }

    /// <summary>
    /// Desgaste: los contadores se suman (lo que avanzó aquí desde la última vez sincronizada + lo del servidor);
    /// si aquí se cambió la broca después que allá, gana el cambio de broca de aquí.
    /// </summary>
    internal static DesgasteBrocas MezclarDesgaste(DesgasteBrocas servidor, DesgasteBrocas local, DesgasteBrocas baseSync)
    {
        var m = new DesgasteBrocas
        {
            Cm2DesdeCambioDesbaste = servidor.Cm2DesdeCambioDesbaste,
            OrificiosDesdeCambioPerforacion = servidor.OrificiosDesdeCambioPerforacion,
            UltimoCambioDesbaste = servidor.UltimoCambioDesbaste,
            UltimoCambioPerforacion = servidor.UltimoCambioPerforacion,
        };
        if (local.UltimoCambioDesbaste == baseSync.UltimoCambioDesbaste)
            m.Cm2DesdeCambioDesbaste += Math.Max(0, local.Cm2DesdeCambioDesbaste - baseSync.Cm2DesdeCambioDesbaste);
        else if (local.UltimoCambioDesbaste > (servidor.UltimoCambioDesbaste ?? DateTime.MinValue))
        {
            m.Cm2DesdeCambioDesbaste = local.Cm2DesdeCambioDesbaste;
            m.UltimoCambioDesbaste = local.UltimoCambioDesbaste;
        }
        if (local.UltimoCambioPerforacion == baseSync.UltimoCambioPerforacion)
            m.OrificiosDesdeCambioPerforacion += Math.Max(0, local.OrificiosDesdeCambioPerforacion - baseSync.OrificiosDesdeCambioPerforacion);
        else if (local.UltimoCambioPerforacion > (servidor.UltimoCambioPerforacion ?? DateTime.MinValue))
        {
            m.OrificiosDesdeCambioPerforacion = local.OrificiosDesdeCambioPerforacion;
            m.UltimoCambioPerforacion = local.UltimoCambioPerforacion;
        }
        return m;
    }

    // ---- folios de trabajos que el servidor no conoce (primera activación, o registrados en modo local) ----

    private async Task<bool> ReconciliarFoliosAsync(ResultadoSincronizacion r, CancellationToken ct)
    {
        while (true)
        {
            var t = _a.Trabajos.Where(x => !_st.Trabajos.ContainsKey(x.Id))
                .OrderBy(x => AlmacenProduccion.NumeroDeFolio(x.Folio)).ThenBy(x => x.FechaRegistro).FirstOrDefault();
            if (t == null) return true;
            int objetivo = AlmacenProduccion.NumeroDeFolio(t.Folio);
            var usados = _a.Trabajos.Where(x => x.Id != t.Id && _st.Trabajos.ContainsKey(x.Id))
                .Select(x => AlmacenProduccion.NumeroDeFolio(x.Folio)).ToHashSet();
            int n = 0;
            for (int vuelta = 0; vuelta < 200; vuelta++)
            {
                var resp = await _cli.ReservarFolioAsync(ct);
                if (!resp.Ok)
                {
                    Anotar(r, resp, "reservar folio para " + t.Folio);
                    return false;
                }
                n = resp.Valor;
                if (usados.Contains(n)) continue;
                // el servidor va atrás de nuestro folio: se avanza su contador para conservarlo (sin quemar demasiados)
                if (n < objetivo && objetivo - n <= 50) continue;
                break;
            }
            t = _a.Buscar(t.Id);
            if (t == null) continue; // llegó un borrado mientras se esperaba
            string viejo = t.Folio;
            _a.Silencioso(() =>
            {
                if (n != objetivo)
                {
                    string? problema = _a.CambiarFolio(t, n);
                    r.Avisos.Add($"{viejo} ({t.Placa}, de {t.Cliente}) chocaba con los folios del servidor: ahora es {t.Folio}." +
                                 (problema != null ? " Ojo: " + problema + "." : ""));
                }
                if (string.IsNullOrEmpty(t.Sucursal)) t.Sucursal = Cfg.ServidorSucursal;
            });
            _st.Trabajos[t.Id] = new RegistroSync { Rev = 0, Sucursal = t.Sucursal };
            if (BuscarOriginalLocal(t) != null && !_st.OriginalesPendientes.Contains(t.Id)) _st.OriginalesPendientes.Add(t.Id);
            GuardarEstado();
        }
    }

    // ---- subir ----

    private async Task SubirAsync(ResultadoSincronizacion r, CancellationToken ct)
    {
        // trabajos
        foreach (var id in _a.Trabajos.Select(t => t.Id).ToList())
        {
            if (_a.Buscar(id) is not { } t || !_st.Trabajos.TryGetValue(id, out var reg)) continue;
            string datos = AlmacenProduccion.DatosDe(t);
            string h = Huella(datos);
            if (reg.Rev > 0 && h == reg.Huella) continue;
            var p = new PeticionTrabajo
            {
                RevBase = reg.Rev, Datos = datos, Folio = t.Folio, Cliente = t.Cliente, Telefono = t.Telefono, Placa = t.Placa,
                Estado = t.Estado.ToString(), Orden = t.Orden, Total = t.Total,
            };
            var resp = await _cli.GuardarTrabajoAsync(id, p, ct);
            if (resp.Ok)
            {
                reg.Rev = Math.Max(reg.Rev, resp.Valor);
                reg.Huella = h; // lo que se mandó: si aquí cambió mientras tanto, sigue pendiente
                reg.Eliminado = false;
                r.Subidos++;
            }
            else if (resp.Estado == EstadoRespuesta.Conflicto)
                ConflictoTrabajo(id, reg, resp.Conflicto!, r);
            else if (!Anotar(r, resp, "subir " + t.Folio))
                return;
        }

        // gastos (altas, cambios y borrados)
        foreach (var g in _a.GastosSinOrden.ToList())
        {
            _st.Gastos.TryGetValue(g.Id, out var reg);
            string datos = DatosGasto(g);
            string h = Huella(datos);
            if (reg != null && reg.Rev > 0 && !reg.Eliminado && h == reg.Huella) continue;
            reg ??= _st.Gastos[g.Id] = new RegistroSync();
            var resp = await _cli.GuardarGastoAsync(g.Id, new PeticionGasto { RevBase = reg.Rev, Datos = datos }, ct);
            if (resp.Ok)
            {
                reg.Rev = Math.Max(reg.Rev, resp.Valor);
                reg.Huella = h;
                reg.Datos = datos;
                reg.Eliminado = false;
                r.Subidos++;
            }
            else if (resp.Estado == EstadoRespuesta.Conflicto)
                ConflictoGasto(g.Id, reg, resp.Conflicto!, r);
            else if (!Anotar(r, resp, $"subir el gasto «{g.Concepto}»"))
                return;
        }
        foreach (var (id, reg) in _st.Gastos.Where(kv => !kv.Value.Eliminado && kv.Value.Rev > 0).ToList())
        {
            if (_a.GastosSinOrden.Any(g => g.Id == id)) continue;
            var resp = await _cli.GuardarGastoAsync(id, new PeticionGasto { RevBase = reg.Rev, Datos = reg.Datos ?? "{}", Eliminado = true }, ct);
            if (resp.Ok)
            {
                reg.Rev = Math.Max(reg.Rev, resp.Valor);
                reg.Eliminado = true;
                reg.Huella = "";
                r.Subidos++;
            }
            else if (resp.Estado == EstadoRespuesta.Conflicto)
                ConflictoGasto(id, reg, resp.Conflicto!, r);
            else if (!Anotar(r, resp, "borrar un gasto en el servidor"))
                return;
        }

        // documentos compartidos
        foreach (var clave in new[] { DocConfiguracion, DocDesgaste })
        {
            for (int intento = 0; intento < 2; intento++)
            {
                _st.Documentos.TryGetValue(clave, out var reg);
                string datos = DatosDocumento(clave);
                string h = Huella(datos);
                if (reg != null && reg.Rev > 0 && h == reg.Huella) break;
                reg ??= _st.Documentos[clave] = new RegistroSync();
                var resp = await _cli.GuardarDocumentoAsync(clave, new PeticionDocumento { RevBase = reg.Rev, Datos = datos }, ct);
                if (resp.Ok)
                {
                    reg.Rev = Math.Max(reg.Rev, resp.Valor);
                    reg.Huella = h;
                    reg.Datos = clave == DocDesgaste ? datos : null;
                    r.Subidos++;
                    break;
                }
                if (resp.Estado == EstadoRespuesta.Conflicto)
                {
                    var c = resp.Conflicto!;
                    _a.Silencioso(() => AplicarDocumento(new CambioDocumento { Clave = clave, Rev = c.Rev, Datos = c.Datos }, r));
                    r.Bajados--; // no cuenta como "recibido": es la respuesta a nuestra subida
                    if (clave == DocConfiguracion) break; // gana el servidor
                    continue; // desgaste: se mezcló; se vuelve a intentar con la revisión nueva
                }
                if (!Anotar(r, resp, $"subir «{clave}»")) return;
                break;
            }
        }

        // originales
        foreach (var id in _st.OriginalesPendientes.ToList())
        {
            if (_a.Buscar(id) is not { } t) { _st.OriginalesPendientes.Remove(id); continue; }
            if (!_st.Trabajos.TryGetValue(id, out var reg) || reg.Rev <= 0) continue; // primero tiene que existir el trabajo
            (byte[] Bytes, string Nombre)? zip;
            try { zip = await Task.Run(() => EmpaquetarOriginal(t), ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                r.Avisos.Add($"No se pudo leer el original de {t.Folio} para subirlo ({ex.Message}); se reintentará.");
                continue;
            }
            if (zip == null) { _st.OriginalesPendientes.Remove(id); continue; }
            if (zip.Value.Bytes.LongLength > ClienteServidor.MaxBytesOriginal)
            {
                _st.OriginalesPendientes.Remove(id);
                r.Avisos.Add($"El original de {t.Folio} pesa más de 15 MB: no se subió. Las otras sucursales no podrán regenerar sus programas.");
                continue;
            }
            var resp = await _cli.SubirOriginalAsync(id, zip.Value.Bytes, zip.Value.Nombre, ct);
            if (resp.Ok)
            {
                if (resp.Valor > reg.Rev) reg.Rev = resp.Valor; // el trabajo sube de revisión; su contenido no cambió
                reg.TieneOriginal = true;
                reg.NombreOriginal = zip.Value.Nombre;
                _st.OriginalesPendientes.Remove(id);
                r.Subidos++;
            }
            else if (resp.Codigo == 413)
            {
                _st.OriginalesPendientes.Remove(id);
                r.Avisos.Add($"El servidor no aceptó el original de {t.Folio} (más de 15 MB).");
            }
            else if (!Anotar(r, resp, "subir el original de " + t.Folio))
                return;
        }
    }

    private void ConflictoTrabajo(Guid id, RegistroSync reg, ConflictoServidor c, ResultadoSincronizacion r)
    {
        var local = _a.Buscar(id);
        string folio = local?.Folio ?? id.ToString();
        _a.Silencioso(() =>
        {
            if (c.Eliminado)
            {
                _a.QuitarTrabajo(id);
                reg.Eliminado = true;
                reg.Huella = "";
            }
            else
            {
                var nuevo = _a.TrabajoDeDatos(c.Datos ?? "", local);
                if (string.IsNullOrEmpty(nuevo.Sucursal)) nuevo.Sucursal = local?.Sucursal ?? "";
                _a.PonerTrabajo(nuevo);
                reg.Huella = Huella(AlmacenProduccion.DatosDe(nuevo));
                folio = nuevo.Folio;
            }
        });
        reg.Rev = c.Rev;
        r.Conflictos.Add(c.Eliminado
            ? $"Otra sucursal eliminó {folio} al mismo tiempo; se descartó tu cambio."
            : $"Otra sucursal cambió {folio} al mismo tiempo; se cargó su versión (tu cambio se descartó).");
    }

    private void ConflictoGasto(Guid id, RegistroSync reg, ConflictoServidor c, ResultadoSincronizacion r)
    {
        _a.Silencioso(() => AplicarGasto(new CambioGasto { Id = id, Rev = c.Rev, Eliminado = c.Eliminado, Datos = c.Datos }, r));
        r.Bajados--;
        r.Conflictos.Add("Otra sucursal cambió un gasto al mismo tiempo; se cargó su versión (tu cambio se descartó).");
        reg.Rev = Math.Max(reg.Rev, c.Rev);
    }

    // ==================== registrar ====================

    internal async Task<Trabajo> RegistrarAsync(Analisis analisis, Cotizacion cotizacion, string cliente, string telefono,
                                                DateTime? fechaPromesa, decimal? precioFinal, string? notas, bool forzar,
                                                CancellationToken ct)
    {
        _a.ValidarRegistro(analisis, cotizacion, cliente, telefono, forzar); // antes de gastar un folio
        await _sem.WaitAsync(ct);
        try
        {
            int numero = 0;
            for (int i = 0; i < 20; i++)
            {
                var resp = await _cli.ReservarFolioAsync(ct);
                if (!resp.Ok)
                    throw new ServidorNoDisponibleException(resp.Estado == EstadoRespuesta.SinConexion
                        ? "Sin conexión con el servidor: no se puede asignar folio. Reintenta cuando haya red.\n(" + resp.Mensaje + ")"
                        : "El servidor no asignó folio: " + resp.Mensaje);
                numero = resp.Valor;
                // por si aquí hay un trabajo con ese folio que el servidor aún no conoce
                if (_a.Trabajos.All(t => AlmacenProduccion.NumeroDeFolio(t.Folio) != numero)) break;
            }
            var nuevo = _a.RegistrarConFolio(numero, analisis, cotizacion, cliente, telefono, fechaPromesa, precioFinal, notas,
                                             Cfg.ServidorSucursal);
            _st.Trabajos[nuevo.Id] = new RegistroSync { Rev = 0, Sucursal = nuevo.Sucursal };
            if (BuscarOriginalLocal(nuevo) != null) _st.OriginalesPendientes.Add(nuevo.Id);
            GuardarEstado();
            return nuevo;
        }
        finally { _sem.Release(); }
    }

    // ==================== archivos del trabajo en esta computadora ====================

    internal async Task<ResultadoArchivos> AsegurarArchivosLocalesAsync(Guid id, CamPreset? preset, CancellationToken ct)
    {
        var t = _a.Obtener(id);
        var faltan = t.Archivos.Where(f => !File.Exists(t.RutaDe(f))).ToList();
        string? original = BuscarOriginalLocal(t);
        if (faltan.Count == 0 && original != null) return ResultadoArchivos.Listos();

        bool bajado = false;
        if (original == null)
        {
            var resp = await _cli.BajarOriginalAsync(id, ct);
            t = _a.Buscar(id) ?? t;
            if (!resp.Ok)
            {
                if (faltan.Count == 0 && resp.Estado == EstadoRespuesta.NoEncontrado)
                    return ResultadoArchivos.Listos(); // los programas sí están; el original nunca se subió
                string msg = resp.Estado switch
                {
                    EstadoRespuesta.NoEncontrado =>
                        $"{t.Folio} no tiene su original (ZIP) en el servidor: la sucursal que lo registró" +
                        (string.IsNullOrEmpty(t.Sucursal) ? "" : $" ({t.Sucursal})") +
                        " tiene que sincronizar primero, o mándale el ZIP y vuelve a registrarlo aquí.",
                    EstadoRespuesta.SinConexion => $"Sin conexión con el servidor: no se pudo bajar el original de {t.Folio}. Reintenta cuando haya red.",
                    _ => $"No se pudo bajar el original de {t.Folio}: {resp.Mensaje}",
                };
                return ResultadoArchivos.Falla(msg, faltan.Select(f => f.Nombre).ToList());
            }
            _st.Trabajos.TryGetValue(id, out var reg);
            string nombre = NombreArchivoSeguro(resp.Valor!.Nombre ?? reg?.NombreOriginal ?? $"{t.Folio}.zip");
            if (!nombre.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) nombre += ".zip";
            string dir = Path.Combine(t.Carpeta, "original");
            Directory.CreateDirectory(dir);
            original = Path.Combine(dir, nombre);
            await File.WriteAllBytesAsync(original, resp.Valor.Bytes, ct);
            bajado = true;
            if (faltan.Count == 0) return new ResultadoArchivos { Listo = true, OriginalBajado = true, Mensaje = $"Se bajó el original de {t.Folio}." };
        }

        // regenerar los .nc con la misma configuración (la compartida) y el mismo preset
        var cfg = Cfg.Clone();
        int caras = t.Caras;
        string fuente = original;
        Analisis a;
        try { a = await Task.Run(() => AnalizadorFabricacion.Analizar(fuente, cfg, preset, caras), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ResultadoArchivos.Falla($"No se pudieron regenerar los programas de {t.Folio}: {ex.Message}", faltan.Select(f => f.Nombre).ToList());
        }
        t = _a.Buscar(id) ?? t;
        if (!a.Legible)
            return ResultadoArchivos.Falla($"No se pudo leer el original de {t.Folio}: " + string.Join(" ", a.Errores.Select(e => e.Mensaje)),
                                           faltan.Select(f => f.Nombre).ToList());

        bool varias = a.CarasGeneradas.Count > 1;
        var generados = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cara in a.CarasGeneradas)
        {
            string rel = varias ? Path.Combine("cnc", cara.NombreCara) : "cnc";
            foreach (var f in cara.Archivos) generados[Path.Combine(rel, f.Nombre)] = f.Contenido;
            if (cara.Reporte.Length > 0)
            {
                Directory.CreateDirectory(Path.Combine(t.Carpeta, rel));
                string reporte = Path.Combine(t.Carpeta, rel, cara.NombreReporte);
                if (!File.Exists(reporte)) await File.WriteAllTextAsync(reporte, cara.Reporte, ct);
            }
        }
        var regenerados = new List<string>();
        var sinIgual = new List<string>();
        foreach (var f in t.Archivos.Where(f => !File.Exists(t.RutaDe(f))))
        {
            if (generados.TryGetValue(f.RutaRelativa, out var contenido))
            {
                string ruta = t.RutaDe(f);
                Directory.CreateDirectory(Path.GetDirectoryName(ruta)!);
                await File.WriteAllTextAsync(ruta, contenido, ct);
                regenerados.Add(f.Nombre);
            }
            else sinIgual.Add(f.Nombre);
        }
        if (sinIgual.Count > 0)
            return new ResultadoArchivos
            {
                Listo = false, OriginalBajado = bajado, Regenerados = regenerados, Faltantes = sinIgual,
                Mensaje = $"Se regeneraron los programas de {t.Folio}, pero no salieron con los mismos nombres: falta(n) " +
                          string.Join(", ", sinIgual) + ". Quizá cambió la configuración o el preset desde que se registró; " +
                          "revisa la carpeta del trabajo («Abrir carpeta») antes de fabricar.",
            };
        return new ResultadoArchivos
        {
            Listo = true, OriginalBajado = bajado, Regenerados = regenerados,
            Mensaje = regenerados.Count > 0 ? $"{t.Folio}: se regeneraron {regenerados.Count} programa(s) en esta computadora." : "",
        };
    }

    /// <summary>El ZIP o carpeta original del trabajo en esta computadora (null si no hay).</summary>
    internal static string? BuscarOriginalLocal(Trabajo t)
    {
        if (string.IsNullOrEmpty(t.Carpeta)) return null;
        string dir = Path.Combine(t.Carpeta, "original");
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, "*.zip").FirstOrDefault()
               ?? Directory.EnumerateDirectories(dir).FirstOrDefault()
               ?? (Directory.EnumerateFiles(dir).Any() ? dir : null);
    }

    /// <summary>El original como ZIP: si ya era ZIP, tal cual; si era carpeta, comprimida. Null si no hay.</summary>
    internal static (byte[] Bytes, string Nombre)? EmpaquetarOriginal(Trabajo t)
    {
        string? o = BuscarOriginalLocal(t);
        if (o == null) return null;
        if (File.Exists(o)) return (File.ReadAllBytes(o), Path.GetFileName(o));
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var f in Directory.EnumerateFiles(o, "*", SearchOption.AllDirectories))
                zip.CreateEntryFromFile(f, Path.GetRelativePath(o, f).Replace('\\', '/'), CompressionLevel.Optimal);
        string nombre = Path.GetFileName(o.TrimEnd('\\', '/'));
        if (string.Equals(nombre, "original", StringComparison.OrdinalIgnoreCase)) nombre = t.Placa;
        return (ms.ToArray(), NombreArchivoSeguro(nombre) + ".zip");
    }

    private static string NombreArchivoSeguro(string nombre)
    {
        var inval = Path.GetInvalidFileNameChars();
        string n = new string(Path.GetFileName(nombre.Replace('/', '\\')).Select(c => inval.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return n.Length == 0 ? "original" : n;
    }

    // ==================== pendientes ====================

    /// <summary>Cuántos cambios de aquí faltan por subir (trabajos, gastos, borrados, documentos y originales).</summary>
    public int ContarPendientes() => Pendientes().Count;

    /// <summary>Descripción de lo que falta por subir.</summary>
    public List<string> Pendientes()
    {
        var p = new List<string>();
        foreach (var t in _a.Trabajos)
            if (!_st.Trabajos.TryGetValue(t.Id, out var reg) || reg.Rev <= 0 || Huella(AlmacenProduccion.DatosDe(t)) != reg.Huella)
                p.Add("trabajo " + t.Folio);
        foreach (var g in _a.GastosSinOrden)
            if (!_st.Gastos.TryGetValue(g.Id, out var reg) || reg.Rev <= 0 || reg.Eliminado || Huella(DatosGasto(g)) != reg.Huella)
                p.Add("gasto " + g.Concepto);
        foreach (var (id, reg) in _st.Gastos)
            if (!reg.Eliminado && reg.Rev > 0 && _a.GastosSinOrden.All(g => g.Id != id))
                p.Add("borrado de un gasto");
        foreach (var clave in new[] { DocConfiguracion, DocDesgaste })
            if (!_st.Documentos.TryGetValue(clave, out var reg) || reg.Rev <= 0 || Huella(DatosDocumento(clave)) != reg.Huella)
                p.Add(clave);
        foreach (var id in _st.OriginalesPendientes)
            if (_a.Buscar(id) is { } t) p.Add("original de " + t.Folio);
        return p;
    }

    /// <summary>La sucursal que registró el trabajo, según el servidor o el propio trabajo.</summary>
    public string SucursalDe(Trabajo t) =>
        !string.IsNullOrEmpty(t.Sucursal) ? t.Sucursal : _st.Trabajos.TryGetValue(t.Id, out var reg) ? reg.Sucursal ?? "" : "";

    // ==================== datos y huellas ====================

    internal static string DatosGasto(Gasto g) => JsonSerializer.Serialize(g, ConfiguracionProduccion.JsonCompacto);

    internal static string DatosDesgaste(DesgasteBrocas d) => JsonSerializer.Serialize(d, ConfiguracionProduccion.JsonCompacto);

    private string DatosDocumento(string clave) =>
        clave == DocConfiguracion ? Cfg.NegocioJson() : DatosDesgaste(_a.LeerDesgaste());

    internal static string Huella(string datos) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(datos)));

    // ==================== estado ====================

    private EstadoSync CargarEstado()
    {
        string servidor = _cli.Url;
        try
        {
            if (File.Exists(RutaEstado) &&
                JsonSerializer.Deserialize<EstadoSync>(File.ReadAllText(RutaEstado), ConfiguracionProduccion.Json) is { } st &&
                string.Equals(st.Servidor, servidor, StringComparison.Ordinal))
            {
                st.Trabajos ??= new();
                st.Gastos ??= new();
                st.Documentos ??= new();
                st.OriginalesPendientes ??= new();
                return st;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // estado dañado: se empieza de cero (lo local no se pierde; se vuelve a cotejar con el servidor)
        }
        return new EstadoSync { Servidor = servidor }; // otro servidor (o primera vez): de cero, sin mezclar
    }

    private void GuardarEstado()
    {
        _st.PendientesDescripcion = Pendientes();
        try { ArchivoAtomico.Escribir(RutaEstado, JsonSerializer.Serialize(_st, ConfiguracionProduccion.Json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* se reintenta en la siguiente */ }
    }
}

/// <summary>Contenido de sincronizacion.json.</summary>
internal sealed class EstadoSync
{
    /// <summary>Dirección normalizada del servidor al que pertenece este estado.</summary>
    public string Servidor { get; set; } = "";
    public long RevVisto { get; set; }
    public DateTime? UltimaSincronizacion { get; set; }
    public Dictionary<Guid, RegistroSync> Trabajos { get; set; } = new();
    public Dictionary<Guid, RegistroSync> Gastos { get; set; } = new();
    public Dictionary<string, RegistroSync> Documentos { get; set; } = new();
    public List<Guid> OriginalesPendientes { get; set; } = new();

    /// <summary>Solo informativo: lo que faltaba por subir al guardar.</summary>
    public List<string> PendientesDescripcion { get; set; } = new();
}

/// <summary>Lo que se sabe de un registro en el servidor.</summary>
internal sealed class RegistroSync
{
    /// <summary>Revisión conocida (0 = el servidor aún no lo tiene).</summary>
    public long Rev { get; set; }

    /// <summary>Huella (SHA-256) del JSON ya sincronizado.</summary>
    public string Huella { get; set; } = "";

    public bool Eliminado { get; set; }
    public string? Sucursal { get; set; }
    public bool TieneOriginal { get; set; }
    public string? NombreOriginal { get; set; }

    /// <summary>El JSON sincronizado (gastos, para poder borrarlos; desgaste, para mezclar).</summary>
    public string? Datos { get; set; }
}
