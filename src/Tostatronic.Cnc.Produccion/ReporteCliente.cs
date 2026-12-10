using System.Text;

namespace Tostatronic.Cnc.Produccion;

/// <summary>
/// Textos del análisis para mandar al cliente (WhatsApp o correo): texto plano, sin códigos internos ni
/// hallazgos de tipo Info; solo el veredicto, los errores y los avisos con cómo resolverlos.
/// </summary>
public static class ReporteCliente
{
    /// <summary>Reporte listo para copiar y pegar.</summary>
    public static string Texto(Analisis a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var sb = new StringBuilder();
        string placa = a.Placa.Length > 0 ? a.Placa : Path.GetFileNameWithoutExtension(a.Origen);
        sb.AppendLine($"Revisión de tu placa \"{placa}\"");
        sb.AppendLine($"Resultado: {VeredictoTexto.Legible(a.Veredicto).ToUpperInvariant()}");
        if (a.Legible)
            sb.AppendLine($"Medida: {Formato.Num(a.AnchoMm, "0.0")} × {Formato.Num(a.AltoMm, "0.0")} mm · " +
                          (a.Caras == 2 ? "dos caras" : "una cara"));

        var errores = a.Errores.ToList();
        var avisos = a.Avisos.ToList();
        if (errores.Count == 0 && avisos.Count == 0)
        {
            sb.AppendLine();
            sb.AppendLine("Todo en orden: la placa se puede fabricar tal como está.");
        }
        Seccion(sb, "ERRORES (hay que corregirlos para poder fabricarla):", errores);
        Seccion(sb, "AVISOS (se puede fabricar, pero conviene revisarlos):", avisos);
        sb.AppendLine();
        sb.Append("— Tostatronic");
        return sb.ToString();
    }

    private static void Seccion(StringBuilder sb, string titulo, List<Hallazgo> lista)
    {
        if (lista.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine(titulo);
        for (int i = 0; i < lista.Count; i++)
        {
            sb.AppendLine($"{i + 1}. {lista[i].Mensaje}");
            if (!string.IsNullOrWhiteSpace(lista[i].ComoResolver))
                sb.AppendLine($"   Cómo resolver: {lista[i].ComoResolver}");
        }
    }

    /// <summary>Brocas reales de la placa: "0.9 mm × 10, 1.0 mm × 2" (o "sin barrenos").</summary>
    public static string Brocas(Analisis a)
    {
        ArgumentNullException.ThrowIfNull(a);
        return a.Barrenos.Count == 0
            ? "sin barrenos"
            : string.Join(", ", a.Barrenos.Select(b => b.DiametroMm > 0
                ? $"{Formato.Num(b.DiametroMm, "0.0##")} mm × {b.Cantidad}"
                : $"diámetro desconocido × {b.Cantidad}")); // programas ya hechos que no dicen su broca
    }
}
