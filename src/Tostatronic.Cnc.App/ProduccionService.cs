using System.IO;
using System.Windows.Threading;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>
/// Producción durante toda la sesión, esté abierta o no su ventana: guarda la configuración y el almacén
/// de trabajos, y escucha a la máquina para marcar como hechos los programas de los trabajos y cargar el
/// siguiente. Todo se usa desde el hilo de la interfaz (el almacén no es seguro entre hilos).
/// En modo servidor sincroniza al arrancar, cada 45 s, al activar la ventana de Producción y poco después de
/// cada cambio; la red se espera sin bloquear la interfaz y sin red no pasa nada grave (queda pendiente).
/// </summary>
public sealed class ProduccionService
{
    private static readonly TimeSpan Periodo = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Agrupar = TimeSpan.FromSeconds(2);

    private readonly MainViewModel _main;
    private readonly IAlmacenSecretos _secretos = new SecretosDpapi();
    private readonly DispatcherTimer _periodico;
    private readonly DispatcherTimer _pronto;
    private AlmacenProduccion? _almacen;
    private ClienteServidor? _cliente;
    private Task<ResultadoSincronizacion?>? _tareaSync;
    private bool _otraVez;
    private string? _ultimoError;

    public ProduccionService(MainViewModel main)
    {
        _main = main;
        _periodico = new DispatcherTimer { Interval = Periodo };
        _periodico.Tick += (_, _) => _ = SincronizarAsync();
        _pronto = new DispatcherTimer { Interval = Agrupar };
        _pronto.Tick += (_, _) =>
        {
            _pronto.Stop();
            _ = SincronizarAsync();
        };
        Config = ConfiguracionProduccion.Load();
        AbrirAlmacen();
        _main.JobFinished += OnJobFinished;
    }

    /// <summary>Configuración vigente (la que se guardó por última vez).</summary>
    public ConfiguracionProduccion Config { get; private set; }

    /// <summary>Por qué no se pudo abrir la carpeta de datos (null si se abrió bien).</summary>
    public string? ErrorAlmacen { get; private set; }

    /// <summary>El almacén; lanza InvalidOperationException con un mensaje claro si no se pudo abrir.</summary>
    public AlmacenProduccion Almacen =>
        _almacen ?? throw new InvalidOperationException(ErrorAlmacen ?? "No se pudo abrir la carpeta de datos de producción.");

    public bool HayAlmacen => _almacen != null;

    /// <summary>¿Los datos se sincronizan con un servidor?</summary>
    public bool EsRemoto => _almacen?.EsRemoto == true;

    /// <summary>Trabajos en la cola (0 si no hay almacén).</summary>
    public int TrabajosEnCola
    {
        get
        {
            try { return _almacen?.Cola().Count ?? 0; }
            catch (Exception) { return 0; }
        }
    }

    /// <summary>Algo cambió en los trabajos o la configuración: la ventana de Producción y el botón se refrescan.</summary>
    public event Action? Cambio;

    /// <summary>Un trabajo acaba de quedar manufacturado: la interfaz ofrece avisar al cliente.</summary>
    public event Action<Trabajo>? TrabajoManufacturado;

    /// <summary>Mensaje informativo del servicio (también va a la ventana principal).</summary>
    public event Action<string>? Mensaje;

    /// <summary>Cambió el estado de la sincronización (indicador «☁ …»).</summary>
    public event Action? EstadoSincronizacion;

    /// <summary>El último trabajo que quedó manufacturado en esta sesión y aún no se ha avisado (para el banner).</summary>
    public Guid? PendienteDeAvisar { get; set; }

    public void NotificarCambio() => Cambio?.Invoke();

    /// <summary>Aviso visible en la ventana principal (consola + franja de aviso) y en la de Producción.</summary>
    public void Avisar(string msg)
    {
        _main.Notify(msg);
        Mensaje?.Invoke(msg);
    }

    /// <summary>Avisa que un trabajo quedó manufacturado (por la máquina o a mano).</summary>
    public void AnunciarManufacturado(Trabajo t)
    {
        PendienteDeAvisar = t.Id;
        TrabajoManufacturado?.Invoke(t);
    }

    private void AbrirAlmacen()
    {
        _almacen = null;
        var clienteViejo = _cliente;
        _cliente = null;
        try
        {
            if (Config.ModoDatos == ModoDatos.Remoto)
            {
                _cliente = ClienteServidor.Crear(Config, _secretos);
                _almacen = new AlmacenProduccion(Config, _cliente);
                _almacen.Remoto!.ConfiguracionRecibida += OnConfiguracionRecibida;
            }
            else
                _almacen = new AlmacenProduccion(Config);
            _almacen.Guardado += SincronizarPronto;
            ErrorAlmacen = null;
            foreach (var aviso in _almacen.AvisosCarga)
                _main.Notify("Producción: " + aviso);
        }
        catch (Exception ex)
        {
            _almacen = null;
            ErrorAlmacen = $"No se pudo abrir la carpeta de datos de producción ({Config.CarpetaDatos}): {ex.Message}";
            _main.Notify("⚠ " + ErrorAlmacen);
        }
        clienteViejo?.Dispose();
        UltimaSync = null;
        _ultimoError = null;
        AvisosSync.Clear();
        if (EsRemoto)
        {
            _periodico.Start();
            SincronizarPronto();
        }
        else
        {
            _periodico.Stop();
            _pronto.Stop();
        }
        EstadoSincronizacion?.Invoke();
    }

    /// <summary>
    /// Guarda la configuración (y, si viene, el secreto del servidor) y vuelve a abrir el almacén con ella. En
    /// modo servidor hace enseguida una sincronización y regresa su resultado. Lanza si no se pudo guardar.
    /// </summary>
    public async Task<ResultadoSincronizacion?> GuardarConfiguracionAsync(ConfiguracionProduccion nueva, string? secretoNuevo)
    {
        if (!string.IsNullOrEmpty(secretoNuevo))
            _secretos.Guardar(SecretosServidor.Nombre(nueva.ServidorAutenticacion), secretoNuevo);
        await EsperarSincronizacionAsync(); // que no escriba el almacén viejo después de abrir el nuevo
        nueva.Save();
        Config = nueva.Clone();
        AbrirAlmacen();
        NotificarCambio();
        return EsRemoto ? await SincronizarAsync() : null;
    }

    /// <summary>¿Hay contraseña o llave guardada para ese tipo de acceso?</summary>
    public bool TieneSecreto(AutenticacionServidor auth) => !string.IsNullOrEmpty(_secretos.Leer(SecretosServidor.Nombre(auth)));

    /// <summary>Prueba una configuración (aún sin guardar) con el secreto escrito o, si va vacío, el guardado.</summary>
    public async Task<string> ProbarConexionAsync(ConfiguracionProduccion cfg, string? secretoEscrito)
    {
        string? secreto = !string.IsNullOrEmpty(secretoEscrito) ? secretoEscrito : _secretos.Leer(SecretosServidor.Nombre(cfg.ServidorAutenticacion));
        using var c = new ClienteServidor(cfg.ServidorUrl, cfg.ServidorSucursal, cfg.ServidorAutenticacion, cfg.ServidorUsuario, secreto);
        try { return await c.ProbarConexionAsync(); }
        catch (Exception ex) { return "No se pudo conectar: " + ex.Message; }
    }

    // ==================== sincronización ====================

    /// <summary>El resultado de la última sincronización de este almacén (null si aún no hay).</summary>
    public ResultadoSincronizacion? UltimaSync { get; private set; }

    /// <summary>Avisos de conflicto de esta sesión que el usuario aún no cerró.</summary>
    public List<string> AvisosSync { get; } = new();

    public bool Sincronizando => _tareaSync is { IsCompleted: false };

    /// <summary>Cambios de aquí que faltan por subir (0 en modo local).</summary>
    public int PendientesSync
    {
        get
        {
            try { return _almacen?.Remoto?.ContarPendientes() ?? 0; }
            catch (Exception) { return 0; }
        }
    }

    /// <summary>«Local», «☁ Sincronizado 14:32», «☁ Sin conexión · 3 cambios por subir»…</summary>
    public string TextoSync
    {
        get
        {
            if (!EsRemoto) return "Local";
            int pend = PendientesSync;
            string porSubir = pend > 0 ? $" · {pend} cambio(s) por subir" : "";
            var u = UltimaSync;
            if (u == null) return Sincronizando ? "☁ Sincronizando…" : "☁ Sin sincronizar aún" + porSubir;
            if (u.Conectado && u.Error == null) return $"☁ Sincronizado {u.Hora:HH:mm}" + porSubir;
            if (!u.Conectado && (u.Error ?? "").StartsWith("Sin conexión", StringComparison.Ordinal)) return "☁ Sin conexión" + porSubir;
            return "☁ " + (u.Error ?? "Error") + porSubir;
        }
    }

    /// <summary>Sincroniza dentro de un momento (agrupa varios cambios seguidos).</summary>
    public void SincronizarPronto()
    {
        if (!EsRemoto) return;
        _pronto.Stop();
        _pronto.Start();
    }

    /// <summary>Sincroniza si la última fue hace más de <paramref name="intervalo"/> (al activar la ventana).</summary>
    public void SincronizarSiHaceRato(TimeSpan intervalo)
    {
        if (EsRemoto && (UltimaSync == null || DateTime.Now - UltimaSync.Hora > intervalo)) _ = SincronizarAsync();
    }

    /// <summary>Sincroniza ya (si hay una en curso, se repite al terminar). Nunca lanza.</summary>
    public Task<ResultadoSincronizacion?> SincronizarAsync()
    {
        if (!EsRemoto) return Task.FromResult<ResultadoSincronizacion?>(null);
        if (_tareaSync is { IsCompleted: false } enCurso)
        {
            _otraVez = true;
            return enCurso;
        }
        _tareaSync = SincronizarInternoAsync();
        return _tareaSync;
    }

    private async Task EsperarSincronizacionAsync()
    {
        _otraVez = false;
        _pronto.Stop();
        if (_tareaSync is { IsCompleted: false } t)
            try { await t; } catch (Exception) { }
    }

    private async Task<ResultadoSincronizacion?> SincronizarInternoAsync()
    {
        var alm = _almacen;
        if (alm == null || !alm.EsRemoto) return null;
        EstadoSincronizacion?.Invoke();
        ResultadoSincronizacion r;
        try { r = await alm.SincronizarAsync(); }
        catch (Exception ex) { r = new ResultadoSincronizacion { Error = "No se pudo sincronizar: " + ex.Message }; }
        if (!ReferenceEquals(alm, _almacen)) return r; // se cambió la configuración mientras tanto

        UltimaSync = r;
        foreach (var c in r.Conflictos)
        {
            AvisosSync.Add($"{r.Hora:HH:mm} {c}");
            Avisar("☁ " + c);
        }
        foreach (var a in r.Avisos) Avisar("☁ " + a);
        if (r.Error != _ultimoError)
        {
            if (r.Error != null) _main.Notify("☁ Producción: " + r.Error);
            else if (_ultimoError != null) _main.Notify("☁ Producción: de nuevo conectado con el servidor.");
            _ultimoError = r.Error;
        }
        if (r.Bajados > 0 || r.Conflictos.Count > 0 || r.Avisos.Count > 0) NotificarCambio();
        EstadoSincronizacion?.Invoke();
        if (_otraVez)
        {
            _otraVez = false;
            SincronizarPronto();
        }
        return r;
    }

    private void OnConfiguracionRecibida()
    {
        try
        {
            Config.Save(); // el almacén ya la aplicó (es el mismo objeto); se conservan los campos locales
            Avisar("☁ Llegó la configuración compartida (costos, tarifas…) de otra sucursal y ya se aplicó.");
        }
        catch (Exception ex)
        {
            Avisar("⚠ Llegó configuración nueva del servidor pero no se pudo guardar en produccion.json: " + ex.Message);
        }
    }

    // ---- la máquina terminó un programa ----

    private void OnJobFinished(string? ruta, bool simulacion)
    {
        if (string.IsNullOrWhiteSpace(ruta) || _almacen == null) return;
        try
        {
            if (simulacion)
            {
                if (_almacen.BuscarPorRuta(ruta) is { } r)
                    Avisar($"{r.Trabajo.Folio}: terminó en simulación: no se marcó como hecho ({r.Archivo.Nombre}).");
                return;
            }

            if (_almacen.MarcarArchivoHechoPorRuta(ruta) is not { } m) return;
            var t = m.Trabajo;
            if (m.PasoAManufacturado)
            {
                Avisar($"{t.Folio} manufacturado. Avisa a {t.Cliente}.");
                AnunciarManufacturado(t);
            }
            else if (t.EnCola && t.SiguientePendiente() is { } sig)
            {
                string siguiente = t.RutaDe(sig);
                if (File.Exists(siguiente))
                {
                    _main.LoadProgramFromPath(siguiente);
                    Avisar($"{t.Folio}: listo {m.Archivo.Nombre}. Siguiente: {sig.Nombre} con {sig.Herramienta}. " +
                           "Ya está cargado: cambia la herramienta y pulsa «INICIO».");
                }
                else
                    Avisar($"{t.Folio}: listo {m.Archivo.Nombre}. Siguiente: {sig.Nombre} con {sig.Herramienta}, " +
                           $"pero no se encontró el archivo ({siguiente}).");
            }
            else
                Avisar($"{t.Folio}: listo {m.Archivo.Nombre}.");
            _ = SincronizarAsync(); // que la otra sucursal lo vea ya
        }
        catch (Exception ex)
        {
            Avisar("⚠ Producción: no se pudo registrar el programa terminado: " + ex.Message);
        }
        NotificarCambio();
    }
}
