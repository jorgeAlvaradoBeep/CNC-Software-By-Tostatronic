using Clipper2Lib;
using Tostatronic.Cnc.Cam.Geometry;

namespace Tostatronic.Cnc.Produccion;

/// <summary>Un tramo de cobre más delgado que el mínimo (coordenadas de DISEÑO, mm).</summary>
public sealed record TramoDelgado(double X, double Y, double AnchoEstimadoMm, double LargoMm);

/// <summary>
/// Busca cobre más delgado que un ancho mínimo con una apertura morfológica: encoger el cobre w/2 y volver
/// a crecerlo w/2 (esquinas redondas) borra todo lo más angosto que w; la diferencia con el original son
/// esos tramos. Para no reportar redondeos de esquinas de pads ni ruido del redondeo, solo cuentan los
/// restos alargados (largo ≥ <see cref="LargoMinimoMm"/>) con área apreciable.
/// </summary>
public static class DetectorPistasDelgadas
{
    /// <summary>Tolerancia (mm) que se resta al mínimo: una pista de exactamente el mínimo NO se reporta.</summary>
    public const double ToleranciaMm = 0.03;

    /// <summary>Largo mínimo (mm) de un resto para considerarlo pista y no una esquina.</summary>
    public const double LargoMinimoMm = 1.0;

    /// <summary>Área mínima (mm²) de un resto.</summary>
    public const double AreaMinimaMm2 = 0.08;

    public static List<TramoDelgado> Buscar(Paths64? cobre, double anchoMinimoMm)
    {
        var tramos = new List<TramoDelgado>();
        if (cobre is not { Count: > 0 } || anchoMinimoMm <= ToleranciaMm) return tramos;

        double r = (anchoMinimoMm - ToleranciaMm) / 2;
        var unido = Geo.Union(cobre);
        var abierto = Geo.Offset(Geo.Offset(unido, -r), r);
        var resto = Geo.Difference(unido, abierto);
        double s2 = Geo.Scale * Geo.Scale;

        foreach (var p in resto)
        {
            if (p.Count < 3 || !Clipper.IsPositive(p)) continue;
            double area = Math.Abs(Clipper.Area(p)) / s2;
            if (area < AreaMinimaMm2) continue;
            double perimetro = 0;
            for (int i = 0; i < p.Count; i++)
            {
                var a = p[i];
                var b = p[(i + 1) % p.Count];
                perimetro += double.Hypot(b.X - a.X, b.Y - a.Y) / Geo.Scale;
            }
            double largo = perimetro / 2;
            if (largo < LargoMinimoMm) continue;
            double ancho = area / largo;
            if (ancho >= anchoMinimoMm - ToleranciaMm) continue;
            var bb = Clipper.GetBounds(new Paths64 { p });
            tramos.Add(new TramoDelgado(Geo.Mm((bb.left + bb.right) / 2), Geo.Mm((bb.top + bb.bottom) / 2), ancho, largo));
        }
        return tramos.OrderBy(t => t.AnchoEstimadoMm).ToList();
    }
}
