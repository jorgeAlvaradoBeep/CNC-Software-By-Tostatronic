using System.Globalization;
using System.Text;
using Clipper2Lib;
using Tostatronic.Cnc.Cam.Board;

namespace Tostatronic.Cnc.Cam.Jobs;

/// <summary>
/// Emite el G-code con el mismo formato que pcb_cnc.py (GRBL, mm, 3 decimales): encabezado
/// con comentarios, G21 G90 G17 G94, Z de traslado, M3 S + G4 P3, cortes con bajada a F de
/// plunge y avance en el primer tramo, y cierre con M5 / X0 Y0 / M2.
/// </summary>
internal static class GCodeEmitter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static string N(double v) => v.ToString("0.000", Inv);

    private static void Header(StringBuilder g, CamResult r, string title, IEnumerable<string> extra, CamPreset p)
    {
        g.AppendLine($"( {r.BoardName} - {title} )");
        g.AppendLine(r.OriginNote != null ? $"( {r.OriginNote} )"
            : r.Face == BoardFace.Bottom
                ? "( mm, GRBL. X0 Y0 = esquina inf-izq vista desde el cobre. Z0 = cobre )"
                : "( mm, GRBL. X0 Y0 = esquina inf-izq de la placa, cara superior. Z0 = cobre )");
        if (r.Rotated)
            g.AppendLine($"( Placa girada 90 grados: {r.WidthMm.ToString("0.0", Inv)} mm en X por {r.HeightMm.ToString("0.0", Inv)} mm en Y )");
        foreach (var e in extra)
            g.AppendLine($"( {e} )");
        foreach (var note in r.HeaderNotes)
            g.AppendLine($"( {note} )");
        g.AppendLine("G21 G90 G17 G94");
        g.AppendLine($"G0 Z{N(p.TravelZMm)}");
        g.AppendLine($"M3 S{p.SpindleRpm}");
        g.AppendLine("G4 P3");
    }

    private static void Footer(StringBuilder g, CamPreset p)
    {
        g.AppendLine($"G0 Z{N(p.TravelZMm)}");
        g.AppendLine("M5");
        g.AppendLine("G0 X0 Y0");
        g.AppendLine("M2");
    }

    /// <summary>Corte de un anillo cerrado (sin punto repetido): baja, lo recorre y cierra.</summary>
    private static void CutRing(StringBuilder g, IReadOnlyList<PointD> ring, double z, int feed, CamPreset p)
    {
        g.AppendLine($"G0 Z{N(p.SafeZMm)}");
        g.AppendLine($"G0 X{N(ring[0].x)} Y{N(ring[0].y)}");
        g.AppendLine($"G1 Z{N(z)} F{p.PlungeMmMin}");
        for (int i = 1; i <= ring.Count; i++)
        {
            var pt = ring[i % ring.Count]; // el último tramo regresa al inicio
            g.Append($"G1 X{N(pt.x)} Y{N(pt.y)}");
            g.AppendLine(i == 1 ? $" F{feed}" : "");
        }
    }

    private static string IsolationNote(CamPreset p) =>
        $"V-bit ancho efectivo {p.ToolMm.ToString("0.0##", Inv)} mm, prof {p.DepthMm.ToString("0.0##", Inv)} mm, " +
        $"{p.Passes} pasadas cada {p.StepMm.ToString("0.0##", Inv)} mm, {p.FeedMmMin} mm/min";

    private static double DrillDepth(CamPreset p) => -(p.BoardThicknessMm + 0.2);

    private static void IsolationBody(StringBuilder g, CamResult r, CamPreset p)
    {
        foreach (var ring in r.Isolation)
            CutRing(g, ring, -p.DepthMm, p.FeedMmMin, p);
    }

    private static void DrillBody(StringBuilder g, IReadOnlyList<PointD> pts, CamPreset p)
    {
        double zd = DrillDepth(p);
        foreach (var pt in pts)
        {
            g.AppendLine($"G0 X{N(pt.x)} Y{N(pt.y)}");
            g.AppendLine("G0 Z0.500");
            g.AppendLine($"G1 Z{N(zd)} F{p.DrillFeedMmMin}");
            g.AppendLine($"G0 Z{N(p.SafeZMm)}");
        }
    }

    public static string Isolation(CamResult r, CamPreset p)
    {
        var g = new StringBuilder();
        Header(g, r, "Aislamiento", new[] { IsolationNote(p) }, p);
        IsolationBody(g, r, p);
        Footer(g, p);
        return g.ToString();
    }

    public static string Drill(CamResult r, double bit, IReadOnlyList<PointD> pts, CamPreset p)
    {
        double zd = DrillDepth(p);
        var g = new StringBuilder();
        Header(g, r, $"Barrenos broca {CamGenerator.BitText(bit)} mm",
               new[] { $"{pts.Count} barrenos a {zd.ToString("0.0##", Inv)} mm" }, p);
        DrillBody(g, pts, p);
        Footer(g, p);
        return g.ToString();
    }

    /// <summary>
    /// Aislamiento y todos los grupos de barrenos (en el orden de <see cref="CamResult.DrillGroups"/>,
    /// diámetro ascendente) en UN archivo. Antes de cada broca: husillo apagado, Z de traslado, el
    /// comentario "( CAMBIO DE HERRAMIENTA: … )" que el controlador muestra en el aviso, "Tn M6"
    /// y M0 (este controlador pausa una sola vez; el M0 es para que también pause el programa de Wegstr), de nuevo Z de traslado y el husillo con su G4.
    /// </summary>
    public static string Combined(CamResult r, CamPreset p)
    {
        var tools = new List<string> { $"1 V-bit {p.ToolMm.ToString("0.0##", Inv)} mm" };
        int n = 2;
        foreach (var bit in r.DrillGroups.Keys)
            tools.Add($"{n++} broca {CamGenerator.BitText(bit)} mm");

        var g = new StringBuilder();
        var extra = new List<string> { "Herramientas: " + string.Join(", ", tools), IsolationNote(p) };
        if (r.DrillGroups.Count > 0)
        {
            extra.Add($"{r.DrillCount} barrenos a {DrillDepth(p).ToString("0.0##", Inv)} mm");
            extra.Add("En cada cambio de herramienta se para el husillo, Z sube y se espera");
        }
        Header(g, r, "Aislamiento y barrenos", extra, p);
        IsolationBody(g, r, p);

        int tool = 2;
        foreach (var (bit, pts) in r.DrillGroups)
        {
            g.AppendLine("M5");
            g.AppendLine($"G0 Z{N(p.TravelZMm)}");
            g.AppendLine($"( {Core.GCode.ToolChangeText.Marker}: broca {CamGenerator.BitText(bit)} mm - " +
                         $"{pts.Count} {(pts.Count == 1 ? "barreno" : "barrenos")} )");
            g.AppendLine($"T{tool} M6");
            // el M0 es para otros programas (el de Wegstr solo pausa en M0); este controlador no pausa
            // dos veces: con el cambio automático lo salta, y en modo manual es el que da el aviso
            g.AppendLine("M0");
            g.AppendLine($"G0 Z{N(p.TravelZMm)}");
            g.AppendLine($"M3 S{p.SpindleRpm}");
            g.AppendLine("G4 P3");
            DrillBody(g, pts, p);
            tool++;
        }
        Footer(g, p);
        return g.ToString();
    }

    public static string Contour(CamResult r, CamPreset p)
    {
        var g = new StringBuilder();
        Header(g, r, "Contorno", new[]
        {
            $"Fresa {p.ContourToolMm.ToString("0.0#", Inv)} mm por fuera, " +
            $"pasadas de {p.ContourStepMm.ToString("0.0##", Inv)} mm, sin pestanas",
        }, p);
        var ring = r.Contour;
        g.AppendLine($"G0 Z{N(p.SafeZMm)}");
        g.AppendLine($"G0 X{N(ring[0].x)} Y{N(ring[0].y)}");
        foreach (double z in r.ContourDepths)
        {
            g.AppendLine($"G1 Z{N(z)} F{p.PlungeMmMin}");
            for (int i = 1; i <= ring.Count; i++)
            {
                var pt = ring[i % ring.Count];
                g.AppendLine($"G1 X{N(pt.x)} Y{N(pt.y)} F{p.ContourFeedMmMin}");
            }
        }
        Footer(g, p);
        return g.ToString();
    }
}
