using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tostatronic.Cnc.Cam.Jobs;

namespace Tostatronic.Cnc.Produccion;

/// <summary>
/// Los trabajos y gastos del taller, guardados como JSON en <see cref="ConfiguracionProduccion.CarpetaDatos"/>
/// (trabajos.json, gastos.json y una carpeta por trabajo). Cada cambio se guarda en el momento, con escritura
/// atómica. Si un JSON está dañado se aparta como ".corrupto" (sin borrarlo) y se empieza vacío; el aviso
/// queda en <see cref="AvisosCarga"/>. No es seguro usarlo desde varios hilos a la vez.
/// <para>
/// Con <see cref="ModoDatos.Remoto"/> esta carpeta es la copia de trabajo (y la caché sin conexión) y
/// <see cref="Remoto"/> la sincroniza con el servidor. Los métodos async (<see cref="SincronizarAsync"/>,
/// <see cref="RegistrarAsync"/>, <see cref="AsegurarArchivosLocalesAsync"/>) hacen la red sin bloquear y tocan
/// el almacén solo en el contexto del llamador: desde el hilo de la interfaz se pueden esperar con await sin
/// carreras (todas las lecturas/escrituras del almacén siguen ocurriendo en ese hilo).
/// </para>
/// </summary>
public sealed class AlmacenProduccion
{
    public const string ArchivoTrabajos = "trabajos.json";
    public const string ArchivoGastos = "gastos.json";

    private static readonly Regex FolioRegex = new(@"^T-(\d+)", RegexOptions.Compiled);

    private readonly ConfiguracionProduccion _cfg;
    private DatosTrabajos _datos = new();
    private List<Gasto> _gastos = new();

    /// <summary>Abre (o crea) el almacén en la carpeta de datos de la configuración (modo local).</summary>
    public AlmacenProduccion(ConfiguracionProduccion cfg) : this(cfg, null) { }

    /// <summary>
    /// Abre (o crea) el almacén. Si la configuración está en modo servidor se sincroniza con
    /// <paramref name="servidor"/> (null = uno creado con la configuración, sin secreto: fallará el acceso con
    /// un mensaje claro). En modo local <paramref name="servidor"/> se ignora y no se hace ninguna petición.
    /// </summary>
    public AlmacenProduccion(ConfiguracionProduccion cfg, ClienteServidor? servidor)
    {
        _cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
        Carpeta = string.IsNullOrWhiteSpace(cfg.CarpetaDatos) ? ConfiguracionProduccion.CarpetaDatosDefault : cfg.CarpetaDatos;
        Directory.CreateDirectory(Carpeta);
        Cargar();
        if (cfg.ModoDatos == ModoDatos.Remoto)
            Remoto = new SincronizadorRemoto(this, servidor ?? ClienteServidor.Crear(cfg, null));
    }

    /// <summary>La sincronización con el servidor; null en modo local.</summary>
    public SincronizadorRemoto? Remoto { get; }

    public bool EsRemoto => Remoto != null;

    /// <summary>
    /// Se guardó un cambio hecho en esta computadora (no los que llegan del servidor): la aplicación lo usa
    /// para sincronizar al poco rato.
    /// </summary>
    public event Action? Guardado;

    public string Carpeta { get; }
    public ConfiguracionProduccion Configuracion => _cfg;

    /// <summary>Problemas al abrir (p. ej. un JSON dañado que se apartó). Vacío si todo bien.</summary>
    public List<string> AvisosCarga { get; } = new();

    /// <summary>Todos los trabajos, en orden de registro.</summary>
    public IReadOnlyList<Trabajo> Trabajos => _datos.Trabajos;

    /// <summary>Folio que recibirá el próximo trabajo.</summary>
    public string SiguienteFolio => FormatoFolio(_datos.SiguienteFolio);

    // ==================== registro ====================

    /// <summary>
    /// Registra un trabajo: crea la carpeta "T-0001 - placa", copia el original a original\, escribe los .nc y el
    /// reporte en cnc\ (en dos caras, cnc\inferior y cnc\superior) y lo forma al final de la cola. Una placa
    /// NoFabricable solo se registra con <paramref name="forzar"/> = true (y queda anotado).
    /// </summary>
    /// <param name="precioFinal">Precio por pieza que se cobrará; null = el sugerido de la cotización.</param>
    public Trabajo Registrar(Analisis analisis, Cotizacion cotizacion, string cliente, string telefono,
                             DateTime? fechaPromesa = null, decimal? precioFinal = null, string? notas = null, bool forzar = false)
    {
        if (Remoto != null)
            throw new InvalidOperationException("En modo servidor el folio lo asigna el servidor: usa RegistrarAsync.");
        ValidarRegistro(analisis, cotizacion, cliente, telefono, forzar);
        return RegistrarConFolio(_datos.SiguienteFolio, analisis, cotizacion, cliente, telefono, fechaPromesa, precioFinal, notas, "");
    }

    /// <summary>
    /// Igual que <see cref="Registrar"/>; en modo servidor primero reserva el folio en el servidor (sin conexión
    /// lanza <see cref="ServidorNoDisponibleException"/> y no crea nada). Después hay que sincronizar para subirlo.
    /// </summary>
    public async Task<Trabajo> RegistrarAsync(Analisis analisis, Cotizacion cotizacion, string cliente, string telefono,
                                              DateTime? fechaPromesa = null, decimal? precioFinal = null, string? notas = null,
                                              bool forzar = false, CancellationToken ct = default)
    {
        if (Remoto == null) return Registrar(analisis, cotizacion, cliente, telefono, fechaPromesa, precioFinal, notas, forzar);
        return await Remoto.RegistrarAsync(analisis, cotizacion, cliente, telefono, fechaPromesa, precioFinal, notas, forzar, ct);
    }

    /// <summary>Sincroniza con el servidor (en modo local no hace nada y lo dice en el resultado).</summary>
    public Task<ResultadoSincronizacion> SincronizarAsync(CancellationToken ct = default) =>
        Remoto?.SincronizarAsync(ct) ?? Task.FromResult(ResultadoSincronizacion.ModoLocal());

    /// <summary>
    /// Se asegura de que en esta computadora estén los programas del trabajo (y su original). En modo servidor,
    /// si faltan, baja el original y regenera los .nc con los mismos nombres. En modo local solo revisa.
    /// </summary>
    /// <param name="preset">El preset con el que se analizó al registrar (null = el de siempre).</param>
    public Task<ResultadoArchivos> AsegurarArchivosLocalesAsync(Guid id, CamPreset? preset = null, CancellationToken ct = default)
    {
        if (Remoto != null) return Remoto.AsegurarArchivosLocalesAsync(id, preset, ct);
        var t = Obtener(id);
        var faltan = t.Archivos.Where(f => !File.Exists(t.RutaDe(f))).Select(f => f.Nombre).ToList();
        return Task.FromResult(faltan.Count == 0
            ? ResultadoArchivos.Listos()
            : ResultadoArchivos.Falla($"Faltan programas de {t.Folio} en {t.Carpeta}: {string.Join(", ", faltan)}.", faltan));
    }

    /// <summary>Revisa los datos antes de registrar (lanza con un mensaje claro si algo falta).</summary>
    internal string ValidarRegistro(Analisis analisis, Cotizacion cotizacion, string cliente, string telefono, bool forzar)
    {
        ArgumentNullException.ThrowIfNull(analisis);
        ArgumentNullException.ThrowIfNull(cotizacion);
        if (string.IsNullOrWhiteSpace(cliente))
            throw new ArgumentException("Falta el nombre del cliente.", nameof(cliente));
        string tel = Telefono.Normalizar(telefono, _cfg.PrefijoPais);
        if (!analisis.Legible)
            throw new InvalidOperationException("No se puede registrar una placa que no se pudo leer: " +
                                                string.Join(" ", analisis.Errores.Select(e => e.Mensaje)));
        if (analisis.Veredicto == Veredicto.NoFabricable && !forzar)
            throw new InvalidOperationException("La placa NO es fabricable: " +
                                                string.Join(" ", analisis.Errores.Select(e => e.Codigo)) +
                                                ". Corrígela o regístrala forzando.");
        return tel;
    }

    /// <summary>Registra con el número de folio dado (ya validado con <see cref="ValidarRegistro"/>).</summary>
    internal Trabajo RegistrarConFolio(int numero, Analisis analisis, Cotizacion cotizacion, string cliente, string telefono,
                                       DateTime? fechaPromesa, decimal? precioFinal, string? notas, string sucursal)
    {
        string tel = Telefono.Normalizar(telefono, _cfg.PrefijoPais);
        string folio = FormatoFolio(numero);
        string carpeta = Path.Combine(Carpeta, $"{folio} - {NombreSeguro(analisis.Placa)}");
        if (Directory.Exists(carpeta)) carpeta += " (" + Guid.NewGuid().ToString("N")[..6] + ")";
        Directory.CreateDirectory(carpeta);

        CopiarOriginal(analisis.Origen, Path.Combine(carpeta, "original"));

        var archivos = new List<ArchivoTrabajo>();
        bool varias = analisis.CarasGeneradas.Count > 1;
        foreach (var cara in analisis.CarasGeneradas)
        {
            string rel = varias ? Path.Combine("cnc", cara.NombreCara) : "cnc";
            Directory.CreateDirectory(Path.Combine(carpeta, rel));
            foreach (var f in cara.Archivos)
            {
                string rutaRel = Path.Combine(rel, f.Nombre);
                File.WriteAllText(Path.Combine(carpeta, rutaRel), f.Contenido);
                archivos.Add(new ArchivoTrabajo
                {
                    Nombre = f.Nombre,
                    RutaRelativa = rutaRel,
                    Herramienta = varias ? $"{f.Herramienta} (cara {cara.NombreCara})" : f.Herramienta,
                    Opcional = f.Opcional,
                });
            }
            if (cara.Reporte.Length > 0)
                File.WriteAllText(Path.Combine(carpeta, rel, cara.NombreReporte), cara.Reporte);
        }

        var notasTrabajo = new List<string>();
        if (!string.IsNullOrWhiteSpace(notas)) notasTrabajo.Add(notas.Trim());
        if (analisis.Veredicto == Veredicto.NoFabricable)
            notasTrabajo.Add("Registrado a pesar de NO ser fabricable (" + string.Join(", ", analisis.Errores.Select(e => e.Codigo)) + ").");
        if (varias)
            notasTrabajo.Add("Dos caras: los .nc de cnc\\ son de referencia; los programas reales los genera el asistente de dos caras.");

        var t = new Trabajo
        {
            Folio = folio,
            Cliente = cliente.Trim(),
            Telefono = tel,
            Placa = analisis.Placa,
            Cad = analisis.Cad,
            AnchoMm = analisis.AnchoMm,
            AltoMm = analisis.AltoMm,
            Caras = cotizacion.Caras,
            Cantidad = cotizacion.Cantidad,
            Barrenos = analisis.TotalBarrenos,
            MinutosEstimados = analisis.MinutosEstimados,
            FechaRegistro = DateTime.Now,
            FechaPromesa = fechaPromesa,
            Orden = Cola().Select(x => x.Orden).DefaultIfEmpty(-1).Max() + 1,
            Estado = EstadoTrabajo.Agendado,
            Veredicto = analisis.Veredicto,
            Hallazgos = analisis.Hallazgos.ToList(),
            Cotizacion = cotizacion,
            PrecioFinal = precioFinal ?? cotizacion.PrecioSugerido,
            Baquelita = cotizacion.Baquelita,
            Notas = string.Join(Environment.NewLine, notasTrabajo),
            Carpeta = carpeta,
            Sucursal = sucursal ?? "",
            Archivos = archivos,
        };
        _datos.SiguienteFolio = Math.Max(_datos.SiguienteFolio, numero + 1);
        _datos.Trabajos.Add(t);
        GuardarTrabajos();
        return t;
    }

    // ==================== consultas ====================

    public Trabajo? Buscar(Guid id) => _datos.Trabajos.FirstOrDefault(t => t.Id == id);

    public Trabajo? BuscarFolio(string folio) =>
        _datos.Trabajos.FirstOrDefault(t => t.Folio.Equals(folio?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>El trabajo con ese Id; lanza si no existe.</summary>
    public Trabajo Obtener(Guid id) =>
        Buscar(id) ?? throw new KeyNotFoundException("No existe ese trabajo.");

    /// <summary>Trabajos pendientes (agendados y en proceso), en el orden de la cola.</summary>
    public List<Trabajo> Cola() =>
        _datos.Trabajos.Where(t => t.EnCola).OrderBy(t => t.Orden).ThenBy(t => t.FechaRegistro).ToList();

    /// <summary>El primero de la cola, o null si no hay pendientes.</summary>
    public Trabajo? Siguiente() => Cola().FirstOrDefault();

    /// <summary>Trabajos que ya salieron de la cola (manufacturados, entregados, cancelados), del más reciente al más viejo.</summary>
    public List<Trabajo> Historial() =>
        _datos.Trabajos.Where(t => !t.EnCola)
            .OrderByDescending(t => t.FechaEntregado ?? t.FechaCancelado ?? t.FechaManufacturado ?? t.FechaRegistro)
            .ToList();

    // ==================== cola ====================

    /// <summary>Adelanta un lugar en la cola.</summary>
    public void Subir(Guid id) => Desplazar(id, -1);

    /// <summary>Atrasa un lugar en la cola.</summary>
    public void Bajar(Guid id) => Desplazar(id, +1);

    /// <summary>Pone el trabajo en la posición indicada de la cola (0 = el siguiente).</summary>
    public void MoverA(Guid id, int posicion)
    {
        var cola = Cola();
        var t = cola.FirstOrDefault(x => x.Id == id) ?? throw new InvalidOperationException("Ese trabajo no está en la cola.");
        cola.Remove(t);
        cola.Insert(Math.Clamp(posicion, 0, cola.Count), t);
        Renumerar(cola);
        GuardarTrabajos();
    }

    private void Desplazar(Guid id, int delta)
    {
        var cola = Cola();
        int i = cola.FindIndex(x => x.Id == id);
        if (i < 0) throw new InvalidOperationException("Ese trabajo no está en la cola.");
        int j = i + delta;
        if (j < 0 || j >= cola.Count) return;
        (cola[i], cola[j]) = (cola[j], cola[i]);
        Renumerar(cola);
        GuardarTrabajos();
    }

    private static void Renumerar(List<Trabajo> cola)
    {
        for (int k = 0; k < cola.Count; k++) cola[k].Orden = k;
    }

    // ==================== estados ====================

    /// <summary>Empieza a fresar el trabajo (Agendado → EnProceso).</summary>
    public void Iniciar(Guid id)
    {
        var t = Obtener(id);
        if (t.Estado == EstadoTrabajo.EnProceso) return;
        if (t.Estado != EstadoTrabajo.Agendado)
            throw new InvalidOperationException($"{t.Folio} no está agendado (está {t.Estado}).");
        t.Estado = EstadoTrabajo.EnProceso;
        t.FechaInicio ??= DateTime.Now;
        GuardarTrabajos();
    }

    /// <summary>
    /// Marca un programa como hecho. Si el trabajo estaba agendado pasa a EnProceso; cuando todos los programas
    /// obligatorios están hechos pasa solo a Manufacturado y regresa true.
    /// </summary>
    public bool MarcarArchivoHecho(Guid id, string nombreArchivo)
    {
        var t = Obtener(id);
        var f = t.Archivos.FirstOrDefault(a => a.Nombre.Equals(nombreArchivo, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"{t.Folio} no tiene el archivo \"{nombreArchivo}\".", nameof(nombreArchivo));
        return Marcar(t, f);
    }

    /// <summary>
    /// Igual que <see cref="MarcarArchivoHecho"/>, pero buscando a qué trabajo pertenece la ruta completa de un .nc
    /// (para cuando la máquina termina un programa). Regresa null si el archivo no es de ningún trabajo.
    /// </summary>
    public ArchivoMarcado? MarcarArchivoHechoPorRuta(string rutaCompletaNc) =>
        BuscarPorRuta(rutaCompletaNc) is { } r ? new ArchivoMarcado(r.Trabajo, r.Archivo, Marcar(r.Trabajo, r.Archivo)) : null;

    /// <summary>
    /// A qué trabajo (no cancelado) y archivo pertenece la ruta completa de un .nc, SIN marcar nada
    /// (p. ej. para avisar que terminó en simulación). Null si no es de ningún trabajo.
    /// </summary>
    public (Trabajo Trabajo, ArchivoTrabajo Archivo)? BuscarPorRuta(string? rutaCompletaNc)
    {
        if (string.IsNullOrWhiteSpace(rutaCompletaNc)) return null;
        string buscada;
        try { buscada = NormalizarRuta(rutaCompletaNc); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        foreach (var t in _datos.Trabajos.Where(x => x.Estado != EstadoTrabajo.Cancelado))
            foreach (var f in t.Archivos)
                if (NormalizarRuta(t.RutaDe(f)) == buscada)
                    return (t, f);
        return null;
    }

    /// <summary>
    /// Quita la marca de hecho a un programa (se marcó por error). No cambia el estado del trabajo: si ya
    /// estaba manufacturado, sigue así.
    /// </summary>
    public void DesmarcarArchivoHecho(Guid id, string nombreArchivo)
    {
        var t = Obtener(id);
        var f = t.Archivos.FirstOrDefault(a => a.Nombre.Equals(nombreArchivo, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"{t.Folio} no tiene el archivo \"{nombreArchivo}\".", nameof(nombreArchivo));
        f.Hecho = false;
        f.FechaHecho = null;
        GuardarTrabajos();
    }

    private bool Marcar(Trabajo t, ArchivoTrabajo f)
    {
        if (!f.Hecho)
        {
            f.Hecho = true;
            f.FechaHecho = DateTime.Now;
        }
        if (t.Estado == EstadoTrabajo.Agendado)
        {
            t.Estado = EstadoTrabajo.EnProceso;
            t.FechaInicio ??= DateTime.Now;
        }
        bool paso = false;
        if (t.Estado == EstadoTrabajo.EnProceso && t.ArchivosObligatoriosHechos)
        {
            PasarAManufacturado(t);
            paso = true;
        }
        GuardarTrabajos();
        return paso;
    }

    /// <summary>Marca el trabajo como terminado en la máquina (sin esperar a los archivos).</summary>
    public void MarcarManufacturado(Guid id)
    {
        var t = Obtener(id);
        if (t.Estado == EstadoTrabajo.Cancelado)
            throw new InvalidOperationException($"{t.Folio} está cancelado.");
        if (t.Estado is EstadoTrabajo.Agendado or EstadoTrabajo.EnProceso)
            PasarAManufacturado(t);
        GuardarTrabajos();
    }

    /// <summary>Entregado al cliente (si no estaba marcado como manufacturado, también lo marca).</summary>
    public void MarcarEntregado(Guid id)
    {
        var t = Obtener(id);
        if (t.Estado == EstadoTrabajo.Cancelado)
            throw new InvalidOperationException($"{t.Folio} está cancelado.");
        if (t.Estado is EstadoTrabajo.Agendado or EstadoTrabajo.EnProceso)
            PasarAManufacturado(t);
        t.Estado = EstadoTrabajo.Entregado;
        t.FechaEntregado ??= DateTime.Now;
        GuardarTrabajos();
    }

    public void MarcarPagado(Guid id, bool pagado = true)
    {
        var t = Obtener(id);
        t.Pagado = pagado;
        t.FechaPagado = pagado ? t.FechaPagado ?? DateTime.Now : null;
        GuardarTrabajos();
    }

    public void MarcarNotificado(Guid id, bool notificado = true)
    {
        var t = Obtener(id);
        t.Notificado = notificado;
        t.FechaNotificado = notificado ? t.FechaNotificado ?? DateTime.Now : null;
        GuardarTrabajos();
    }

    /// <summary>Cancela el trabajo (sale de la cola; queda en el historial).</summary>
    public void Cancelar(Guid id, string? motivo = null)
    {
        var t = Obtener(id);
        t.Estado = EstadoTrabajo.Cancelado;
        t.FechaCancelado = DateTime.Now;
        if (!string.IsNullOrWhiteSpace(motivo))
            t.Notas = (t.Notas.Length > 0 ? t.Notas + Environment.NewLine : "") + "Cancelado: " + motivo.Trim();
        GuardarTrabajos();
    }

    /// <summary>Cambia el precio por pieza que se cobrará.</summary>
    public void CambiarPrecioFinal(Guid id, decimal precioPorPieza)
    {
        if (precioPorPieza < 0) throw new ArgumentOutOfRangeException(nameof(precioPorPieza), "El precio no puede ser negativo.");
        Obtener(id).PrecioFinal = precioPorPieza;
        GuardarTrabajos();
    }

    /// <summary>Cualquier otro cambio a un trabajo (notas, fecha promesa, baquelita…); se guarda al terminar.</summary>
    public void Modificar(Guid id, Action<Trabajo> cambio)
    {
        ArgumentNullException.ThrowIfNull(cambio);
        var t = Obtener(id);
        cambio(t);
        t.Telefono = Telefono.Normalizar(t.Telefono, _cfg.PrefijoPais);
        GuardarTrabajos();
    }

    private void PasarAManufacturado(Trabajo t)
    {
        t.Estado = EstadoTrabajo.Manufacturado;
        if (t.FechaManufacturado == null)
        {
            t.FechaManufacturado = DateTime.Now;
            // desgaste: solo una vez por trabajo
            _datos.Cm2DesdeCambioDesbaste += t.AreaCm2 * t.Caras * t.Cantidad;
            _datos.OrificiosDesdeCambioPerforacion += t.Barrenos * t.Cantidad;
        }
    }

    /// <summary>Se puso broca nueva: reinicia su contador de desgaste.</summary>
    public void RegistrarCambioBroca(TipoBroca tipo)
    {
        if (tipo == TipoBroca.Desbaste)
        {
            _datos.Cm2DesdeCambioDesbaste = 0;
            _datos.UltimoCambioDesbaste = DateTime.Now;
        }
        else
        {
            _datos.OrificiosDesdeCambioPerforacion = 0;
            _datos.UltimoCambioPerforacion = DateTime.Now;
        }
        GuardarTrabajos();
    }

    // ==================== gastos ====================

    public Gasto RegistrarGasto(string concepto, CategoriaGasto categoria, decimal monto, DateTime? fecha = null)
    {
        if (string.IsNullOrWhiteSpace(concepto)) throw new ArgumentException("Falta el concepto del gasto.", nameof(concepto));
        if (monto < 0) throw new ArgumentOutOfRangeException(nameof(monto), "El monto no puede ser negativo.");
        var g = new Gasto { Concepto = concepto.Trim(), Categoria = categoria, Monto = monto, Fecha = fecha ?? DateTime.Now };
        _gastos.Add(g);
        GuardarGastos();
        return g;
    }

    /// <summary>Gastos del más reciente al más viejo.</summary>
    public List<Gasto> Gastos() => _gastos.OrderByDescending(g => g.Fecha).ToList();

    public bool EliminarGasto(Guid id)
    {
        bool quitado = _gastos.RemoveAll(g => g.Id == id) > 0;
        if (quitado) GuardarGastos();
        return quitado;
    }

    // ==================== resumen ====================

    public ResumenFinanciero Resumen()
    {
        var pagados = _datos.Trabajos.Where(t => t.Pagado && t.Estado != EstadoTrabajo.Cancelado).ToList();
        var r = new ResumenFinanciero
        {
            Ingresos = pagados.Sum(t => t.Total),
            ConsumiblesEstimados = pagados.Sum(t => t.Cotizacion.Consumibles * t.Cantidad),
            GastosRegistrados = _gastos.Sum(g => g.Monto),
            TrabajosPagados = pagados.Count,
            TrabajosPorCobrar = _datos.Trabajos.Count(t => !t.Pagado && t.Estado is EstadoTrabajo.Manufacturado or EstadoTrabajo.Entregado),
            FondoMeta = _cfg.CostoMaquina,
        };
        r.Utilidad = r.Ingresos - r.GastosRegistrados;

        decimal pct = _cfg.PorcentajeUtilidadAlFondo / 100m;
        r.FondoAcumulado = pagados.Sum(t => Math.Max(0, t.PrecioFinal * t.Cantidad - t.Cotizacion.Consumibles * t.Cantidad) * pct);
        r.FondoPorcentaje = r.FondoMeta > 0 ? Math.Round(r.FondoAcumulado / r.FondoMeta * 100m, 1) : 0;
        r.FondoFaltante = Math.Max(0, r.FondoMeta - r.FondoAcumulado);
        if (pagados.Count > 0)
        {
            r.AportePromedioPorTrabajo = r.FondoAcumulado / pagados.Count;
            r.TrabajosFaltantesEstimados = r.FondoFaltante == 0 ? 0
                : r.AportePromedioPorTrabajo > 0 ? (int)Math.Ceiling(r.FondoFaltante / r.AportePromedioPorTrabajo) : null;
        }

        foreach (EstadoTrabajo e in Enum.GetValues<EstadoTrabajo>())
            r.TrabajosPorEstado[e] = _datos.Trabajos.Count(t => t.Estado == e);

        r.Cm2DesdeCambioDesbaste = _datos.Cm2DesdeCambioDesbaste;
        r.VidaUsadaDesbastePct = _cfg.VidaBrocaDesbasteCm2 > 0 ? Math.Round(_datos.Cm2DesdeCambioDesbaste / _cfg.VidaBrocaDesbasteCm2 * 100, 1) : 0;
        r.UltimoCambioDesbaste = _datos.UltimoCambioDesbaste;
        r.OrificiosDesdeCambioPerforacion = _datos.OrificiosDesdeCambioPerforacion;
        r.VidaUsadaPerforacionPct = _cfg.VidaBrocaPerforacionOrificios > 0
            ? Math.Round(_datos.OrificiosDesdeCambioPerforacion / _cfg.VidaBrocaPerforacionOrificios * 100, 1) : 0;
        r.UltimoCambioPerforacion = _datos.UltimoCambioPerforacion;
        return r;
    }

    // ==================== persistencia ====================

    private string RutaTrabajos => Path.Combine(Carpeta, ArchivoTrabajos);
    private string RutaGastos => Path.Combine(Carpeta, ArchivoGastos);

    private void Cargar()
    {
        _datos = LeerJson<DatosTrabajos>(RutaTrabajos) ?? new DatosTrabajos();
        _datos.Trabajos ??= new List<Trabajo>();
        _gastos = LeerJson<List<Gasto>>(RutaGastos) ?? new List<Gasto>();

        // el folio nunca se reutiliza, aunque trabajos.json se haya perdido: también cuentan las carpetas
        int max = _datos.Trabajos.Select(t => NumeroFolio(t.Folio)).DefaultIfEmpty(0).Max();
        foreach (var dir in Directory.EnumerateDirectories(Carpeta))
            max = Math.Max(max, NumeroFolio(Path.GetFileName(dir)));
        _datos.SiguienteFolio = Math.Max(Math.Max(1, _datos.SiguienteFolio), max + 1);
    }

    private T? LeerJson<T>(string ruta) where T : class
    {
        if (!File.Exists(ruta)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(ruta), ConfiguracionProduccion.Json)
                   ?? throw new JsonException("vacío");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            string apartado = ArchivoAtomico.Apartar(ruta);
            AvisosCarga.Add($"{Path.GetFileName(ruta)} estaba dañado y no se pudo leer ({ex.Message}). Se guardó aparte como " +
                            $"{Path.GetFileName(apartado)} y se empezó vacío.");
            return null;
        }
    }

    /// <summary>Guarda trabajos.json (cada operación ya lo hace; sirve tras cambiar un trabajo a mano).</summary>
    public void Guardar()
    {
        GuardarTrabajos();
        GuardarGastos();
    }

    private void GuardarTrabajos()
    {
        ArchivoAtomico.Escribir(RutaTrabajos, JsonSerializer.Serialize(_datos, ConfiguracionProduccion.Json));
        if (_silencio == 0) Guardado?.Invoke();
    }

    private void GuardarGastos()
    {
        ArchivoAtomico.Escribir(RutaGastos, JsonSerializer.Serialize(_gastos, ConfiguracionProduccion.Json));
        if (_silencio == 0) Guardado?.Invoke();
    }

    // ==================== para la sincronización ====================

    private int _silencio;

    /// <summary>Corre cambios que vienen del servidor (o de la propia sincronización): guarda al final, sin <see cref="Guardado"/>.</summary>
    internal void Silencioso(Action cambios)
    {
        _silencio++;
        try { cambios(); }
        finally
        {
            try { Guardar(); }
            finally { _silencio--; }
        }
    }

    internal IReadOnlyList<Gasto> GastosSinOrden => _gastos;

    internal void PonerTrabajo(Trabajo t)
    {
        int i = _datos.Trabajos.FindIndex(x => x.Id == t.Id);
        if (i >= 0) _datos.Trabajos[i] = t;
        else _datos.Trabajos.Add(t);
        _datos.SiguienteFolio = Math.Max(_datos.SiguienteFolio, NumeroFolio(t.Folio) + 1);
    }

    internal void QuitarTrabajo(Guid id) => _datos.Trabajos.RemoveAll(t => t.Id == id);

    internal void PonerGasto(Gasto g)
    {
        int i = _gastos.FindIndex(x => x.Id == g.Id);
        if (i >= 0) _gastos[i] = g;
        else _gastos.Add(g);
    }

    internal void QuitarGasto(Guid id) => _gastos.RemoveAll(g => g.Id == id);

    /// <summary>Contadores de desgaste de brocas (documento compartido "desgaste").</summary>
    internal DesgasteBrocas LeerDesgaste() => new()
    {
        Cm2DesdeCambioDesbaste = _datos.Cm2DesdeCambioDesbaste,
        OrificiosDesdeCambioPerforacion = _datos.OrificiosDesdeCambioPerforacion,
        UltimoCambioDesbaste = _datos.UltimoCambioDesbaste,
        UltimoCambioPerforacion = _datos.UltimoCambioPerforacion,
    };

    internal void PonerDesgaste(DesgasteBrocas d)
    {
        _datos.Cm2DesdeCambioDesbaste = d.Cm2DesdeCambioDesbaste;
        _datos.OrificiosDesdeCambioPerforacion = d.OrificiosDesdeCambioPerforacion;
        _datos.UltimoCambioDesbaste = d.UltimoCambioDesbaste;
        _datos.UltimoCambioPerforacion = d.UltimoCambioPerforacion;
    }

    /// <summary>
    /// Le da otro folio a un trabajo (choque con los folios del servidor) y renombra su carpeta
    /// "T-0001 - placa" → "T-0007 - placa". Si la carpeta no se puede renombrar se queda donde está.
    /// </summary>
    internal string? CambiarFolio(Trabajo t, int numero)
    {
        string nuevo = FormatoFolio(numero);
        string? aviso = null;
        if (Directory.Exists(t.Carpeta))
        {
            string nombre = Path.GetFileName(t.Carpeta.TrimEnd('\\', '/'));
            string resto = FolioRegex.Match(nombre) is { Success: true } m ? nombre[m.Length..] : " - " + nombre;
            string destino = Path.Combine(Path.GetDirectoryName(t.Carpeta.TrimEnd('\\', '/'))!, nuevo + resto);
            if (Directory.Exists(destino)) destino += " (" + Guid.NewGuid().ToString("N")[..6] + ")";
            try
            {
                Directory.Move(t.Carpeta, destino);
                t.Carpeta = destino;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                aviso = $"no se pudo renombrar su carpeta ({ex.Message}); sigue en {t.Carpeta}";
            }
        }
        else
            t.Carpeta = Path.Combine(Carpeta, $"{nuevo} - {NombreSeguro(t.Placa)}");
        t.Folio = nuevo;
        _datos.SiguienteFolio = Math.Max(_datos.SiguienteFolio, numero + 1);
        return aviso;
    }

    /// <summary>El JSON de un trabajo tal como viaja al servidor: la carpeta va solo con su nombre, nunca la ruta completa.</summary>
    internal static string DatosDe(Trabajo t)
    {
        var nodo = JsonSerializer.SerializeToNode(t, ConfiguracionProduccion.JsonCompacto)!.AsObject();
        nodo[nameof(Trabajo.Carpeta)] = NombreCarpeta(t.Carpeta);
        return nodo.ToJsonString(ConfiguracionProduccion.JsonCompacto);
    }

    internal static string NombreCarpeta(string? carpeta) =>
        string.IsNullOrWhiteSpace(carpeta) ? "" : Path.GetFileName(carpeta.Replace('/', '\\').TrimEnd('\\'));

    /// <summary>
    /// Un trabajo que llegó del servidor, con su carpeta resuelta en ESTA computadora (la del trabajo local si ya
    /// existía con el mismo folio) y las rutas de sus archivos forzadas a ser relativas.
    /// </summary>
    internal Trabajo TrabajoDeDatos(string datos, Trabajo? local)
    {
        var t = JsonSerializer.Deserialize<Trabajo>(datos, ConfiguracionProduccion.Json) ?? throw new JsonException("trabajo vacío");
        t.Archivos ??= new List<ArchivoTrabajo>();
        t.Hallazgos ??= new List<Hallazgo>();
        t.Cotizacion ??= new Cotizacion();
        t.Notas ??= "";
        t.Sucursal ??= "";
        var invalidos = Path.GetInvalidFileNameChars();
        string nombre = new string(NombreCarpeta(t.Carpeta).Select(c => invalidos.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (nombre.Length == 0) nombre = $"{t.Folio} - {NombreSeguro(t.Placa)}";
        t.Carpeta = local != null && local.Folio == t.Folio && !string.IsNullOrEmpty(local.Carpeta)
            ? local.Carpeta
            : Path.Combine(Carpeta, nombre);
        foreach (var a in t.Archivos)
        {
            string rel = (a.RutaRelativa ?? "").Replace('/', '\\');
            if (Path.IsPathRooted(rel) || rel.Split('\\').Any(p => p == ".."))
                rel = Path.Combine("cnc", Path.GetFileName(rel));
            a.RutaRelativa = rel;
        }
        return t;
    }

    /// <summary>"T-0007" → 7 (0 si no es un folio).</summary>
    internal static int NumeroDeFolio(string? folio) => NumeroFolio(folio);

    // ==================== utilerías ====================

    private static string FormatoFolio(int n) => "T-" + n.ToString("0000", CultureInfo.InvariantCulture);

    private static int NumeroFolio(string? texto) =>
        texto != null && FolioRegex.Match(texto) is { Success: true } m &&
        int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;

    private static string NombreSeguro(string nombre)
    {
        var invalidos = Path.GetInvalidFileNameChars();
        string limpio = new string((nombre ?? "").Select(c => invalidos.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (limpio.Length > 60) limpio = limpio[..60];
        return limpio.Length == 0 ? "placa" : limpio;
    }

    private static string NormalizarRuta(string ruta)
    {
        string full = Path.GetFullPath(ruta.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    private static void CopiarOriginal(string origen, string destino)
    {
        if (string.IsNullOrWhiteSpace(origen)) return;
        Directory.CreateDirectory(destino);
        if (File.Exists(origen))
            File.Copy(origen, Path.Combine(destino, Path.GetFileName(origen)), overwrite: true);
        else if (Directory.Exists(origen))
            CopiarCarpeta(origen, Path.Combine(destino, Path.GetFileName(origen.TrimEnd('\\', '/'))));
    }

    private static void CopiarCarpeta(string origen, string destino)
    {
        Directory.CreateDirectory(destino);
        foreach (var f in Directory.EnumerateFiles(origen))
            File.Copy(f, Path.Combine(destino, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.EnumerateDirectories(origen))
            CopiarCarpeta(d, Path.Combine(destino, Path.GetFileName(d)));
    }

    /// <summary>Contenido de trabajos.json (el desgaste se queda aquí; viaja aparte como documento "desgaste").</summary>
    private sealed class DatosTrabajos
    {
        public int SiguienteFolio { get; set; } = 1;
        public double Cm2DesdeCambioDesbaste { get; set; }
        public int OrificiosDesdeCambioPerforacion { get; set; }
        public DateTime? UltimoCambioDesbaste { get; set; }
        public DateTime? UltimoCambioPerforacion { get; set; }
        public List<Trabajo> Trabajos { get; set; } = new();
    }
}

/// <summary>Contadores de desgaste de brocas desde el último cambio (documento compartido "desgaste").</summary>
public sealed class DesgasteBrocas
{
    public double Cm2DesdeCambioDesbaste { get; set; }
    public int OrificiosDesdeCambioPerforacion { get; set; }
    public DateTime? UltimoCambioDesbaste { get; set; }
    public DateTime? UltimoCambioPerforacion { get; set; }
}
