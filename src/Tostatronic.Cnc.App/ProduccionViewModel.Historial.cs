using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>Pestañas «Historial» y «Finanzas».</summary>
public partial class ProduccionViewModel
{
    // =====================================================================
    // HISTORIAL
    // =====================================================================

    public ObservableCollection<TrabajoFila> Historial { get; } = new();
    [ObservableProperty] private string busqueda = "";
    [ObservableProperty] private TrabajoFila? seleccionadoHistorial;
    [ObservableProperty] private bool hayHistorialSeleccionado;
    [ObservableProperty] private bool historialPagado;
    [ObservableProperty] private string historialDetalle = "";
    private bool _cargandoHistorial;

    partial void OnBusquedaChanged(string value)
    {
        try { RefrescarHistorial(); } catch (Exception ex) { EstadoTexto = "⚠ " + ex.Message; }
    }

    private void RefrescarHistorial()
    {
        Guid? sel = SeleccionadoHistorial?.Id;
        Historial.Clear();
        if (_svc.HayAlmacen)
        {
            string q = (Busqueda ?? "").Trim();
            string qDigitos = new(q.Where(char.IsAsciiDigit).ToArray());
            foreach (var t in _svc.Almacen.Historial())
            {
                if (q.Length > 0 &&
                    !t.Cliente.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
                    !t.Folio.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !t.Placa.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
                    !(qDigitos.Length >= 3 && t.Telefono.Contains(qDigitos, StringComparison.Ordinal)))
                    continue;
                Historial.Add(new TrabajoFila(t));
            }
        }
        SeleccionadoHistorial = Historial.FirstOrDefault(f => f.Id == sel);
        LlenarHistorialDetalle();
    }

    partial void OnSeleccionadoHistorialChanged(TrabajoFila? value) => LlenarHistorialDetalle();

    private void LlenarHistorialDetalle()
    {
        var f = SeleccionadoHistorial;
        HayHistorialSeleccionado = f != null;
        _cargandoHistorial = true;
        HistorialPagado = f?.T.Pagado ?? false;
        _cargandoHistorial = false;
        if (f == null) { HistorialDetalle = ""; return; }
        var t = f.T;
        HistorialDetalle = $"{t.Folio} · {t.Placa} · {t.Cliente} ({t.Telefono}) · {Fmt.Estado(t.Estado)} · total {Fmt.Dinero(t.Total)}" +
                           (t.FechaNotificado is { } fn ? $" · avisado {Fmt.Fecha(fn)}" : " · sin avisar") +
                           (t.FechaPagado is { } fp ? $" · pagado {Fmt.Fecha(fp)}" : "") +
                           (t.Notas.Length > 0 ? "\nNotas: " + t.Notas.Replace(Environment.NewLine, " · ") : "");
    }

    partial void OnHistorialPagadoChanged(bool value)
    {
        if (_cargandoHistorial || SeleccionadoHistorial is not { } f || f.T.Pagado == value) return;
        if (Hacer(() => _svc.Almacen.MarcarPagado(f.Id, value), "cambiar el pago"))
        {
            EstadoTexto = value ? $"✓ {f.Folio} pagado." : $"{f.Folio} ya no está marcado como pagado.";
            System.Windows.Application.Current.Dispatcher.BeginInvoke(Cambio);
        }
    }

    [RelayCommand]
    private void AvisarCliente()
    {
        if (SeleccionadoHistorial is { } f) AvisarA(f.T);
    }

    [RelayCommand]
    private void CopiarMensaje()
    {
        if (SeleccionadoHistorial is { } f) Copiar(Notificador.Mensaje(f.T, Cfg), "Mensaje");
    }

    [RelayCommand]
    private void MarcarEntregado()
    {
        if (SeleccionadoHistorial is not { } f) return;
        if (f.T.Estado == EstadoTrabajo.Entregado) { EstadoTexto = $"{f.Folio} ya estaba entregado."; return; }
        if (f.T.Estado == EstadoTrabajo.Cancelado) { _dlg.Error($"{f.Folio} está cancelado."); return; }
        if (!_dlg.Confirmar($"¿Marcar {f.Folio} ({f.Placa}) como entregado a {f.Cliente}?", "Marcar entregado")) return;
        if (Hacer(() => _svc.Almacen.MarcarEntregado(f.Id), "marcar como entregado"))
        {
            EstadoTexto = $"✓ {f.Folio} entregado.";
            Cambio();
        }
    }

    [RelayCommand]
    private void AbrirCarpetaHistorial()
    {
        if (SeleccionadoHistorial is { } f) Hacer(() => AbrirEnExplorador(f.T.Carpeta), "abrir la carpeta del trabajo");
    }

    // =====================================================================
    // FINANZAS
    // =====================================================================

    private static readonly Brush BarraOk = Congelado(0x7B, 0xC6, 0x7E);
    private static readonly Brush BarraAmbar = Congelado(0xFF, 0xB7, 0x4D);
    private static readonly Brush BarraRoja = Congelado(0xE5, 0x39, 0x35);

    [ObservableProperty] private double fondoPct;
    [ObservableProperty] private string fondoTitulo = "";
    [ObservableProperty] private string fondoDetalle = "";
    public ObservableCollection<Tarjeta> Tarjetas { get; } = new();

    [ObservableProperty] private double desbastePct;
    [ObservableProperty] private string desbasteTexto = "";
    [ObservableProperty] private Brush desbasteColor = BarraOk;
    [ObservableProperty] private double perforacionPct;
    [ObservableProperty] private string perforacionTexto = "";
    [ObservableProperty] private Brush perforacionColor = BarraOk;

    public ObservableCollection<GastoFila> Gastos { get; } = new();
    [ObservableProperty] private GastoFila? gastoSeleccionado;
    [ObservableProperty] private DateTime? nuevoGastoFecha = DateTime.Today;
    [ObservableProperty] private string nuevoGastoConcepto = "";
    [ObservableProperty] private CategoriaGasto nuevoGastoCategoria = CategoriaGasto.Brocas;
    [ObservableProperty] private string nuevoGastoMonto = "";

    public IReadOnlyList<KeyValuePair<CategoriaGasto, string>> Categorias { get; } = new List<KeyValuePair<CategoriaGasto, string>>
    {
        new(CategoriaGasto.Brocas, "Brocas"),
        new(CategoriaGasto.Baquelita, "Baquelita"),
        new(CategoriaGasto.Maquina, "Máquina"),
        new(CategoriaGasto.Otro, "Otro"),
    };

    private static Brush ColorDesgaste(double pct) => pct > 100 ? BarraRoja : pct > 80 ? BarraAmbar : BarraOk;

    private void RefrescarFinanzas()
    {
        Tarjetas.Clear();
        Gastos.Clear();
        if (!_svc.HayAlmacen) return;
        var r = _svc.Almacen.Resumen();

        FondoPct = (double)Math.Min(100m, r.FondoPorcentaje);
        FondoTitulo = $"{Fmt.Dinero(r.FondoAcumulado)} de {Fmt.Dinero(r.FondoMeta)} ({Fmt.Num(r.FondoPorcentaje)} %)";
        FondoDetalle = r.FondoFaltante <= 0
            ? "¡Meta alcanzada! Ya alcanza para reponer la máquina."
            : $"Faltan {Fmt.Dinero(r.FondoFaltante)}" +
              (r.TrabajosFaltantesEstimados is { } n
                  ? $" · ≈ {n} trabajos más al ritmo actual ({Fmt.Dinero(r.AportePromedioPorTrabajo)} por trabajo pagado)"
                  : " · aún no hay trabajos pagados para estimar el ritmo") +
              $" · va al fondo el {Fmt.Num(Cfg.PorcentajeUtilidadAlFondo)} % de (precio − brocas) de cada trabajo pagado";

        string PorEstado(EstadoTrabajo e) => r.TrabajosPorEstado.TryGetValue(e, out int n) ? n.ToString() : "0";
        Tarjetas.Add(new Tarjeta("INGRESOS", Fmt.Dinero(r.Ingresos), $"{r.TrabajosPagados} trabajo(s) pagado(s)"));
        Tarjetas.Add(new Tarjeta("POR COBRAR", r.TrabajosPorCobrar.ToString(), "manufacturados o entregados sin pagar"));
        Tarjetas.Add(new Tarjeta("GASTOS REGISTRADOS", Fmt.Dinero(r.GastosRegistrados), "lo anotado abajo"));
        Tarjetas.Add(new Tarjeta("CONSUMIBLES ESTIMADOS", Fmt.Dinero(r.ConsumiblesEstimados), "brocas de los trabajos pagados"));
        Tarjetas.Add(new Tarjeta("UTILIDAD", Fmt.Dinero(r.Utilidad), "ingresos − gastos registrados"));
        Tarjetas.Add(new Tarjeta("TRABAJOS",
            $"{PorEstado(EstadoTrabajo.Agendado)} / {PorEstado(EstadoTrabajo.EnProceso)} / {PorEstado(EstadoTrabajo.Manufacturado)} / {PorEstado(EstadoTrabajo.Entregado)}",
            $"agendados / en proceso / manufacturados / entregados · {PorEstado(EstadoTrabajo.Cancelado)} cancelados"));

        DesbastePct = Math.Min(100, r.VidaUsadaDesbastePct);
        DesbasteColor = ColorDesgaste(r.VidaUsadaDesbastePct);
        DesbasteTexto = $"{Formato.Num(r.Cm2DesdeCambioDesbaste, "0")} cm² de {Formato.Num(Cfg.VidaBrocaDesbasteCm2, "0")} cm² " +
                        $"({Formato.Num(r.VidaUsadaDesbastePct, "0")} %) · cambiada: {Fmt.Fecha(r.UltimoCambioDesbaste)}" +
                        (r.VidaUsadaDesbastePct > 100 ? " · ¡YA TOCA CAMBIARLA!" : "");
        PerforacionPct = Math.Min(100, r.VidaUsadaPerforacionPct);
        PerforacionColor = ColorDesgaste(r.VidaUsadaPerforacionPct);
        PerforacionTexto = $"{r.OrificiosDesdeCambioPerforacion} orificios de {Formato.Num(Cfg.VidaBrocaPerforacionOrificios, "0")} " +
                           $"({Formato.Num(r.VidaUsadaPerforacionPct, "0")} %) · cambiada: {Fmt.Fecha(r.UltimoCambioPerforacion)}" +
                           (r.VidaUsadaPerforacionPct > 100 ? " · ¡YA TOCA CAMBIARLA!" : "");

        foreach (var g in _svc.Almacen.Gastos()) Gastos.Add(new GastoFila(g));
    }

    [RelayCommand]
    private void CambieDesbaste() => CambieBroca(TipoBroca.Desbaste, "de desbaste (V-bit)", Cfg.CostoBrocaDesbaste);

    [RelayCommand]
    private void CambiePerforacion() => CambieBroca(TipoBroca.Perforacion, "de perforación", Cfg.CostoBrocaPerforacion);

    private void CambieBroca(TipoBroca tipo, string nombre, decimal costo)
    {
        if (!_dlg.Confirmar($"¿Pusiste una broca {nombre} nueva? Su contador de desgaste vuelve a cero.", "Cambio de broca")) return;
        if (!Hacer(() => _svc.Almacen.RegistrarCambioBroca(tipo), "registrar el cambio de broca")) return;
        EstadoTexto = $"✓ Broca {nombre}: contador reiniciado.";
        if (_dlg.Confirmar($"¿Registrar también el gasto de la broca ({Fmt.Dinero(costo)})?", "Cambio de broca"))
            Hacer(() => _svc.Almacen.RegistrarGasto($"Broca {nombre}", CategoriaGasto.Brocas, costo), "registrar el gasto");
        Cambio();
    }

    [RelayCommand]
    private void AgregarGasto()
    {
        if (string.IsNullOrWhiteSpace(NuevoGastoConcepto)) { _dlg.Error("Escribe el concepto del gasto (p. ej. «Caja de 10 brocas 0.8 mm»)."); return; }
        if (!Fmt.TryDecimal(NuevoGastoMonto, out decimal monto) || monto <= 0) { _dlg.Error("El monto debe ser mayor que 0 (p. ej. 85.50)."); return; }
        var fecha = NuevoGastoFecha?.Date.Add(DateTime.Now.TimeOfDay) ?? DateTime.Now;
        if (Hacer(() => _svc.Almacen.RegistrarGasto(NuevoGastoConcepto, NuevoGastoCategoria, monto, fecha), "registrar el gasto"))
        {
            EstadoTexto = $"✓ Gasto registrado: {NuevoGastoConcepto.Trim()} {Fmt.Dinero(monto)}.";
            NuevoGastoConcepto = "";
            NuevoGastoMonto = "";
            Cambio();
        }
    }

    [RelayCommand]
    private void EliminarGasto()
    {
        if (GastoSeleccionado is not { } g) return;
        if (!_dlg.Confirmar($"¿Eliminar el gasto «{g.Concepto}» de {g.Monto} ({g.Fecha})?", "Eliminar gasto")) return;
        if (Hacer(() => _svc.Almacen.EliminarGasto(g.G.Id), "eliminar el gasto")) Cambio();
    }
}
