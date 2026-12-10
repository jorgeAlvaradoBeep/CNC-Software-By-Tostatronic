using Clipper2Lib;
using Tostatronic.Cnc.Cam.Board;
using Tostatronic.Cnc.Cam.Jobs;

namespace Tostatronic.Cnc.Produccion;

/// <summary>
/// Revisa si una placa se puede fabricar en el taller: la carga con el motor CAM, genera los programas de
/// cada cara, mide tiempos y junta los hallazgos (los propios y los avisos del motor, ya clasificados).
/// Nunca lanza por un archivo malo: en ese caso regresa un análisis con un Error NO_LEGIBLE.
/// </summary>
public static class AnalizadorFabricacion
{
    /// <summary>Cuántas coordenadas se listan en un mensaje.</summary>
    private const int MaxLugares = 5;

    /// <param name="zipOCarpeta">
    /// ZIP de fabricación o carpeta con los Gerber y el taladro. También una carpeta (o ZIP) con solo los programas
    /// de CNC ya hechos (.nc): ver <see cref="AnalizadorProgramas"/>.
    /// </param>
    /// <param name="cfg">Reglas y tiempos del taller.</param>
    /// <param name="preset">Parámetros de maquinado; null = el preset probado de siempre (V-bit, ancho efectivo 0.2).</param>
    /// <param name="carasForzadas">1 o 2 para cotizar a esa cantidad de caras sin importar lo que traiga la placa; null = automático.</param>
    public static Analisis Analizar(string zipOCarpeta, ConfiguracionProduccion cfg, CamPreset? preset = null, int? carasForzadas = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var p = (preset ?? new CamPreset()).Clone();
        p.SingleFile = cfg.UnSoloArchivo;
        var a = new Analisis { Origen = zipOCarpeta ?? "" };

        // ---- lectura ----
        BoardModel board;
        try
        {
            if (string.IsNullOrWhiteSpace(zipOCarpeta) || (!File.Exists(zipOCarpeta) && !Directory.Exists(zipOCarpeta)))
            {
                a.Hallazgos.Add(new Hallazgo(Severidad.Error, "NO_LEGIBLE",
                    $"No existe el archivo o la carpeta \"{zipOCarpeta}\".",
                    "Revisa la ruta: debe ser el ZIP de fabricación o la carpeta con los Gerber."));
                return a;
            }
            // carpeta (o ZIP) con solo los programas de CNC ya hechos: se registran tal cual, sin generar nada
            if (AnalizadorProgramas.LeerSoloProgramas(zipOCarpeta) is { Count: > 0 } programas)
                return AnalizadorProgramas.Analizar(zipOCarpeta, programas, cfg, carasForzadas);
            board = BoardLoader.LoadPath(zipOCarpeta);
        }
        catch (Exception ex)
        {
            a.Hallazgos.Add(new Hallazgo(Severidad.Error, "NO_LEGIBLE",
                ex is InvalidDataException
                    ? "No se pudo leer la placa: " + ex.Message
                    : $"No se pudo leer la placa (el archivo está dañado o no es un ZIP de Gerber): {ex.Message}",
                "Vuelve a exportar los Gerber (cobre, contorno y taladro) desde el CAD y comprime la carpeta en un ZIP."));
            return a;
        }

        a.Placa = board.Name;
        a.Cad = board.Source;

        var options = new CamOptions
        {
            Rotation = RotationMode.Auto,
            TravelXMm = cfg.RecorridoXMm,
            TravelYMm = cfg.RecorridoYMm,
        };

        // ---- caras ----
        bool dosCapas = !board.IsSingleLayer;
        int caras = Math.Clamp(carasForzadas ?? (dosCapas ? 2 : 1), 1, 2);
        var principal = board.PreferredFace;
        var otra = principal == BoardFace.Bottom ? BoardFace.Top : BoardFace.Bottom;
        var carasAFresar = new List<BoardFace> { principal };
        // la otra cara solo se genera si de verdad trae pistas; si no (una cara forzada a dos), se estima igual que la principal
        if (caras == 2 && dosCapas && board.HasFace(otra)) carasAFresar.Add(otra);

        var resultados = new List<CamResult>();
        try
        {
            foreach (var cara in carasAFresar)
                resultados.Add(CamGenerator.Generate(board, cara, p, options));
        }
        catch (Exception ex)
        {
            a.Hallazgos.Add(new Hallazgo(Severidad.Error, "NO_LEGIBLE",
                "La placa se leyó pero no se pudieron generar los programas: " + ex.Message,
                "Vuelve a exportar los Gerber desde el CAD; si sigue igual, manda los archivos para revisarlos."));
            return a;
        }
        a.Legible = true;
        a.Caras = caras;

        var r0 = resultados[0];
        a.AnchoMm = r0.WidthMm;
        a.AltoMm = r0.HeightMm;
        a.Girada = r0.Rotated;
        a.Cabe = resultados.All(r => r.FitsMachine);

        // ---- barrenos (diámetros reales del archivo de taladro) ----
        a.Barrenos = board.Drills
            .GroupBy(h => Math.Round(h.Diameter, 3))
            .OrderBy(g => g.Key)
            .Select(g => new BarrenosDiametro(g.Key, g.Count()))
            .ToList();
        a.TotalBarrenos = board.Drills.Count;

        // ---- aislamiento y tiempo ----
        double factorCaraFaltante = caras == 2 && resultados.Count == 1 ? 2 : 1;
        a.AislamientoMm = resultados.Sum(r => r.IsolationLengthMm) * factorCaraFaltante;
        a.Anillos = (int)(resultados.Sum(r => r.Isolation.Count) * factorCaraFaltante);
        a.Tiempo = EstimarTiempo(a, r0, p, cfg);

        // ---- hallazgos propios ----
        var h = a.Hallazgos;
        if (!a.Cabe)
            h.Add(new Hallazgo(Severidad.Error, "NO_CABE",
                $"La placa mide {Formato.Num(board.WidthMm, "0.0")} × {Formato.Num(board.HeightMm, "0.0")} mm y no cabe en el recorrido " +
                $"de la máquina ({Formato.Num(cfg.RecorridoXMm, "0")} × {Formato.Num(cfg.RecorridoYMm, "0")} mm) ni girada.",
                "Reduce la placa en el CAD (o pártela en dos) para que quepa en " +
                $"{Formato.Num(cfg.RecorridoXMm, "0")} × {Formato.Num(cfg.RecorridoYMm, "0")} mm."));

        if (dosCapas && caras == 2)
            h.Add(new Hallazgo(Severidad.Aviso, "DOS_CARAS",
                "La placa trae pistas en las dos caras: cuesta el doble, o se puede pasar a una cara con puentes de alambre.",
                "Cotiza a dos caras (se fresan las dos con el asistente de dos caras) o rediseña a una cara con puentes de alambre."));
        else if (dosCapas && caras == 1)
            h.Add(new Hallazgo(Severidad.Aviso, "DOS_CARAS",
                $"La placa trae pistas en las dos caras pero se cotiza a una sola (la {NombreCara(principal)}): " +
                "las pistas de la otra cara se tienen que hacer con puentes de alambre.",
                "Confirma con el cliente que acepta los puentes de alambre; si no, cotiza a dos caras."));
        else if (!dosCapas && caras == 2)
            h.Add(new Hallazgo(Severidad.Info, "CARAS_FORZADAS",
                "La placa es de una cara, pero se cotiza a dos caras como se pidió" +
                " (la otra cara no trae pistas: su fresado se estima igual que el de esta).",
                ""));

        foreach (var r in resultados)
            RevisarSeparacion(board, r, p, options, cfg, carasAFresar.Count > 1, h);

        foreach (var (cara, r) in carasAFresar.Zip(resultados))
        {
            var cobre = cara == BoardFace.Bottom ? board.CopperBottom : board.CopperTop;
            var delgados = DetectorPistasDelgadas.Buscar(cobre, cfg.PistaMinimaMm);
            if (delgados.Count == 0) continue;
            var lugares = delgados.Select(t => (t, CamGenerator.DesignToWork(board, cara, options, t.X, t.Y))).ToList();
            var primero = lugares[0].Item2;
            h.Add(new Hallazgo(Severidad.Aviso, "PISTA_DELGADA",
                $"{delgados.Count} tramo(s) de cobre más delgados que {Formato.Num(cfg.PistaMinimaMm, "0.00")} mm" +
                $"{EnCara(cara, carasAFresar.Count > 1)} (el más delgado ≈ {Formato.Num(delgados[0].AnchoEstimadoMm, "0.00")} mm): " +
                "la fresa puede comérselos o despegarlos. Dónde (coordenadas de la CNC): " +
                Lugares(lugares.Select(l => l.Item2).ToList()),
                $"Ensancha las pistas a ≥ {Formato.Num(cfg.PistaMinimaMm, "0.00")} mm en el CAD y vuelve a exportar.",
                primero.x, primero.y));
        }

        RevisarBrocas(a, cfg, h);

        if (a.Girada)
            h.Add(new Hallazgo(Severidad.Info, "GIRADA",
                $"La placa va girada 90° para caber: queda de {Formato.Num(a.AnchoMm, "0.0")} mm en X por {Formato.Num(a.AltoMm, "0.0")} mm en Y.",
                ""));

        // ---- avisos del motor (clasificados en un solo lugar) ----
        var vistos = new HashSet<string>(StringComparer.Ordinal);
        foreach (var texto in board.Warnings.Concat(resultados.SelectMany(r => r.Warnings)))
        {
            if (!vistos.Add(texto)) continue;
            var c = ClasificadorAvisosMotor.Clasificar(texto);
            if (EsCodigoEstructurado(c.Codigo) && h.Any(x => x.Codigo == c.Codigo))
                continue; // ya se reportó con datos estructurados
            h.Add(new Hallazgo(c.Severidad, c.Codigo, texto, c.ComoResolver));
        }

        // ---- programas generados ----
        foreach (var r in resultados)
            a.CarasGeneradas.Add(Empaquetar(r, p, options, zipOCarpeta));

        // errores primero, luego avisos, luego info (estable dentro de cada grupo)
        a.Hallazgos = h.Select((x, i) => (x, i)).OrderByDescending(t => t.x.Severidad).ThenBy(t => t.i).Select(t => t.x).ToList();
        return a;
    }

    /// <summary>Códigos que este analizador emite con datos propios; el texto del motor equivalente se omite.</summary>
    private static bool EsCodigoEstructurado(string codigo) =>
        codigo is "NO_CABE" or "REDES_PEGADAS" or "DOS_CARAS";

    private static string NombreCara(BoardFace f) => f == BoardFace.Bottom ? "inferior" : "superior";

    private static string EnCara(BoardFace f, bool varias) => varias ? $" en la cara {NombreCara(f)}" : "";

    private static string Lugares(IReadOnlyList<PointD> pts) =>
        string.Join("; ", pts.Take(MaxLugares).Select(b => $"X{Formato.Num(b.x, "0.0")} Y{Formato.Num(b.y, "0.0")}")) +
        (pts.Count > MaxLugares ? $" y {pts.Count - MaxLugares} más." : ".");

    /// <summary>
    /// Tiempo de máquina: aislamiento = largo/avance + una bajada por anillo; barrenos = (profundidad + 0.5)/avance
    /// + extra por barreno (se taladra una sola vez aunque sean dos caras); cambios = uno por cada broca y, en dos
    /// caras, uno más para volver al V-bit tras voltear. El contorno no se cuenta (no se cobra).
    /// </summary>
    private static TiempoEstimado EstimarTiempo(Analisis a, CamResult r0, CamPreset p, ConfiguracionProduccion cfg)
    {
        double aislamiento = a.AislamientoMm / Math.Max(1, p.FeedMmMin) + a.Anillos * cfg.SegundosPorBajadaAislamiento / 60.0;
        double profundidad = p.BoardThicknessMm + 0.2;
        double barrenos = a.TotalBarrenos * ((profundidad + 0.5) / Math.Max(1, p.DrillFeedMmMin) + cfg.SegundosExtraPorBarreno / 60.0);
        int cambios = r0.DrillGroups.Count + (a.Caras == 2 ? 1 : 0);
        return new TiempoEstimado
        {
            Aislamiento = aislamiento,
            Barrenos = barrenos,
            CambiosHerramienta = cambios * cfg.SegundosPorCambioHerramienta / 60.0,
        };
    }

    /// <summary>REDES_PEGADAS con la herramienta del preset y SEPARACION_JUSTA con la separación recomendada.</summary>
    private static void RevisarSeparacion(BoardModel board, CamResult r, CamPreset p, CamOptions o, ConfiguracionProduccion cfg,
                                          bool varias, List<Hallazgo> h)
    {
        // lo que no se acepta: más cerca que la fresa, o que la separación mínima del taller si es mayor
        double minima = Math.Max(p.ToolMm, cfg.SeparacionMinimaMm);
        var pegadas = r.Bridges;
        if (minima > p.ToolMm + 1e-9)
        {
            var duro = p.Clone();
            duro.ToolMm = minima;
            duro.Passes = 1;
            try { pegadas = CamGenerator.Generate(board, r.Face, duro, o).Bridges; }
            catch (Exception) { /* se queda con lo que dio la fresa real */ }
            if (pegadas.Count < r.Bridges.Count) pegadas = r.Bridges;
        }
        if (pegadas.Count > 0)
            h.Add(new Hallazgo(Severidad.Error, "REDES_PEGADAS",
                $"{pegadas.Count} lugar(es){EnCara(r.Face, varias)} donde dos redes distintas quedan a menos de " +
                $"{Formato.Num(minima, "0.0#")} mm: la fresa (de {Formato.Num(p.ToolMm, "0.0#")} mm) no las separa con " +
                "seguridad y pueden quedar en corto. Dónde (coordenadas de la CNC): " + Lugares(pegadas),
                $"Sube la separación a ≥ {Formato.Num(cfg.SeparacionRecomendadaMm, "0.00")} mm en el CAD y vuelve a exportar.",
                pegadas[0].x, pegadas[0].y));

        if (cfg.SeparacionRecomendadaMm <= minima + 1e-9) return;
        var ancho = p.Clone();
        ancho.ToolMm = cfg.SeparacionRecomendadaMm;
        ancho.Passes = 1;
        CamResult rr;
        try { rr = CamGenerator.Generate(board, r.Face, ancho, o); }
        catch (Exception) { return; }
        // solo las que NO están ya reportadas como pegadas
        var justas = rr.Bridges
            .Where(b => !pegadas.Any(x => double.Hypot(x.x - b.x, x.y - b.y) < 0.6))
            .ToList();
        if (justas.Count == 0) return;
        h.Add(new Hallazgo(Severidad.Aviso, "SEPARACION_JUSTA",
            $"{justas.Count} lugar(es){EnCara(r.Face, varias)} con separación entre {Formato.Num(minima, "0.0#")} y " +
            $"{Formato.Num(cfg.SeparacionRecomendadaMm, "0.00")} mm: la fresa sí pasa, pero puede quedar un hilo de cobre. " +
            "Dónde (coordenadas de la CNC): " + Lugares(justas),
            "Revisa esos lugares con lupa y continuidad después de fresar; si se puede, sube la separación en el CAD.",
            justas[0].x, justas[0].y));
    }

    private static void RevisarBrocas(Analisis a, ConfiguracionProduccion cfg, List<Hallazgo> h)
    {
        if (a.Barrenos.Count == 0) return;
        string Lista(IEnumerable<BarrenosDiametro> bs) =>
            string.Join(", ", bs.Select(b => $"{Formato.Num(b.DiametroMm, "0.0##")} mm × {b.Cantidad}"));

        var chicas = a.Barrenos.Where(b => b.DiametroMm < cfg.BrocaMinimaMm - 1e-9).ToList();
        if (chicas.Count > 0)
            h.Add(new Hallazgo(Severidad.Aviso, "BROCA_CHICA",
                $"Barrenos más chicos que la broca más chica del taller ({Formato.Num(cfg.BrocaMinimaMm, "0.0#")} mm): {Lista(chicas)}. " +
                "Suelen ser vías.",
                "En una cara no hacen falta: se pueden omitir, o abrirlos con la broca más chica que tengas."));

        var grandes = a.Barrenos.Where(b => b.DiametroMm > cfg.BrocaMaximaMm + 1e-9).ToList();
        if (grandes.Count > 0)
            h.Add(new Hallazgo(Severidad.Aviso, "BROCA_GRANDE",
                $"Barrenos más grandes que {Formato.Num(cfg.BrocaMaximaMm, "0.0#")} mm: {Lista(grandes)}.",
                "La máquina solo taladra: ábrelo a mano o con broca de ese diámetro."));

        // brocas reales: los CAD exportan 0.8 y 0.801, o 1.0 y 1.016; se cuentan redondeadas a 0.1 mm
        var brocasReales = a.Barrenos.Select(b => Math.Round(b.DiametroMm, 1, MidpointRounding.AwayFromZero)).Distinct().OrderBy(d => d).ToList();
        if (brocasReales.Count > cfg.MaxDiametrosDistintos)
            h.Add(new Hallazgo(Severidad.Aviso, "MUCHAS_BROCAS",
                $"La placa pide {brocasReales.Count} brocas distintas ({string.Join(", ", brocasReales.Select(d => Formato.Num(d, "0.0")))} mm, " +
                $"redondeando a 0.1 mm; más de {cfg.MaxDiametrosDistintos}): muchos cambios de broca.",
                "Unifica diámetros en el CAD (p. ej. todos los de componentes a 0.9 o 1.0 mm) o taladra varios con la misma broca."));

        h.Add(new Hallazgo(Severidad.Info, "BROCAS", $"Barrenos: {Lista(a.Barrenos)} ({a.TotalBarrenos} en total).", ""));
    }

    private static CaraGenerada Empaquetar(CamResult r, CamPreset p, CamOptions o, string origen)
    {
        var cara = new CaraGenerada
        {
            Cara = r.Face,
            NombreReporte = CamReport.FileNameFor(r),
            Reporte = CamReport.Build(r, p, o, origen),
        };
        var brocas = new Queue<double>(r.DrillGroups.Keys);
        foreach (var (nombre, contenido) in r.Files)
        {
            var archivo = new ArchivoGenerado { Nombre = nombre, Contenido = contenido };
            if (nombre.Contains("_completo", StringComparison.OrdinalIgnoreCase))
                archivo.Herramienta = r.DrillGroups.Count == 0 ? "V-bit" :
                    "V-bit y luego brocas " + string.Join(", ", r.DrillGroups.Keys.Select(b => Formato.Num(b, "0.0##"))) +
                    " mm (pausa en cada cambio)";
            else if (nombre.Contains("aislamiento", StringComparison.OrdinalIgnoreCase))
                archivo.Herramienta = "V-bit";
            else if (nombre.Contains("contorno", StringComparison.OrdinalIgnoreCase))
            {
                archivo.Herramienta = "fresa contorno";
                archivo.Opcional = true; // decisión actual: el contorno no se cobra ni es obligatorio
            }
            else if (nombre.Contains("barreno", StringComparison.OrdinalIgnoreCase) && brocas.Count > 0)
                archivo.Herramienta = $"broca {Formato.Num(brocas.Dequeue(), "0.0##")} mm";
            else
                archivo.Herramienta = "herramienta";
            cara.Archivos.Add(archivo);
        }
        return cara;
    }
}
