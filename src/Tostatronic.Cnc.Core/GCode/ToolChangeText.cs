namespace Tostatronic.Cnc.Core.GCode;

/// <summary>
/// Texto del cambio de herramienta para el aviso al usuario: el comentario
/// "( CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos )" que el generador de PCB pone justo
/// antes del M6. El parser quita los comentarios, así que se busca en las líneas crudas.
/// </summary>
public static class ToolChangeText
{
    /// <summary>Marca que identifica el comentario (solo ASCII, como todo comentario de G-code).</summary>
    public const string Marker = "CAMBIO DE HERRAMIENTA";

    /// <summary>
    /// El comentario de cambio de herramienta en la línea <paramref name="sourceIndex"/> (base 0) o en
    /// las 4 anteriores, sin paréntesis; null si no hay.
    /// </summary>
    public static string? Describe(GCodeProgram program, int sourceIndex)
    {
        var raw = program.RawLines;
        if (raw.Count == 0) return null;
        int from = Math.Min(sourceIndex, raw.Count - 1);
        for (int i = from; i >= 0 && i >= sourceIndex - 4; i--)
        {
            string s = raw[i];
            int open = s.IndexOf('(');
            while (open >= 0)
            {
                int close = s.IndexOf(')', open + 1);
                string inner = close < 0 ? s[(open + 1)..] : s[(open + 1)..close];
                if (inner.Contains(Marker, StringComparison.OrdinalIgnoreCase))
                    return inner.Trim();
                if (close < 0) break;
                open = s.IndexOf('(', close + 1);
            }
        }
        return null;
    }
}
