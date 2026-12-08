namespace Tostatronic.Cnc.Produccion;

/// <summary>
/// Precio de un trabajo con su desglose. Los costos y precios son POR PIEZA; <see cref="Total"/> ya multiplica
/// por la cantidad y suma la baquelita (que se cobra aparte y no entra al margen). Se guarda tal cual en el
/// trabajo como foto del momento en que se cotizó.
/// </summary>
public sealed class Cotizacion
{
    public int Cantidad { get; set; } = 1;
    public int Caras { get; set; } = 1;
    public double AreaCm2 { get; set; }
    public int Orificios { get; set; }
    public double Minutos { get; set; }

    // ---- costos por pieza ----

    /// <summary>Desgaste de la broca de desbaste: área × caras / vida × costo.</summary>
    public decimal DesgasteBrocaDesbaste { get; set; }

    /// <summary>Brocas de perforación: orificios / vida × costo.</summary>
    public decimal BrocasPerforacion { get; set; }

    /// <summary>Amortización de la máquina: minutos × costo / (vida en horas × 60).</summary>
    public decimal AmortizacionMaquina { get; set; }

    /// <summary>Solo brocas (desbaste + perforación): lo que se descuenta antes de mandar al fondo de la máquina.</summary>
    public decimal Consumibles => DesgasteBrocaDesbaste + BrocasPerforacion;

    public decimal CostoTotal { get; set; }

    // ---- precios por pieza ----

    /// <summary>Costo × (1 + margen mínimo).</summary>
    public decimal PrecioMinimo { get; set; }

    /// <summary>Precio de la tabla de tarifas (ya multiplicado por el factor de doble cara).</summary>
    public decimal PrecioTarifa { get; set; }

    /// <summary>Qué tarifa se aplicó, p. ej. "10×5 cm" o "proporcional por área (10×15 cm)".</summary>
    public string TarifaAplicada { get; set; } = "";

    /// <summary>max(tarifa, mínimo) redondeado hacia arriba a múltiplo de $5.</summary>
    public decimal PrecioSugerido { get; set; }

    /// <summary>Margen sobre el costo del precio sugerido (%).</summary>
    public decimal MargenPct { get; set; }

    // ---- total ----

    /// <summary>Baquelita: se cobra aparte, no entra al margen.</summary>
    public decimal Baquelita { get; set; }

    public decimal Total { get; set; }

    /// <summary>Margen sobre el costo (%) si se cobra <paramref name="precioPorPieza"/> por pieza. 0 si el costo es 0.</summary>
    public decimal MargenPara(decimal precioPorPieza) =>
        CostoTotal <= 0 ? 0 : Math.Round((precioPorPieza - CostoTotal) / CostoTotal * 100m, 1);

    /// <summary>Total si se cobra <paramref name="precioPorPieza"/> por pieza (más la baquelita).</summary>
    public decimal TotalPara(decimal precioPorPieza) => precioPorPieza * Cantidad + Baquelita;

    /// <summary>¿Ese precio respeta el margen mínimo?</summary>
    public bool RespetaMinimo(decimal precioPorPieza) => precioPorPieza >= PrecioMinimo;
}

/// <summary>Calcula el precio de una placa a partir de su análisis y de los números del taller.</summary>
public static class Cotizador
{
    /// <summary>Los precios sugeridos se redondean hacia arriba a múltiplos de esto.</summary>
    public const decimal Redondeo = 5m;

    public static Cotizacion Cotizar(Analisis a, ConfiguracionProduccion cfg, int cantidad = 1, decimal baquelita = 0)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(cfg);
        if (cantidad < 1) throw new ArgumentOutOfRangeException(nameof(cantidad), "La cantidad debe ser al menos 1.");
        if (baquelita < 0) throw new ArgumentOutOfRangeException(nameof(baquelita), "La baquelita no puede ser negativa.");

        int caras = Math.Clamp(a.Caras, 1, 2);
        var c = new Cotizacion
        {
            Cantidad = cantidad,
            Caras = caras,
            AreaCm2 = a.AreaCm2,
            Orificios = a.TotalBarrenos,
            Minutos = a.MinutosEstimados,
            Baquelita = baquelita,
        };

        c.DesgasteBrocaDesbaste = cfg.VidaBrocaDesbasteCm2 <= 0 ? 0
            : (decimal)(a.AreaCm2 * caras / cfg.VidaBrocaDesbasteCm2) * cfg.CostoBrocaDesbaste;
        c.BrocasPerforacion = cfg.VidaBrocaPerforacionOrificios <= 0 ? 0
            : (decimal)(a.TotalBarrenos / cfg.VidaBrocaPerforacionOrificios) * cfg.CostoBrocaPerforacion;
        c.AmortizacionMaquina = cfg.VidaUtilMaquinaHoras <= 0 ? 0
            : (decimal)a.MinutosEstimados * cfg.CostoMaquina / (decimal)(cfg.VidaUtilMaquinaHoras * 60);
        c.CostoTotal = c.DesgasteBrocaDesbaste + c.BrocasPerforacion + c.AmortizacionMaquina;
        c.PrecioMinimo = c.CostoTotal * (1 + cfg.MargenMinimoPct / 100m);

        var (precioTabla, nombre) = PrecioPorMedida(a.AnchoMm / 10.0, a.AltoMm / 10.0, cfg);
        c.PrecioTarifa = caras == 2 ? precioTabla * cfg.FactorDobleCara : precioTabla;
        c.TarifaAplicada = caras == 2 ? $"{nombre} × {Formato.Num((double)cfg.FactorDobleCara)} (dos caras)" : nombre;

        c.PrecioSugerido = RedondearArriba(Math.Max(c.PrecioTarifa, c.PrecioMinimo));
        c.MargenPct = c.MargenPara(c.PrecioSugerido);
        c.Total = c.TotalPara(c.PrecioSugerido);
        return c;
    }

    /// <summary>
    /// Precio de tabla (una cara) para una placa de esas medidas: la tarifa más barata en la que cabe en
    /// cualquier orientación; si no cabe en ninguna, proporcional por área al $/cm² de la tarifa más grande.
    /// </summary>
    public static (decimal Precio, string Nombre) PrecioPorMedida(double anchoCm, double altoCm, ConfiguracionProduccion cfg)
    {
        var tarifas = cfg.Tarifas?.Where(t => t.AnchoCm > 0 && t.AltoCm > 0).ToList() ?? new();
        if (tarifas.Count == 0) return (0m, "sin tarifas");
        var cabe = tarifas.Where(t => t.Cabe(anchoCm, altoCm)).OrderBy(t => t.Precio).FirstOrDefault();
        if (cabe != null) return (cabe.Precio, cabe.Nombre);
        var grande = tarifas.OrderByDescending(t => t.AreaCm2).ThenByDescending(t => t.Precio).First();
        decimal porCm2 = grande.Precio / (decimal)grande.AreaCm2;
        return (porCm2 * (decimal)(anchoCm * altoCm), $"proporcional por área (base {grande.Nombre})");
    }

    /// <summary>Redondea hacia arriba al múltiplo de $5.</summary>
    public static decimal RedondearArriba(decimal precio) =>
        precio <= 0 ? 0 : Math.Ceiling(precio / Redondeo) * Redondeo;
}
