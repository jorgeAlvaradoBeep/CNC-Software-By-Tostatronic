namespace Tostatronic.Cnc.Produccion;

/// <summary>Cómo va el taller: dinero, fondo para reponer la máquina, trabajos y desgaste de brocas.</summary>
public sealed class ResumenFinanciero
{
    // ---- dinero ----

    /// <summary>Cobrado en trabajos pagados: precio final × cantidad + baquelita.</summary>
    public decimal Ingresos { get; set; }

    /// <summary>Brocas que se estima que gastaron los trabajos pagados.</summary>
    public decimal ConsumiblesEstimados { get; set; }

    /// <summary>Suma de los gastos registrados a mano.</summary>
    public decimal GastosRegistrados { get; set; }

    /// <summary>Ingresos − gastos registrados (flujo real de dinero).</summary>
    public decimal Utilidad { get; set; }

    // ---- fondo de máquina ----

    /// <summary>Σ sobre trabajos pagados de (precio × cantidad − consumibles) × % al fondo.</summary>
    public decimal FondoAcumulado { get; set; }

    /// <summary>Meta: lo que cuesta una máquina nueva.</summary>
    public decimal FondoMeta { get; set; }

    /// <summary>Avance del fondo (%), puede pasar de 100.</summary>
    public decimal FondoPorcentaje { get; set; }

    public decimal FondoFaltante { get; set; }

    /// <summary>Promedio que aporta al fondo cada trabajo pagado.</summary>
    public decimal AportePromedioPorTrabajo { get; set; }

    /// <summary>Cuántos trabajos más (al promedio actual) faltan para la meta; null si aún no hay trabajos pagados.</summary>
    public int? TrabajosFaltantesEstimados { get; set; }

    // ---- trabajos ----

    public Dictionary<EstadoTrabajo, int> TrabajosPorEstado { get; set; } = new();
    public int TrabajosPagados { get; set; }
    public int TrabajosPorCobrar { get; set; }

    // ---- desgaste ----

    /// <summary>cm² fresados (área × caras × cantidad) desde el último cambio de broca de desbaste.</summary>
    public double Cm2DesdeCambioDesbaste { get; set; }
    public double VidaUsadaDesbastePct { get; set; }
    public DateTime? UltimoCambioDesbaste { get; set; }

    /// <summary>Orificios (× cantidad) desde el último cambio de broca de perforación.</summary>
    public int OrificiosDesdeCambioPerforacion { get; set; }
    public double VidaUsadaPerforacionPct { get; set; }
    public DateTime? UltimoCambioPerforacion { get; set; }
}
