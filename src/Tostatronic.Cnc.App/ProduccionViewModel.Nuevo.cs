using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Tostatronic.Cnc.Cam.Jobs;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>Pestaña «Nuevo trabajo»: analizar, cotizar y registrar.</summary>
public partial class ProduccionViewModel
{
    private static readonly Brush VerdeFondo = Congelado(0x1E, 0x4D, 0x2B);
    private static readonly Brush AmbarFondo = Congelado(0x5C, 0x42, 0x10);
    private static readonly Brush RojoFondo = Congelado(0x6B, 0x1C, 0x1C);
    private static readonly Brush GrisFondo = Congelado(0x33, 0x34, 0x3F);

    private static Brush Congelado(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private Analisis? _analisis;
    private Cotizacion? _cotizacion;

    /// <summary>Opciones del selector de caras: Automático / 1 / 2.</summary>
    public string[] OpcionesCaras { get; } = { "Automático", "1 cara", "2 caras" };

    [ObservableProperty] private string origenRuta = "";
    [ObservableProperty] private int carasIndex;
    [ObservableProperty] private bool ocupado;
    [ObservableProperty] private bool hayAnalisis;
    [ObservableProperty] private bool hayCotizacion;

    // ---- resultado ----
    [ObservableProperty] private string veredictoGrande = "Elige el ZIP de fabricación o la carpeta con los Gerber y pulsa «ANALIZAR».";
    [ObservableProperty] private Brush veredictoFondo = GrisFondo;
    [ObservableProperty] private string datosPlaca = "";
    [ObservableProperty] private string datosMedida = "";
    [ObservableProperty] private string datosBrocas = "";
    [ObservableProperty] private string datosTiempo = "";
    public ObservableCollection<Hallazgo> HallazgosError { get; } = new();
    public ObservableCollection<Hallazgo> HallazgosAviso { get; } = new();
    public ObservableCollection<Hallazgo> HallazgosInfo { get; } = new();

    // ---- cotización ----
    [ObservableProperty] private string cotCantidad = "1";
    [ObservableProperty] private string cotBaquelita = "0";
    [ObservableProperty] private string cotPrecioFinal = "";
    [ObservableProperty] private string cotError = "";
    [ObservableProperty] private string costoDesbaste = "";
    [ObservableProperty] private string costoPerforacion = "";
    [ObservableProperty] private string costoMaquina = "";
    [ObservableProperty] private string costoTotal = "";
    [ObservableProperty] private string precioMinimoTexto = "";
    [ObservableProperty] private string tarifaTexto = "";
    [ObservableProperty] private string sugeridoTexto = "";
    [ObservableProperty] private string margenVivo = "";
    [ObservableProperty] private string totalVivo = "";
    [ObservableProperty] private bool precioBajoMinimo;

    // ---- cliente ----
    [ObservableProperty] private string nuevoCliente = "";
    [ObservableProperty] private string nuevoTelefono = "";
    [ObservableProperty] private string clienteError = "";
    [ObservableProperty] private string telefonoError = "";
    [ObservableProperty] private DateTime? nuevaFechaPromesa;
    [ObservableProperty] private string nuevasNotas = "";
    [ObservableProperty] private bool forzarNoFabricable;
    [ObservableProperty] private bool esNoFabricable;
    [ObservableProperty] private bool puedeRegistrar;

    [RelayCommand]
    private void ElegirZip()
    {
        var dlg = new OpenFileDialog
        {
            Title = "ZIP de fabricación del cliente",
            Filter = "ZIP de fabricación (*.zip)|*.zip|Todos (*.*)|*.*",
        };
        if (dlg.ShowDialog() == true) OrigenRuta = dlg.FileName;
    }

    [RelayCommand]
    private void ElegirCarpeta()
    {
        var dlg = new OpenFolderDialog { Title = "Carpeta con los Gerber y los barrenos, o con solo los programas .nc" };
        if (dlg.ShowDialog() == true) OrigenRuta = dlg.FolderName;
    }

    /// <summary>Desde el argumento --produccion o arrastrando un ZIP/carpeta: lo deja en «Nuevo trabajo» y lo analiza.</summary>
    public void AbrirOrigen(string ruta)
    {
        SelectedTabIndex = 1;
        OrigenRuta = ruta;
        if (!Ocupado) AnalizarCommand.Execute(null);
    }

    partial void OnOrigenRutaChanged(string value)
    {
        // otro archivo: el análisis anterior ya no aplica
        if (_analisis != null && !string.Equals(_analisis.Origen, value, StringComparison.OrdinalIgnoreCase))
            LimpiarAnalisis();
    }

    partial void OnCarasIndexChanged(int value)
    {
        if (_analisis != null) LimpiarAnalisis();
    }

    [RelayCommand]
    private async Task AnalizarAsync()
    {
        string ruta = (OrigenRuta ?? "").Trim().Trim('"');
        if (ruta.Length == 0 || (!File.Exists(ruta) && !Directory.Exists(ruta)))
        {
            _dlg.Error(ruta.Length == 0
                ? "Primero elige el ZIP de fabricación o la carpeta con los Gerber («Elegir ZIP…» / «Elegir carpeta…»)."
                : $"No existe:\n{ruta}");
            return;
        }
        int? caras = CarasIndex switch { 1 => 1, 2 => 2, _ => null };
        var cfg = Cfg.Clone();
        CamPreset preset;
        try { preset = (CamPresetStore.Load().FirstOrDefault() ?? new CamPreset()).Clone(); }
        catch (Exception) { preset = new CamPreset(); }

        Ocupado = true;
        LimpiarAnalisis();
        VeredictoGrande = "Analizando…";
        EstadoTexto = "Analizando " + Path.GetFileName(ruta) + "…";
        try
        {
            var a = await Task.Run(() => AnalizadorFabricacion.Analizar(Path.GetFullPath(ruta), cfg, preset, caras));
            MostrarAnalisis(a);
            EstadoTexto = $"Análisis listo: {VeredictoGrande.ToLowerInvariant()}.";
        }
        catch (Exception ex)
        {
            VeredictoGrande = "No se pudo analizar";
            VeredictoFondo = RojoFondo;
            _dlg.Error("No se pudo analizar la placa:\n\n" + ex.Message);
        }
        finally
        {
            Ocupado = false;
            ActualizarPuedeRegistrar();
        }
    }

    private void LimpiarAnalisis()
    {
        _analisis = null;
        _cotizacion = null;
        HayAnalisis = HayCotizacion = false;
        EsNoFabricable = false;
        VeredictoGrande = "Pulsa «ANALIZAR».";
        VeredictoFondo = GrisFondo;
        DatosPlaca = DatosMedida = DatosBrocas = DatosTiempo = "";
        HallazgosError.Clear();
        HallazgosAviso.Clear();
        HallazgosInfo.Clear();
        CostoDesbaste = CostoPerforacion = CostoMaquina = CostoTotal = "";
        PrecioMinimoTexto = TarifaTexto = SugeridoTexto = MargenVivo = TotalVivo = "";
        CotPrecioFinal = "";
        ActualizarPuedeRegistrar();
    }

    private void MostrarAnalisis(Analisis a)
    {
        _analisis = a;
        HayAnalisis = true;
        var v = a.Veredicto;
        EsNoFabricable = v == Veredicto.NoFabricable;
        VeredictoGrande = VeredictoCorto(v);
        VeredictoFondo = v switch
        {
            Veredicto.Fabricable => VerdeFondo,
            Veredicto.FabricableConAvisos => AmbarFondo,
            _ => RojoFondo,
        };
        foreach (var h in a.Hallazgos)
            (h.Severidad switch { Severidad.Error => HallazgosError, Severidad.Aviso => HallazgosAviso, _ => HallazgosInfo }).Add(h);

        if (a.Legible)
        {
            DatosPlaca = $"{a.Placa} · {a.Cad}";
            DatosMedida = $"{Formato.Num(a.AnchoMm, "0.0")} × {Formato.Num(a.AltoMm, "0.0")} mm sobre la CNC" +
                          (a.Girada ? " (girada 90°)" : "") + $" · {Formato.Num(a.AreaCm2, "0.0")} cm² · " +
                          (a.Caras == 2 ? "dos caras" : "una cara") + (a.Cabe ? "" : " · NO CABE");
            DatosBrocas = $"{ReporteCliente.Brocas(a)}" + (a.TotalBarrenos > 0 ? $" ({a.TotalBarrenos} en total)" : "");
            var t = a.Tiempo;
            DatosTiempo = $"{Formato.Num(t.Total, "0")} min por pieza: aislamiento {Formato.Num(t.Aislamiento, "0.0")} · " +
                          $"barrenos {Formato.Num(t.Barrenos, "0.0")} · cambios de herramienta {Formato.Num(t.CambiosHerramienta, "0.0")}";
            CotCantidad = "1";
            CotBaquelita = "0";
            Recotizar(reiniciarPrecio: true);
        }
        else
        {
            DatosPlaca = "No se pudo leer la placa.";
        }
    }

    private static string VeredictoCorto(Veredicto v) => v switch
    {
        Veredicto.Fabricable => "✔ FABRICABLE",
        Veredicto.FabricableConAvisos => "⚠ FABRICABLE CON AVISOS",
        _ => "✖ NO FABRICABLE",
    };

    partial void OnCotCantidadChanged(string value) => Recotizar(false);
    partial void OnCotBaquelitaChanged(string value) => Recotizar(false);
    partial void OnCotPrecioFinalChanged(string value) => ActualizarPrecioVivo();

    private void Recotizar(bool reiniciarPrecio)
    {
        if (_analisis is not { Legible: true } a) return;
        if (!int.TryParse((CotCantidad ?? "").Trim(), out int cantidad) || cantidad < 1)
        {
            CotError = "La cantidad debe ser un número entero de 1 en adelante.";
            HayCotizacion = false;
            ActualizarPuedeRegistrar();
            return;
        }
        if (!Fmt.TryDecimal(string.IsNullOrWhiteSpace(CotBaquelita) ? "0" : CotBaquelita, out decimal baq) || baq < 0)
        {
            CotError = "La baquelita debe ser un monto (p. ej. 20).";
            HayCotizacion = false;
            ActualizarPuedeRegistrar();
            return;
        }
        CotError = "";
        var c = Cotizador.Cotizar(a, Cfg, cantidad, baq);
        _cotizacion = c;
        HayCotizacion = true;
        CostoDesbaste = Fmt.Dinero(c.DesgasteBrocaDesbaste);
        CostoPerforacion = Fmt.Dinero(c.BrocasPerforacion);
        CostoMaquina = Fmt.Dinero(c.AmortizacionMaquina);
        CostoTotal = Fmt.Dinero(c.CostoTotal);
        PrecioMinimoTexto = $"{Fmt.Dinero(c.PrecioMinimo)} (margen {Fmt.Num(Cfg.MargenMinimoPct)} %)";
        TarifaTexto = $"{c.TarifaAplicada}: {Fmt.Dinero(c.PrecioTarifa)}";
        SugeridoTexto = $"{Fmt.Dinero(c.PrecioSugerido)} (margen {Fmt.Num(c.MargenPct)} %)";
        if (reiniciarPrecio || string.IsNullOrWhiteSpace(CotPrecioFinal))
            CotPrecioFinal = Fmt.Num(c.PrecioSugerido);
        ActualizarPrecioVivo();
    }

    private bool TryPrecioFinal(out decimal precio) =>
        Fmt.TryDecimal(CotPrecioFinal, out precio) && precio >= 0;

    private void ActualizarPrecioVivo()
    {
        if (_cotizacion is not { } c) { MargenVivo = TotalVivo = ""; PrecioBajoMinimo = false; ActualizarPuedeRegistrar(); return; }
        if (!TryPrecioFinal(out decimal p))
        {
            MargenVivo = "precio no válido";
            TotalVivo = "";
            PrecioBajoMinimo = true;
        }
        else
        {
            MargenVivo = $"margen {Fmt.Num(c.MargenPara(p))} %" + (c.RespetaMinimo(p) ? "" : $" · BAJO EL MÍNIMO ({Fmt.Dinero(c.PrecioMinimo)})");
            TotalVivo = $"Total: {Fmt.Dinero(c.TotalPara(p))}" +
                        (c.Cantidad > 1 || c.Baquelita > 0
                            ? $" ({Fmt.Dinero(p)} × {c.Cantidad}" + (c.Baquelita > 0 ? $" + baquelita {Fmt.Dinero(c.Baquelita)}" : "") + ")"
                            : "");
            PrecioBajoMinimo = !c.RespetaMinimo(p);
        }
        ActualizarPuedeRegistrar();
    }

    partial void OnNuevoClienteChanged(string value) { if (ClienteError.Length > 0) ValidarCliente(); }
    partial void OnNuevoTelefonoChanged(string value) => ValidarTelefono(mostrarVacio: TelefonoError.Length > 0);
    partial void OnForzarNoFabricableChanged(bool value) => ActualizarPuedeRegistrar();
    partial void OnOcupadoChanged(bool value) => ActualizarPuedeRegistrar();

    private bool ValidarCliente()
    {
        ClienteError = string.IsNullOrWhiteSpace(NuevoCliente) ? "Falta el nombre del cliente." : "";
        return ClienteError.Length == 0;
    }

    private bool ValidarTelefono(bool mostrarVacio)
    {
        string tel = NuevoTelefono ?? "";
        if (string.IsNullOrWhiteSpace(tel))
        {
            TelefonoError = mostrarVacio ? "Falta el teléfono (10 dígitos)." : "";
            return false;
        }
        bool ok = Telefono.EsValido(tel, Cfg.PrefijoPais);
        TelefonoError = ok ? "" : $"Deben ser 10 dígitos (o con el prefijo {Cfg.PrefijoPais} al inicio).";
        return ok;
    }

    private void ActualizarPuedeRegistrar() =>
        PuedeRegistrar = !Ocupado && _analisis is { Legible: true } && _cotizacion != null && CotError.Length == 0 &&
                         (_analisis.Veredicto != Veredicto.NoFabricable || ForzarNoFabricable);

    [RelayCommand]
    private void CopiarReporte()
    {
        if (_analisis != null) Copiar(ReporteCliente.Texto(_analisis), "Reporte");
    }

    [RelayCommand]
    private async Task RegistrarTrabajoAsync()
    {
        if (_analisis is not { } a || _cotizacion is not { } c || !PuedeRegistrar) return;
        bool okCliente = ValidarCliente();
        bool okTel = ValidarTelefono(mostrarVacio: true);
        if (!okCliente || !okTel)
        {
            EstadoTexto = "⚠ Revisa los datos del cliente.";
            return;
        }
        if (!TryPrecioFinal(out decimal precio))
        {
            _dlg.Error("El precio final por pieza no es válido.");
            return;
        }
        if (!c.RespetaMinimo(precio) &&
            !_dlg.Confirmar($"El precio {Fmt.Dinero(precio)} está por debajo del mínimo ({Fmt.Dinero(c.PrecioMinimo)}): " +
                            "no cubre el costo más el margen mínimo. ¿Registrarlo así?", "Precio bajo el mínimo"))
            return;

        bool forzar = a.Veredicto == Veredicto.NoFabricable;
        Trabajo nuevo;
        string notas = NuevasNotas;
        Ocupado = true;
        if (_svc.EsRemoto) EstadoTexto = "Pidiendo folio al servidor…";
        try
        {
            // en modo servidor el folio lo da el servidor (sin red falla claro y no crea nada)
            nuevo = await _svc.Almacen.RegistrarAsync(a, c, NuevoCliente, NuevoTelefono, NuevaFechaPromesa?.Date, precio,
                                                      string.IsNullOrWhiteSpace(notas) ? null : notas, forzar);
        }
        catch (Exception ex)
        {
            _dlg.Error($"No se pudo registrar el trabajo:\n\n{ex.Message}");
            EstadoTexto = "⚠ No se pudo registrar el trabajo.";
            return;
        }
        finally { Ocupado = false; }
        _ = _svc.SincronizarAsync(); // que las otras sucursales lo vean ya

        // formulario limpio, a la cola con el nuevo seleccionado
        OrigenRuta = "";
        LimpiarAnalisis();
        VeredictoGrande = "Elige el ZIP de fabricación o la carpeta con los Gerber y pulsa «ANALIZAR».";
        CarasIndex = 0;
        NuevoCliente = NuevoTelefono = NuevasNotas = "";
        ClienteError = TelefonoError = "";
        NuevaFechaPromesa = null;
        ForzarNoFabricable = false;
        CotCantidad = "1";
        CotBaquelita = "0";

        Cambio();
        SelectedTabIndex = 0;
        Seleccionado = Cola.FirstOrDefault(f => f.Id == nuevo.Id) ?? Seleccionado;
        EstadoTexto = $"✓ Registrado {nuevo.Folio} ({nuevo.Placa}, de {nuevo.Cliente}): {Fmt.Dinero(nuevo.Total)}. Quedó en la cola.";
    }
}
