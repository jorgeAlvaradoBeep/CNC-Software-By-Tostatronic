using System.Text.Json.Serialization;
using Tostatronic.Cnc.Cam.Board;

namespace Tostatronic.Cnc.Produccion;

/// <summary>Qué tan grave es un hallazgo.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Severidad
{
    /// <summary>Solo para saber; no cambia el veredicto.</summary>
    Info,
    /// <summary>Se puede fabricar, pero hay que revisarlo.</summary>
    Aviso,
    /// <summary>Así no se puede fabricar.</summary>
    Error,
}

/// <summary>Resultado de la validación de manufacturabilidad.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Veredicto
{
    Fabricable,
    FabricableConAvisos,
    /// <summary>Hay al menos un hallazgo de severidad Error.</summary>
    NoFabricable,
}

/// <summary>
/// Un problema (o dato) encontrado al revisar la placa. <see cref="Codigo"/> es estable (MAYÚSCULAS) para
/// que la interfaz o un script lo reconozcan; mensaje y cómo resolver van en español para el taller.
/// X/Y, si vienen, son coordenadas de la CNC (mm) del primer lugar donde ocurre.
/// </summary>
public sealed class Hallazgo
{
    public Severidad Severidad { get; set; }
    public string Codigo { get; set; } = "";
    public string Mensaje { get; set; } = "";
    public string ComoResolver { get; set; } = "";
    public double? X { get; set; }
    public double? Y { get; set; }

    public Hallazgo() { }

    public Hallazgo(Severidad severidad, string codigo, string mensaje, string comoResolver = "", double? x = null, double? y = null)
    {
        Severidad = severidad;
        Codigo = codigo;
        Mensaje = mensaje;
        ComoResolver = comoResolver;
        X = x;
        Y = y;
    }

    public override string ToString() => $"[{Severidad}] {Codigo}: {Mensaje}";
}

/// <summary>Cuántos barrenos hay de un diámetro (el diámetro real del archivo de taladro).</summary>
public sealed record BarrenosDiametro(double DiametroMm, int Cantidad);

/// <summary>Un programa .nc generado, con la herramienta que usa.</summary>
public sealed class ArchivoGenerado
{
    public string Nombre { get; set; } = "";
    public string Contenido { get; set; } = "";

    /// <summary>Herramienta legible: "V-bit", "broca 0.8 mm", "fresa contorno".</summary>
    public string Herramienta { get; set; } = "";

    /// <summary>true = no es necesario para terminar el trabajo (el contorno: no se cobra y a veces se corta a mano).</summary>
    public bool Opcional { get; set; }
}

/// <summary>Lo generado para una cara: programas en orden de uso y el reporte de validación del motor.</summary>
public sealed class CaraGenerada
{
    public BoardFace Cara { get; set; }
    public List<ArchivoGenerado> Archivos { get; set; } = new();
    public string NombreReporte { get; set; } = "";
    public string Reporte { get; set; } = "";

    /// <summary>"inferior" / "superior".</summary>
    public string NombreCara => Cara == BoardFace.Bottom ? "inferior" : "superior";
}

/// <summary>Desglose del tiempo estimado de máquina (minutos).</summary>
public sealed class TiempoEstimado
{
    public double Aislamiento { get; set; }
    public double Barrenos { get; set; }
    public double CambiosHerramienta { get; set; }
    public double Total => Aislamiento + Barrenos + CambiosHerramienta;
}

/// <summary>Todo lo que se sabe de una placa antes de fabricarla: medidas, barrenos, tiempo, hallazgos y programas.</summary>
public sealed class Analisis
{
    /// <summary>Ruta del ZIP o carpeta analizada.</summary>
    public string Origen { get; set; } = "";

    /// <summary>¿Se pudo leer la placa? Si es false, hay un Error NO_LEGIBLE y lo demás viene vacío.</summary>
    public bool Legible { get; set; }

    public string Placa { get; set; } = "";

    /// <summary>CAD de origen: "EasyEDA", "Altium Designer", "KiCad" o "desconocido".</summary>
    public string Cad { get; set; } = "";

    /// <summary>Medidas como va sobre la máquina (ya girada si <see cref="Girada"/>).</summary>
    public double AnchoMm { get; set; }
    public double AltoMm { get; set; }
    public bool Girada { get; set; }
    public bool Cabe { get; set; }

    /// <summary>Caras a fresar (1 o 2).</summary>
    public int Caras { get; set; } = 1;

    /// <summary>Barrenos por diámetro real, de menor a mayor.</summary>
    public List<BarrenosDiametro> Barrenos { get; set; } = new();
    public int TotalBarrenos { get; set; }

    /// <summary>Largo de corte de aislamiento (suma de caras), mm.</summary>
    public double AislamientoMm { get; set; }

    /// <summary>Anillos de aislamiento (suma de caras); cada uno es una bajada de la herramienta.</summary>
    public int Anillos { get; set; }

    public TiempoEstimado Tiempo { get; set; } = new();
    public double MinutosEstimados => Tiempo.Total;

    public List<Hallazgo> Hallazgos { get; set; } = new();

    /// <summary>Programas por cara (una entrada por cara fresada).</summary>
    public List<CaraGenerada> CarasGeneradas { get; set; } = new();

    public double AreaCm2 => AnchoMm * AltoMm / 100.0;

    public Veredicto Veredicto =>
        Hallazgos.Any(h => h.Severidad == Severidad.Error) ? Veredicto.NoFabricable
        : Hallazgos.Any(h => h.Severidad == Severidad.Aviso) ? Veredicto.FabricableConAvisos
        : Veredicto.Fabricable;

    public IEnumerable<Hallazgo> Errores => Hallazgos.Where(h => h.Severidad == Severidad.Error);
    public IEnumerable<Hallazgo> Avisos => Hallazgos.Where(h => h.Severidad == Severidad.Aviso);

    public bool Tiene(string codigo) => Hallazgos.Any(h => h.Codigo == codigo);
}

/// <summary>Textos del veredicto para mostrar.</summary>
public static class VeredictoTexto
{
    public static string Legible(Veredicto v) => v switch
    {
        Veredicto.Fabricable => "Fabricable",
        Veredicto.FabricableConAvisos => "Fabricable con avisos",
        _ => "NO fabricable",
    };
}
