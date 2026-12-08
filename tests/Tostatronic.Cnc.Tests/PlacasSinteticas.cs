using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Tostatronic.Cnc.Tests;

/// <summary>Gerbers y Excellon de juguete para las pruebas de producción (mm, formato 3.4).</summary>
internal static class PlacasSinteticas
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string C(double mm) => ((long)Math.Round(mm * 10000)).ToString(Inv);

    public static string Gerber(params string[] cuerpo) =>
        "%FSLAX34Y34*%\n%MOMM*%\n" + string.Join("\n", cuerpo) + "\nM02*\n";

    /// <summary>Apertura circular.</summary>
    public static string Ap(int d, double diam) => $"%ADD{d}C,{diam.ToString("0.0###", Inv)}*%";

    /// <summary>Apertura rectangular.</summary>
    public static string ApR(int d, double w, double h) => $"%ADD{d}R,{w.ToString("0.0###", Inv)}X{h.ToString("0.0###", Inv)}*%";

    public static string Usar(int d) => $"D{d}*";

    public static string Pad(double x, double y) => $"X{C(x)}Y{C(y)}D03*";

    public static string Linea(double x1, double y1, double x2, double y2) =>
        $"X{C(x1)}Y{C(y1)}D02*\nX{C(x2)}Y{C(y2)}D01*";

    public static string Contorno(double w, double h) => Gerber(
        Ap(10, 0.1), Usar(10),
        "X0Y0D02*", $"X{C(w)}Y0D01*", $"X{C(w)}Y{C(h)}D01*", $"X0Y{C(h)}D01*", "X0Y0D01*");

    public static string Taladro(params (double Diam, double X, double Y)[] barrenos)
    {
        var sb = new StringBuilder("M48\nMETRIC,LZ\n");
        var diams = barrenos.Select(b => b.Diam).Distinct().ToList();
        for (int i = 0; i < diams.Count; i++) sb.Append($"T{i + 1:00}C{diams[i].ToString("0.000", Inv)}\n");
        sb.Append("%\n");
        for (int i = 0; i < diams.Count; i++)
        {
            sb.Append($"T{i + 1:00}\n");
            foreach (var b in barrenos.Where(b => b.Diam == diams[i]))
                sb.Append($"X{b.X.ToString("0.000", Inv)}Y{b.Y.ToString("0.000", Inv)}\n");
        }
        sb.Append("M30\n");
        return sb.ToString();
    }

    /// <summary>Placa de 40×30 mm, una cara, limpia: tres pads de 1.8 con barreno de 0.9/1.0 y una pista de 0.8.</summary>
    public static (string, string)[] PlacaLimpia() => new[]
    {
        ("Gerber_BottomLayer.GBL", Gerber(Ap(10, 1.8), Ap(11, 0.8), Usar(10), Pad(5, 5), Pad(20, 5), Pad(35, 25),
                                          Usar(11), Linea(5, 5, 20, 5))),
        ("Gerber_BoardOutlineLayer.GKO", Contorno(40, 30)),
        ("Drill_PTH_Through.DRL", Taladro((0.9, 5, 5), (0.9, 20, 5), (1.0, 35, 25))),
    };

    /// <summary>Placa limpia con capas extra en la cara inferior.</summary>
    public static (string, string)[] PlacaCon(params string[] extraInferior)
    {
        var cuerpo = new List<string> { Ap(10, 1.8), Ap(11, 0.8), Usar(10), Pad(5, 5), Pad(20, 5), Pad(35, 25), Usar(11), Linea(5, 5, 20, 5) };
        cuerpo.AddRange(extraInferior);
        return new[]
        {
            ("Gerber_BottomLayer.GBL", Gerber(cuerpo.ToArray())),
            ("Gerber_BoardOutlineLayer.GKO", Contorno(40, 30)),
            ("Drill_PTH_Through.DRL", Taladro((0.9, 5, 5), (0.9, 20, 5), (1.0, 35, 25))),
        };
    }

    /// <summary>Escribe un ZIP temporal "Gerber_PlacaPrueba.zip" (en su propia carpeta) y regresa su ruta.</summary>
    public static string Zip(params (string Name, string Content)[] files)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"prod_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "Gerber_PlacaPrueba.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(content);
        }
        return path;
    }

    public static void Borrar(string zip)
    {
        try { Directory.Delete(Path.GetDirectoryName(zip)!, recursive: true); }
        catch (IOException) { }
    }
}
