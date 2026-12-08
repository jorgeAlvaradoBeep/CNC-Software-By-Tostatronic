using System.Text.Json.Serialization;

namespace Tostatronic.Cnc.Produccion;

/// <summary>En qué va un trabajo.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EstadoTrabajo
{
    /// <summary>En la cola, esperando turno.</summary>
    Agendado,
    /// <summary>Ya se empezó a fresar.</summary>
    EnProceso,
    /// <summary>Terminado en la máquina, falta entregar.</summary>
    Manufacturado,
    Entregado,
    Cancelado,
}

/// <summary>Qué broca se cambió (para reiniciar su contador de desgaste).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TipoBroca
{
    /// <summary>V-bit de aislamiento.</summary>
    Desbaste,
    /// <summary>Brocas de barrenos.</summary>
    Perforacion,
}

/// <summary>Un programa .nc del trabajo, en orden de uso.</summary>
public sealed class ArchivoTrabajo
{
    public string Nombre { get; set; } = "";

    /// <summary>Ruta relativa a la carpeta del trabajo (p. ej. "cnc\placa_1_aislamiento.nc").</summary>
    public string RutaRelativa { get; set; } = "";

    /// <summary>"V-bit", "broca 0.8 mm", "fresa contorno".</summary>
    public string Herramienta { get; set; } = "";

    /// <summary>No hace falta para terminar el trabajo (el contorno, que no se cobra).</summary>
    public bool Opcional { get; set; }

    public bool Hecho { get; set; }
    public DateTime? FechaHecho { get; set; }
}

/// <summary>Un trabajo del taller: cliente, placa, cotización, cola y entrega.</summary>
public sealed class Trabajo
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>"T-0001": consecutivo, nunca se reutiliza.</summary>
    public string Folio { get; set; } = "";

    public string Cliente { get; set; } = "";

    /// <summary>10 dígitos, sin prefijo de país.</summary>
    public string Telefono { get; set; } = "";

    public string Placa { get; set; } = "";
    public string Cad { get; set; } = "";
    public double AnchoMm { get; set; }
    public double AltoMm { get; set; }
    public int Caras { get; set; } = 1;
    public int Cantidad { get; set; } = 1;
    public int Barrenos { get; set; }
    public double MinutosEstimados { get; set; }

    public DateTime FechaRegistro { get; set; } = DateTime.Now;
    public DateTime? FechaPromesa { get; set; }

    /// <summary>Posición en la cola (menor = antes).</summary>
    public int Orden { get; set; }

    public EstadoTrabajo Estado { get; set; } = EstadoTrabajo.Agendado;

    public Veredicto Veredicto { get; set; }
    public List<Hallazgo> Hallazgos { get; set; } = new();

    /// <summary>Cotización tal como se dio al registrar.</summary>
    public Cotizacion Cotizacion { get; set; } = new();

    /// <summary>Lo que realmente se cobra por pieza (por defecto, el sugerido).</summary>
    public decimal PrecioFinal { get; set; }

    /// <summary>Baquelita, cobrada aparte.</summary>
    public decimal Baquelita { get; set; }

    public bool Pagado { get; set; }
    public DateTime? FechaPagado { get; set; }
    public bool Notificado { get; set; }
    public DateTime? FechaNotificado { get; set; }
    public string Notas { get; set; } = "";

    /// <summary>
    /// Carpeta del trabajo ("T-0001 - placa"), con original\ y cnc\. Ruta completa de ESTA computadora: al
    /// servidor solo viaja el nombre ("T-0001 - placa") y cada computadora la resuelve bajo su carpeta de datos.
    /// </summary>
    public string Carpeta { get; set; } = "";

    /// <summary>Clave de la sucursal que registró el trabajo (modo servidor); vacío en modo local.</summary>
    public string Sucursal { get; set; } = "";

    public List<ArchivoTrabajo> Archivos { get; set; } = new();

    public DateTime? FechaInicio { get; set; }
    public DateTime? FechaManufacturado { get; set; }
    public DateTime? FechaEntregado { get; set; }
    public DateTime? FechaCancelado { get; set; }

    public double AreaCm2 => AnchoMm * AltoMm / 100.0;

    /// <summary>Lo que se le cobra al cliente: precio final × cantidad + baquelita.</summary>
    public decimal Total => PrecioFinal * Cantidad + Baquelita;

    /// <summary>Margen real sobre el costo con el precio final (%).</summary>
    public decimal MargenPct => Cotizacion.MargenPara(PrecioFinal);

    /// <summary>¿Sigue en la cola (agendado o en proceso)?</summary>
    public bool EnCola => Estado is EstadoTrabajo.Agendado or EstadoTrabajo.EnProceso;

    /// <summary>Ruta completa de un archivo del trabajo.</summary>
    public string RutaDe(ArchivoTrabajo archivo) => Path.Combine(Carpeta, archivo.RutaRelativa);

    /// <summary>¿Ya están hechos todos los programas obligatorios? (false si no hay ninguno).</summary>
    public bool ArchivosObligatoriosHechos =>
        Archivos.Any(f => !f.Opcional) && Archivos.Where(f => !f.Opcional).All(f => f.Hecho);

    /// <summary>El primer programa obligatorio que falta, en orden de uso (null si ya están todos).</summary>
    public ArchivoTrabajo? SiguientePendiente() => Archivos.FirstOrDefault(f => !f.Opcional && !f.Hecho);

    /// <summary>¿La fecha promesa ya pasó y el trabajo sigue en la cola?</summary>
    public bool PromesaVencida(DateTime hoy) => EnCola && FechaPromesa is { } f && f.Date < hoy.Date;

    public override string ToString() => $"{Folio} {Placa} ({Cliente})";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CategoriaGasto { Brocas, Baquelita, Maquina, Otro }

/// <summary>Un gasto real del taller (compra de brocas, baquelita, refacciones…).</summary>
public sealed class Gasto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Fecha { get; set; } = DateTime.Now;
    public string Concepto { get; set; } = "";
    public CategoriaGasto Categoria { get; set; } = CategoriaGasto.Otro;
    public decimal Monto { get; set; }
}

/// <summary>Resultado de marcar un programa como hecho a partir de su ruta.</summary>
public sealed record ArchivoMarcado(Trabajo Trabajo, ArchivoTrabajo Archivo, bool PasoAManufacturado);
