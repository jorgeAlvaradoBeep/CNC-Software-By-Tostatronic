using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Tostatronic.Cnc.Cam.Board;
using Tostatronic.Cnc.Core.GCode;

namespace Tostatronic.Cnc.Produccion;

/// <summary>
/// Trabajo a partir de una carpeta (o ZIP) que trae SOLO los programas de CNC ya hechos (.nc y parecidos),
/// sin Gerber: los programas se registran tal cual y de su recorrido se saca lo que hace falta para cotizar
/// (medida, barrenos y tiempo, con las mismas fórmulas que el análisis de Gerber). La placa no se puede
/// validar (separaciones, pistas delgadas…): el análisis siempre lleva el aviso SOLO_PROGRAMAS.
/// </summary>
internal static class AnalizadorProgramas
{
    private static readonly string[] Extensiones = { ".nc", ".ngc", ".gcode", ".gc", ".tap", ".cnc" };

    /// <summary>Avance supuesto cuando el programa corta sin haber dado F (mm/min).</summary>
    private const double AvancePorOmision = 100;

    private static readonly Regex BrocaRegex =
        new(@"broca\s+(\d+(?:[.,]\d+)?)\s*mm", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MmRegex =
        new(@"(\d+(?:[.,]\d+)?)\s*mm", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool EsPrograma(string nombre) =>
        Extensiones.Contains(Path.GetExtension(nombre).ToLowerInvariant());

    /// <summary>
    /// Los programas de la carpeta (solo su primer nivel) o del ZIP, si el origen trae programas y ningún Gerber
    /// de cobre; null si no es el caso (entonces se analiza como placa) o si no se pudo leer.
    /// </summary>
    public static List<(string Nombre, string Contenido)>? LeerSoloProgramas(string ruta)
    {
        ZipArchive? zip = null;
        try
        {
            List<(string Nombre, Func<string> Leer)> entradas;
            if (Directory.Exists(ruta))
                entradas = Directory.EnumerateFiles(ruta)
                    .Select(f => (Nombre: Path.GetFileName(f), Leer: (Func<string>)(() => File.ReadAllText(f))))
                    .ToList();
            else
            {
                zip = ZipFile.OpenRead(ruta);
                entradas = zip.Entries
                    .Where(e => e.Length > 0)
                    .Select(e => (Nombre: Path.GetFileName(e.FullName), Leer: (Func<string>)(() =>
                    {
                        using var r = new StreamReader(e.Open());
                        return r.ReadToEnd();
                    })))
                    .ToList();
            }
            if (!entradas.Any(e => EsPrograma(e.Nombre))) return null;
            // si además viene el cobre, es una placa normal (los .nc serán de una corrida anterior)
            if (entradas.Any(e => !EsPrograma(e.Nombre) &&
                                  BoardLoader.Classify(e.Nombre, e.Leer) is BoardLoader.FileKind.CopperTop or BoardLoader.FileKind.CopperBottom))
                return null;
            return entradas
                .Where(e => EsPrograma(e.Nombre))
                .GroupBy(e => e.Nombre, StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.First().Nombre, g.First().Leer()))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            return null; // que lo intente (y lo explique) el lector de placas
        }
        finally { zip?.Dispose(); }
    }

    /// <summary>Lo que hace un programa entre dos cambios de herramienta.</summary>
    private sealed class Seccion
    {
        public int Bajadas;
        public double CorteMm;
        public double MinutosCorte;
        public readonly List<(double X, double Y)> Hoyos = new();
        public double MinutosHoyos;
        public double? BrocaMm;
        public bool Trabaja => Bajadas > 0 || Hoyos.Count > 0 || CorteMm > 0;
    }

    private sealed class Limites
    {
        public double MinX, MinY, MaxX, MaxY; // arranca en el cero de trabajo
        public bool Hay;

        public void Punto(double x, double y)
        {
            Hay = true;
            MinX = Math.Min(MinX, x); MaxX = Math.Max(MaxX, x);
            MinY = Math.Min(MinY, y); MaxY = Math.Max(MaxY, y);
        }
    }

    public static Analisis Analizar(string ruta, IReadOnlyList<(string Nombre, string Contenido)> programas,
                                    ConfiguracionProduccion cfg, int? carasForzadas)
    {
        var a = new Analisis
        {
            Origen = ruta,
            Placa = NombrePlaca(ruta),
            Cad = "programas de CNC ya hechos",
            Caras = 1,
        };
        var h = a.Hallazgos;
        var lim = new Limites();
        var cara = new CaraGenerada { Cara = BoardFace.Bottom };
        var seccionesCobradas = new List<Seccion>();
        int leidos = 0;

        foreach (var (nombre, contenido) in programas.OrderBy(p => Orden(p.Nombre)).ThenBy(p => p.Nombre, StringComparer.OrdinalIgnoreCase))
        {
            bool contorno = EsContorno(nombre);
            var archivo = new ArchivoGenerado { Nombre = nombre, Contenido = contenido, Opcional = contorno };
            cara.Archivos.Add(archivo);

            List<Seccion> secciones;
            try { secciones = Medir(GCodeProgram.FromText(contenido, nombre), nombre, lim); }
            catch (Exception ex)
            {
                archivo.Herramienta = "no se pudo leer";
                h.Add(new Hallazgo(Severidad.Error, "PROGRAMA_INVALIDO",
                    $"El programa {nombre} no se pudo leer: {ex.Message}",
                    "Ábrelo en la ventana principal para ver el error, corrígelo o quítalo de la carpeta."));
                continue;
            }
            leidos++;
            var activas = secciones.Where(s => s.Trabaja).ToList();
            archivo.Herramienta = Herramienta(nombre, contorno, activas);
            if (!contorno) seccionesCobradas.AddRange(activas); // el contorno no se cobra ni cuenta en el tiempo
        }
        a.CarasGeneradas.Add(cara);

        if (leidos == 0)
        {
            h.Add(new Hallazgo(Severidad.Error, "NO_LEGIBLE",
                "La carpeta trae programas de CNC, pero ninguno se pudo leer.",
                "Revisa que sean G-code (.nc) que abra la ventana principal."));
            return Ordenado(a);
        }
        a.Legible = true;

        // ---- medida: lo que abarcan los cortes, contando desde el cero de trabajo ----
        a.AnchoMm = Math.Round(lim.MaxX - lim.MinX, 2);
        a.AltoMm = Math.Round(lim.MaxY - lim.MinY, 2);
        a.Cabe = a.AnchoMm <= cfg.RecorridoXMm + 0.01 && a.AltoMm <= cfg.RecorridoYMm + 0.01;

        // ---- barrenos ----
        a.TotalBarrenos = seccionesCobradas.Sum(s => s.Hoyos.Count);
        a.Barrenos = seccionesCobradas
            .Where(s => s.Hoyos.Count > 0)
            .GroupBy(s => Math.Round(s.BrocaMm ?? 0, 3))
            .OrderBy(g => g.Key)
            .Select(g => new BarrenosDiametro(g.Key, g.Sum(s => s.Hoyos.Count)))
            .ToList();

        // ---- tiempo (mismas fórmulas que AnalizadorFabricacion.EstimarTiempo) ----
        a.AislamientoMm = seccionesCobradas.Sum(s => s.CorteMm);
        a.Anillos = seccionesCobradas.Sum(s => s.Bajadas);
        a.Tiempo = new TiempoEstimado
        {
            Aislamiento = seccionesCobradas.Sum(s => s.MinutosCorte) + a.Anillos * cfg.SegundosPorBajadaAislamiento / 60.0,
            Barrenos = seccionesCobradas.Sum(s => s.MinutosHoyos) + a.TotalBarrenos * cfg.SegundosExtraPorBarreno / 60.0,
            CambiosHerramienta = Math.Max(0, seccionesCobradas.Count - 1) * cfg.SegundosPorCambioHerramienta / 60.0,
        };

        // ---- hallazgos ----
        h.Add(new Hallazgo(Severidad.Aviso, "SOLO_PROGRAMAS",
            $"La carpeta trae solo los programas de CNC ({cara.Archivos.Count}), sin los Gerber: se registran tal cual. " +
            "No se pudo revisar la placa (separaciones, pistas delgadas, brocas); la medida y el tiempo salen del recorrido de los programas.",
            "Revisa la medida y el precio antes de registrar. Si tienes el ZIP de fabricación, es mejor analizar ese."));

        if (!lim.Hay)
            h.Add(new Hallazgo(Severidad.Error, "SIN_CORTES",
                "Los programas no bajan de Z0 en ningún momento: no cortan nada.",
                "Revisa que sean los programas correctos y que Z0 sea la superficie del cobre."));
        else if (!a.Cabe)
            h.Add(new Hallazgo(Severidad.Error, "NO_CABE",
                $"Los programas recorren {Formato.Num(a.AnchoMm, "0.0")} × {Formato.Num(a.AltoMm, "0.0")} mm desde el cero y no caben en el " +
                $"recorrido de la máquina ({Formato.Num(cfg.RecorridoXMm, "0")} × {Formato.Num(cfg.RecorridoYMm, "0")} mm).",
                "Vuelve a generar los programas con la placa girada o más chica: un programa ya hecho no se puede girar aquí."));

        if (carasForzadas == 2)
            h.Add(new Hallazgo(Severidad.Info, "CARAS_FORZADAS",
                "Con solo programas el trabajo se cotiza a una cara (el asistente de dos caras necesita los Gerber). " +
                "Si es de dos caras, ajusta el precio final a mano.", ""));

        if (a.TotalBarrenos > 0)
            h.Add(new Hallazgo(Severidad.Info, "BROCAS", $"Barrenos: {ReporteCliente.Brocas(a)} ({a.TotalBarrenos} en total).", ""));

        return Ordenado(a);
    }

    /// <summary>Errores primero, luego avisos, luego info (estable dentro de cada grupo).</summary>
    private static Analisis Ordenado(Analisis a)
    {
        a.Hallazgos = a.Hallazgos.Select((x, i) => (x, i)).OrderByDescending(t => t.x.Severidad).ThenBy(t => t.i).Select(t => t.x).ToList();
        return a;
    }

    /// <summary>Recorre el programa y lo parte en secciones, una por herramienta (cada M6 empieza otra).</summary>
    private static List<Seccion> Medir(GCodeProgram prog, string nombre, Limites lim)
    {
        var cambios = prog.Lines.Where(l => l.Command == "M06").Select(l => l.SourceIndex).ToList();

        // avance vigente en cada línea
        var avance = new Dictionary<int, double>();
        double f = 0;
        foreach (var l in prog.Lines)
        {
            if (l.F is double v && v > 0) f = v;
            avance[l.SourceIndex] = f;
        }

        var secciones = Enumerable.Range(0, cambios.Count + 1).Select(_ => new Seccion()).ToList();
        var segs = ToolpathModel.Build(prog).Segments;
        int k = 0;
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            while (k < cambios.Count && cambios[k] < s.SourceIndex) k++;
            var sec = secciones[k];
            double fd = avance.TryGetValue(s.SourceIndex, out double fv) && fv > 0 ? fv : AvancePorOmision;

            if (s.IsPureZ)
            {
                if (!(s.Z1 < 0 && s.Z1 < s.Z0)) continue; // solo cuentan las bajadas dentro del material
                lim.Punto(s.X1, s.Y1);
                bool sigueCorte = i + 1 < segs.Count && !segs[i + 1].IsPureZ && !segs[i + 1].Rapid;
                if (sigueCorte)
                    sec.Bajadas++; // empieza un corte (un anillo de aislamiento)
                else
                {
                    // baja y vuelve a subir: un barreno (si repite el mismo punto es el mismo, taladrado por pasos)
                    if (sec.Hoyos.Count == 0 || sec.Hoyos[^1] != (s.X1, s.Y1)) sec.Hoyos.Add((s.X1, s.Y1));
                    if (!s.Rapid) sec.MinutosHoyos += (s.Z0 - s.Z1) / fd;
                }
            }
            else if (!s.Rapid)
            {
                double dx = s.X1 - s.X0, dy = s.Y1 - s.Y0, dz = s.Z1 - s.Z0;
                double largo = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                sec.CorteMm += largo;
                sec.MinutosCorte += largo / fd;
                if (Math.Min(s.Z0, s.Z1) < 0)
                {
                    lim.Punto(s.X0, s.Y0);
                    lim.Punto(s.X1, s.Y1);
                }
            }
        }

        // diámetro de la broca de cada sección: del encabezado o del nombre (la primera), o del comentario del cambio
        for (int j = 0; j < secciones.Count; j++)
            secciones[j].BrocaMm = j == 0
                ? BrocaEn(prog.RawLines, 0, Math.Min(prog.RawLines.Count, 15)) ?? BrocaEnNombre(nombre)
                : BrocaEn(prog.RawLines, Math.Max(0, cambios[j - 1] - 3), Math.Min(prog.RawLines.Count, cambios[j - 1] + 1));
        return secciones;
    }

    private static double? BrocaEn(IReadOnlyList<string> lineas, int desde, int hasta)
    {
        for (int i = hasta - 1; i >= desde; i--)
        {
            // la lista "Herramientas: 1 V-bit…, 2 broca…" del archivo combinado no dice cuál es la de esta sección
            if (lineas[i].Contains("Herramientas:", StringComparison.OrdinalIgnoreCase)) continue;
            if (BrocaRegex.Match(lineas[i]) is { Success: true } m && Diametro(m.Groups[1].Value) is { } d) return d;
        }
        return null;
    }

    private static double? BrocaEnNombre(string nombre)
    {
        string n = nombre.ToLowerInvariant();
        if (!(n.Contains("barreno") || n.Contains("broca") || n.Contains("drill") || n.Contains("taladro"))) return null;
        return MmRegex.Match(n) is { Success: true } m ? Diametro(m.Groups[1].Value) : null;
    }

    private static double? Diametro(string texto) =>
        double.TryParse(texto.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d is >= 0.1 and <= 10
            ? d
            : null;

    private static bool EsContorno(string nombre)
    {
        string n = nombre.ToLowerInvariant();
        return n.Contains("contorno") || n.Contains("outline") || n.Contains("cutout") || n.Contains("edge");
    }

    /// <summary>Orden de uso: aislamiento, barrenos, lo demás y al final el contorno.</summary>
    private static int Orden(string nombre)
    {
        string n = nombre.ToLowerInvariant();
        if (EsContorno(n)) return 3;
        if (n.Contains("aislamiento") || n.Contains("completo") || n.Contains("isolation")) return 0;
        if (n.Contains("barreno") || n.Contains("drill") || n.Contains("taladro")) return 1;
        return 2;
    }

    private static string Herramienta(string nombre, bool contorno, List<Seccion> activas)
    {
        if (contorno) return "fresa contorno";
        if (activas.Count > 1) return "varias herramientas (pausa en cada cambio)";
        if (activas.Count == 1 && activas[0].Bajadas == 0 && activas[0].Hoyos.Count > 0)
            return activas[0].BrocaMm is { } d ? $"broca {Formato.Num(d, "0.0##")} mm" : "broca (ver el programa)";
        return nombre.Contains("aislamiento", StringComparison.OrdinalIgnoreCase) ? "V-bit" : "fresa (ver el programa)";
    }

    private static string NombrePlaca(string ruta)
    {
        string limpia = ruta.TrimEnd('\\', '/');
        string n = Directory.Exists(ruta) ? Path.GetFileName(limpia) : Path.GetFileNameWithoutExtension(limpia);
        n = n.Trim().Replace(' ', '_');
        return n.Length == 0 ? "placa" : n;
    }
}
