namespace Tostatronic.Cnc.Produccion;

/// <summary>Cómo se clasificó un aviso de texto libre del motor CAM.</summary>
public sealed record AvisoClasificado(string Codigo, Severidad Severidad, string ComoResolver);

/// <summary>
/// El motor CAM (BoardLoader, ExcellonParser, CamGenerator) reporta sus avisos como texto libre. Este es el
/// ÚNICO lugar donde esos textos se reconocen y se convierten en un código estable. Cada patrón tiene una
/// prueba contra el texto real que produce el motor: si alguien cambia el texto, la prueba falla. Lo que no
/// se reconoce queda como Aviso "MOTOR" con el texto original (nunca se pierde).
/// </summary>
public static class ClasificadorAvisosMotor
{
    public const string Desconocido = "MOTOR";

    private sealed record Regla(string Codigo, Severidad Severidad, string[] Contiene, string ComoResolver);

    // el orden importa: gana la primera regla cuyos fragmentos aparecen TODOS en el texto
    private static readonly Regla[] Reglas =
    {
        new("NO_CABE", Severidad.Error, new[] { "NO cabe en el recorrido" },
            "Reduce la placa en el CAD o pártela en dos."),
        new("REDES_PEGADAS", Severidad.Error, new[] { "redes más cercanas que el ancho efectivo" },
            "Sube la separación a ≥ 0.40 mm en el CAD y vuelve a exportar."),
        new("DOS_CARAS", Severidad.Aviso, new[] { "Placa de DOS capas" },
            "Cuesta el doble, o se puede pasar a una cara con puentes de alambre."),
        new("SIN_BARRENOS", Severidad.Aviso, new[] { "No se encontró archivo de barrenos" },
            "Exporta también el archivo de taladro (Excellon .DRL / PTH.drl) desde el CAD."),
        new("SIN_CONTORNO", Severidad.Aviso, new[] { "No se encontró la capa de contorno" },
            "Exporta la capa de contorno (Edge_Cuts / BoardOutline / Mechanical) para que la medida sea la real."),
        new("CONTORNO_ABIERTO", Severidad.Aviso, new[] { "contorno de la placa tiene tramos abiertos" },
            "Cierra el contorno en el CAD (que la línea del borde no tenga huecos) y vuelve a exportar."),
        new("COBRE_SUELTO", Severidad.Aviso, new[] { "Cobre suelto FUERA de la placa" },
            "Borra en el CAD el cobre olvidado fuera de la placa."),
        new("COBRE_FUERA_CONTORNO", Severidad.Aviso, new[] { "cobre que se sale del contorno" },
            "Mueve las pistas o pads hacia adentro del contorno, o agranda el contorno."),
        new("BARRENO_SIN_COBRE", Severidad.Aviso, new[] { "caen fuera del cobre de la cara a fresar" },
            "Si son barrenos de montaje está bien; si no, revisa que las capas estén alineadas."),
        new("ANILLO_DELGADO", Severidad.Aviso, new[] { "con anillo de cobre menor a" },
            "Agranda los pads (anillo ≥ 0.25 mm alrededor del barreno) o usa broca más chica."),
        new("RANURA", Severidad.Aviso, new[] { "archivo de taladro trae trazos" },
            "La máquina solo taladra: las ranuras se abren a mano (lima o varios barrenos)."),
        new("RANURA", Severidad.Aviso, new[] { "Slot G85" },
            "La máquina solo taladra: las ranuras se abren a mano (lima o varios barrenos)."),
        new("CAPA_ILEGIBLE", Severidad.Aviso, new[] { "NO es un archivo Gerber" },
            "Vuelve a exportar esa capa como Gerber RS-274X desde el CAD."),
        new("CAPA_ILEGIBLE", Severidad.Aviso, new[] { "el Gerber está dañado" },
            "Vuelve a exportar esa capa como Gerber RS-274X desde el CAD."),
        new("CARA_SIN_PISTAS", Severidad.Aviso, new[] { "solo trae pads, sin pistas" },
            "Revisa qué cara se va a fresar: las pistas están en la otra."),
    };

    /// <summary>Clasifica un aviso del motor; si no se reconoce regresa el código <see cref="Desconocido"/>.</summary>
    public static AvisoClasificado Clasificar(string texto)
    {
        foreach (var r in Reglas)
            if (r.Contiene.All(f => texto.Contains(f, StringComparison.Ordinal)))
                return new AvisoClasificado(r.Codigo, r.Severidad, r.ComoResolver);
        return new AvisoClasificado(Desconocido, Severidad.Aviso, "Revisa el aviso en el reporte del motor.");
    }

    /// <summary>Códigos que el clasificador conoce (para pruebas y para la interfaz).</summary>
    public static IReadOnlyList<string> Codigos => Reglas.Select(r => r.Codigo).Distinct().ToList();
}
