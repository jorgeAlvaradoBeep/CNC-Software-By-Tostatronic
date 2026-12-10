using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tostatronic.Cnc.Cam.Board;
using Tostatronic.Cnc.Cam.Jobs;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>Diálogos que la ventana de Producción pone a disposición del view model.</summary>
public interface IProduccionDialogos
{
    /// <summary>Pregunta sí/no.</summary>
    bool Confirmar(string mensaje, string titulo);

    /// <summary>Pide un texto (puede ir vacío); null = el usuario se arrepintió.</summary>
    string? PedirTexto(string titulo, string mensaje, string botonAceptar);

    void Error(string mensaje);

    /// <summary>Información (sin icono de advertencia).</summary>
    void Info(string mensaje, string titulo);
}

/// <summary>
/// La ventana de Producción: cola, nuevo trabajo, historial, finanzas y configuración. Toda la lógica de
/// negocio vive en Tostatronic.Cnc.Produccion; aquí solo se arma lo que se ve y se llaman sus operaciones.
/// </summary>
public partial class ProduccionViewModel : ObservableObject
{
    private readonly ProduccionService _svc;
    private readonly MainViewModel _main;
    private readonly IProduccionDialogos _dlg;

    public ProduccionViewModel(ProduccionService svc, MainViewModel main, IProduccionDialogos dialogos)
    {
        _svc = svc;
        _main = main;
        _dlg = dialogos;
        CargarConfigEnEditor(_svc.Config);
        Refrescar();
        ActualizarSync();
        if (_svc.PendienteDeAvisar is { } id) MostrarBanner(id);
    }

    /// <summary>0 Cola · 1 Nuevo trabajo · 2 Historial · 3 Finanzas · 4 Configuración.</summary>
    [ObservableProperty] private int selectedTabIndex;

    /// <summary>Última acción o aviso, en la barra de abajo.</summary>
    [ObservableProperty] private string estadoTexto = "";

    /// <summary>No se pudo abrir la carpeta de datos (se muestra arriba en rojo).</summary>
    [ObservableProperty] private string errorAlmacen = "";

    /// <summary>Pide traer la ventana principal al frente (tras cargar un programa).</summary>
    public event Action? TraerPrincipal;

    /// <summary>Pide abrir el asistente de dos caras (placa, preset, opciones, carpeta de salida).</summary>
    public event Action<BoardModel, CamPreset, CamOptions, string>? DosCarasSolicitado;

    private ConfiguracionProduccion Cfg => _svc.Config;

    /// <summary>Corre una acción de almacén/disco; si falla, lo dice sin tumbar la ventana.</summary>
    private bool Hacer(Action accion, string queSeIntentaba)
    {
        try
        {
            accion();
            return true;
        }
        catch (Exception ex)
        {
            _dlg.Error($"No se pudo {queSeIntentaba}:\n\n{ex.Message}");
            EstadoTexto = $"⚠ No se pudo {queSeIntentaba}.";
            return false;
        }
    }

    /// <summary>Vuelve a leer todo del almacén (lo llama el evento Cambio del servicio).</summary>
    public void Refrescar()
    {
        ErrorAlmacen = _svc.ErrorAlmacen ?? "";
        ActualizarSync();
        try { RefrescarCola(); } catch (Exception ex) { EstadoTexto = "⚠ " + ex.Message; }
        try { RefrescarHistorial(); } catch (Exception ex) { EstadoTexto = "⚠ " + ex.Message; }
        try { RefrescarFinanzas(); } catch (Exception ex) { EstadoTexto = "⚠ " + ex.Message; }
    }

    private void Cambio() => _svc.NotificarCambio();

    private static void AbrirEnExplorador(string carpeta)
    {
        if (!Directory.Exists(carpeta))
            throw new DirectoryNotFoundException($"No existe la carpeta {carpeta}.");
        Process.Start(new ProcessStartInfo(carpeta) { UseShellExecute = true });
    }

    private void Copiar(string texto, string queSeCopio)
    {
        try
        {
            Clipboard.SetText(texto);
            EstadoTexto = $"✓ {queSeCopio} copiado: pégalo en WhatsApp o en el correo.";
        }
        catch (Exception ex)
        {
            _dlg.Error("No se pudo copiar al portapapeles (otra aplicación lo está usando). Intenta de nuevo.\n\n" + ex.Message);
        }
    }

    // =====================================================================
    // COLA
    // =====================================================================

    public ObservableCollection<TrabajoFila> Cola { get; } = new();
    public ObservableCollection<ArchivoFila> DetalleArchivos { get; } = new();
    public ObservableCollection<Hallazgo> DetalleHallazgos { get; } = new();

    [ObservableProperty] private TrabajoFila? seleccionado;
    [ObservableProperty] private bool haySeleccion;
    [ObservableProperty] private string detalleTitulo = "";
    [ObservableProperty] private string detalleCliente = "";
    [ObservableProperty] private string detalleEstado = "";
    [ObservableProperty] private string detalleCotizacion = "";
    [ObservableProperty] private string detalleNotas = "";
    [ObservableProperty] private bool detalleDosCaras;
    [ObservableProperty] private string colaResumen = "";
    private Guid? _notasDe;

    // banner "manufacturado: avisa al cliente"
    [ObservableProperty] private bool bannerVisible;
    [ObservableProperty] private string bannerTexto = "";
    private Guid? _bannerId;

    private void RefrescarCola()
    {
        Guid? sel = Seleccionado?.Id;
        Cola.Clear();
        if (!_svc.HayAlmacen) { Seleccionado = null; ColaResumen = ""; return; }
        var cola = _svc.Almacen.Cola();
        for (int i = 0; i < cola.Count; i++) Cola.Add(new TrabajoFila(cola[i], i + 1));
        double minutos = cola.Sum(t => t.MinutosEstimados * t.Cantidad);
        ColaResumen = cola.Count == 0 ? "No hay trabajos en la cola."
            : $"{cola.Count} trabajo(s) en la cola · ≈ {Formato.Num(minutos / 60, "0.0")} h de máquina · " +
              $"{Fmt.Dinero(cola.Sum(t => t.Total))} por cobrar al terminar";
        Seleccionado = Cola.FirstOrDefault(f => f.Id == sel) ?? Cola.FirstOrDefault();
        LlenarDetalle();
    }

    partial void OnSeleccionadoChanged(TrabajoFila? value) => LlenarDetalle();

    private void LlenarDetalle()
    {
        var f = Seleccionado;
        HaySeleccion = f != null;
        DetalleArchivos.Clear();
        DetalleHallazgos.Clear();
        if (f == null)
        {
            DetalleTitulo = DetalleCliente = DetalleEstado = DetalleCotizacion = "";
            DetalleNotas = "";
            _notasDe = null;
            DetalleDosCaras = false;
            return;
        }
        var t = f.T;
        DetalleTitulo = $"{t.Folio} · {t.Placa}";
        DetalleCliente = $"{t.Cliente} · {t.Telefono}";
        DetalleEstado = $"{Fmt.Estado(t.Estado)} · registrado {Fmt.Fecha(t.FechaRegistro)} · promesa {Fmt.Fecha(t.FechaPromesa)}" +
                        (f.Vencida ? " (VENCIDA)" : "") + $" · {VeredictoTexto.Legible(t.Veredicto)}";
        DetalleDosCaras = t.Caras == 2;
        foreach (var h in t.Hallazgos.Where(h => h.Severidad != Severidad.Info)) DetalleHallazgos.Add(h);
        DetalleCotizacion = TextoCotizacion(t);
        if (_notasDe != t.Id)
        {
            DetalleNotas = t.Notas;
            _notasDe = t.Id;
        }
        int n = 1;
        foreach (var a in t.Archivos) DetalleArchivos.Add(new ArchivoFila(t, a, n++, OnArchivoMarcado));
    }

    private static string TextoCotizacion(Trabajo t)
    {
        var c = t.Cotizacion;
        var sb = new StringBuilder();
        sb.AppendLine($"Costo por pieza: {Fmt.Dinero(c.CostoTotal)} (desbaste {Fmt.Dinero(c.DesgasteBrocaDesbaste)}, " +
                      $"perforación {Fmt.Dinero(c.BrocasPerforacion)}, máquina {Fmt.Dinero(c.AmortizacionMaquina)})");
        sb.AppendLine($"Mínimo {Fmt.Dinero(c.PrecioMinimo)} · tarifa {c.TarifaAplicada}: {Fmt.Dinero(c.PrecioTarifa)} · sugerido {Fmt.Dinero(c.PrecioSugerido)}");
        sb.AppendLine($"Precio final: {Fmt.Dinero(t.PrecioFinal)} × {t.Cantidad}" +
                      (t.Baquelita > 0 ? $" + baquelita {Fmt.Dinero(t.Baquelita)}" : "") +
                      $" = {Fmt.Dinero(t.Total)} (margen {Fmt.Num(t.MargenPct)} %)");
        sb.Append($"≈ {Formato.Num(t.MinutosEstimados, "0")} min por pieza · {t.Barrenos} barrenos · {t.Caras} cara(s)");
        return sb.ToString();
    }

    private void OnArchivoMarcado(ArchivoFila f, bool hecho)
    {
        bool paso = false;
        Hacer(() =>
        {
            if (hecho) paso = _svc.Almacen.MarcarArchivoHecho(f.Trabajo.Id, f.Nombre);
            else _svc.Almacen.DesmarcarArchivoHecho(f.Trabajo.Id, f.Nombre);
        }, hecho ? "marcar el programa como hecho" : "desmarcar el programa");
        EstadoTexto = hecho ? $"{f.Trabajo.Folio}: {f.Nombre} marcado como hecho." : $"{f.Trabajo.Folio}: {f.Nombre} ya no está marcado.";
        if (paso)
        {
            _svc.Avisar($"{f.Trabajo.Folio} manufacturado. Avisa a {f.Trabajo.Cliente}.");
            _svc.AnunciarManufacturado(f.Trabajo);
        }
        // después de que la casilla termine de actualizarse: refrescar reconstruye la lista
        Application.Current.Dispatcher.BeginInvoke(Cambio);
    }

    [RelayCommand]
    private void Subir() => MoverEnCola(id => _svc.Almacen.Subir(id));

    [RelayCommand]
    private void Bajar() => MoverEnCola(id => _svc.Almacen.Bajar(id));

    /// <summary>Lo pone como el siguiente a fabricar.</summary>
    [RelayCommand]
    private void SubirAlInicio() => MoverEnCola(id => _svc.Almacen.MoverA(id, 0));

    /// <summary>Lo manda al último lugar de la cola.</summary>
    [RelayCommand]
    private void BajarAlFinal() => MoverEnCola(id => _svc.Almacen.MoverA(id, int.MaxValue));

    /// <summary>Mueve el trabajo seleccionado en la cola; la selección lo sigue y abajo se dice en qué lugar quedó.</summary>
    private void MoverEnCola(Action<Guid> mover)
    {
        if (Seleccionado is not { } f) return;
        Guid id = f.Id;
        string folio = f.Folio;
        if (!Hacer(() => mover(id), "mover el trabajo")) return;
        Cambio();
        int lugar = -1;
        for (int i = 0; i < Cola.Count; i++)
            if (Cola[i].Id == id) { lugar = i + 1; break; }
        if (lugar > 0) EstadoTexto = $"{folio}: lugar {lugar} de {Cola.Count} en la cola.";
    }

    [RelayCommand]
    private void GuardarNotas()
    {
        if (Seleccionado is not { } f) return;
        string notas = DetalleNotas ?? "";
        if (Hacer(() => _svc.Almacen.Modificar(f.Id, t => t.Notas = notas), "guardar las notas"))
        {
            EstadoTexto = $"✓ Notas de {f.Folio} guardadas.";
            Cambio();
        }
    }

    [RelayCommand]
    private void AbrirCarpeta()
    {
        if (Seleccionado is { } f) Hacer(() => AbrirEnExplorador(f.T.Carpeta), "abrir la carpeta del trabajo");
    }

    [RelayCommand]
    private async Task CargarArchivoAsync(ArchivoFila? f)
    {
        if (f == null) return;
        if (!File.Exists(f.Ruta) && !await AsegurarArchivosAsync(f.Trabajo.Id)) return;
        if (!File.Exists(f.Ruta))
        {
            _dlg.Error($"No se encontró el programa:\n{f.Ruta}");
            return;
        }
        _main.LoadProgramFromPath(f.Ruta);
        EstadoTexto = $"{f.Trabajo.Folio}: cargado {f.Nombre} en la ventana principal. Herramienta: {f.Archivo.Herramienta}.";
        TraerPrincipal?.Invoke();
    }

    [RelayCommand]
    private void MarcarManufacturado()
    {
        if (Seleccionado is not { } f) return;
        string faltan = f.T.SiguientePendiente() != null ? "\n\nTodavía hay programas sin marcar como hechos." : "";
        if (!_dlg.Confirmar($"¿Marcar {f.Folio} ({f.Placa}, de {f.Cliente}) como manufacturado?{faltan}", "Marcar manufacturado"))
            return;
        if (!Hacer(() => _svc.Almacen.MarcarManufacturado(f.Id), "marcar el trabajo como manufacturado")) return;
        EstadoTexto = $"✓ {f.Folio} manufacturado.";
        _svc.AnunciarManufacturado(f.T);
        Cambio();
    }

    [RelayCommand]
    private void CancelarTrabajo()
    {
        if (Seleccionado is not { } f) return;
        string? motivo = _dlg.PedirTexto("Cancelar trabajo",
            $"¿Cancelar {f.Folio} ({f.Placa}, de {f.Cliente})? Sale de la cola y queda en el historial.\n\nMotivo (opcional):",
            "Cancelar trabajo");
        if (motivo == null) return;
        if (Hacer(() => _svc.Almacen.Cancelar(f.Id, motivo), "cancelar el trabajo"))
        {
            EstadoTexto = $"{f.Folio} cancelado.";
            Cambio();
        }
    }

    [RelayCommand]
    private async Task FabricarAsync()
    {
        if (Seleccionado is not { } f) return;
        if (!await AsegurarArchivosAsync(f.Id)) return;
        if (!_svc.HayAlmacen || _svc.Almacen.Buscar(f.Id) is not { } t) return; // pudo cambiar al sincronizar
        if (t.Caras == 2)
        {
            FabricarDosCaras(t);
            return;
        }
        var archivo = t.SiguientePendiente();
        if (archivo == null)
        {
            if (_dlg.Confirmar($"{t.Folio} ya tiene todos sus programas hechos. ¿Marcarlo como manufacturado?", "FABRICAR"))
            {
                if (Hacer(() => _svc.Almacen.MarcarManufacturado(t.Id), "marcar el trabajo como manufacturado"))
                {
                    _svc.AnunciarManufacturado(t);
                    Cambio();
                }
            }
            return;
        }
        string ruta = t.RutaDe(archivo);
        if (!File.Exists(ruta))
        {
            _dlg.Error($"No se encontró el programa de {t.Folio}:\n{ruta}\n\nRevisa la carpeta del trabajo («Abrir carpeta»).");
            return;
        }
        if (!Hacer(() => _svc.Almacen.Iniciar(t.Id), "iniciar el trabajo")) return;
        _main.LoadProgramFromPath(ruta);
        string msg = $"{t.Folio}: cargado {archivo.Nombre}. Pon {archivo.Herramienta}, fija los ceros y pulsa «INICIO» en la ventana principal.";
        _svc.Avisar(msg);
        EstadoTexto = msg;
        Cambio();
        TraerPrincipal?.Invoke();
    }

    private void FabricarDosCaras(Trabajo t)
    {
        string original = Path.Combine(t.Carpeta, "original");
        string? fuente = Directory.Exists(original)
            ? Directory.EnumerateFiles(original, "*.zip").FirstOrDefault()
              ?? Directory.EnumerateDirectories(original).FirstOrDefault()
              ?? (Directory.EnumerateFiles(original).Any() ? original : null)
            : null;
        if (fuente == null)
        {
            _dlg.Error($"No se encontró el original de {t.Folio} en:\n{original}");
            return;
        }
        BoardModel board;
        try { board = BoardLoader.LoadPath(fuente); }
        catch (Exception ex)
        {
            _dlg.Error($"No se pudo leer la placa original de {t.Folio}:\n\n{ex.Message}");
            return;
        }
        if (!board.HasFace(BoardFace.Bottom) || !board.HasFace(BoardFace.Top))
        {
            _dlg.Error($"{t.Folio} se cotizó a dos caras, pero la placa solo trae cobre en una: para el asistente de dos caras " +
                       "hacen falta las capas de cobre superior e inferior. Fabrícalo como una cara (carga sus programas a mano) " +
                       "o márcalo manufacturado al terminar.");
            return;
        }
        var preset = (CamPresetStore.Load().FirstOrDefault() ?? new CamPreset()).Clone();
        preset.SingleFile = Cfg.UnSoloArchivo;
        var s = _main.Machine.Settings;
        var options = new CamOptions
        {
            Rotation = RotationMode.Auto,
            TravelXMm = s.TravelXMm > 0 ? s.TravelXMm : Cfg.RecorridoXMm,
            TravelYMm = s.TravelYMm > 0 ? s.TravelYMm : Cfg.RecorridoYMm,
        };
        string salida = Path.Combine(t.Carpeta, "cnc");
        if (!Hacer(() => { Directory.CreateDirectory(salida); _svc.Almacen.Iniciar(t.Id); }, "iniciar el trabajo")) return;
        EstadoTexto = $"{t.Folio}: se abrió el asistente de dos caras. Al terminar, márcalo con «Marcar manufacturado».";
        Cambio();
        DosCarasSolicitado?.Invoke(board, preset, options, salida);
    }

    // ---- aviso al cliente (cola e historial) ----

    private void MostrarBanner(Guid id)
    {
        if (!_svc.HayAlmacen || _svc.Almacen.Buscar(id) is not { } t || t.Notificado) { BannerVisible = false; return; }
        _bannerId = id;
        BannerTexto = $"✓ {t.Folio} ({t.Placa}) quedó manufacturado. Avisa a {t.Cliente} ({t.Telefono}).";
        BannerVisible = true;
    }

    /// <summary>El servicio avisó que un trabajo quedó manufacturado.</summary>
    public void OnTrabajoManufacturado(Trabajo t) => MostrarBanner(t.Id);

    [RelayCommand]
    private void AvisarBanner()
    {
        if (_bannerId is { } id && _svc.HayAlmacen && _svc.Almacen.Buscar(id) is { } t) AvisarA(t);
    }

    [RelayCommand]
    private void CopiarBanner()
    {
        if (_bannerId is { } id && _svc.HayAlmacen && _svc.Almacen.Buscar(id) is { } t)
            Copiar(Notificador.Mensaje(t, Cfg), "Mensaje");
    }

    [RelayCommand]
    private void CerrarBanner()
    {
        BannerVisible = false;
        _svc.PendienteDeAvisar = null;
    }

    /// <summary>Abre WhatsApp con el mensaje ya escrito y pregunta si se envió.</summary>
    private void AvisarA(Trabajo t)
    {
        string url;
        try { url = Notificador.EnlaceWhatsApp(t, Cfg); }
        catch (ArgumentException ex)
        {
            _dlg.Error($"No se puede abrir WhatsApp para {t.Cliente}: {ex.Message}\n\nUsa «Copiar mensaje» y mándalo a mano.");
            return;
        }
        if (!Hacer(() => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }), "abrir WhatsApp")) return;
        if (!_dlg.Confirmar($"¿Se envió el aviso a {t.Cliente} ({t.Folio})?", "Avisar al cliente")) return;
        if (Hacer(() => _svc.Almacen.MarcarNotificado(t.Id), "marcar como notificado"))
        {
            EstadoTexto = $"✓ {t.Folio}: cliente notificado.";
            if (_bannerId == t.Id) CerrarBanner();
            Cambio();
        }
    }
}
