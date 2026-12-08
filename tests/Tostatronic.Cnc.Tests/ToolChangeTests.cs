using Tostatronic.Cnc.Cam.Board;
using Tostatronic.Cnc.Cam.Jobs;
using Tostatronic.Cnc.Core.Config;
using Tostatronic.Cnc.Core.GCode;
using Tostatronic.Cnc.Core.Machine;
using Tostatronic.Cnc.Core.Motion;

namespace Tostatronic.Cnc.Tests;

/// <summary>Archivo único con cambios de herramienta (CAM) y su ejecución con toque automático de Z.</summary>
public class ToolChangeTests
{
    // ---- CAM: archivo único ----

    private static BoardModel DemoBoard() => BoardLoader.LoadZip(Fixtures.GerberExample("Gerber_Demo_DIP8.zip"));

    /// <summary>Lo que hay entre el encabezado (… G4 P3) y el pie (G0 Z traslado / M5 / G0 X0 Y0 / M2) de un .nc separado.</summary>
    private static string Body(string nc)
    {
        string nl = Environment.NewLine;
        int start = nc.IndexOf("G4 P3" + nl, StringComparison.Ordinal) + ("G4 P3" + nl).Length;
        int end = nc.LastIndexOf("G0 Z15.000" + nl + "M5" + nl + "G0 X0 Y0" + nl + "M2", StringComparison.Ordinal);
        Assert.True(start > 10 && end > start);
        return nc[start..end];
    }

    [Fact]
    public void ElArchivoUnicoTraeAislamientoYUnCambioPorBrocaEnOrden()
    {
        var board = DemoBoard();
        var separate = CamGenerator.Generate(board, BoardFace.Bottom, new CamPreset());
        var p = new CamPreset { SingleFile = true };
        var r = CamGenerator.Generate(board, BoardFace.Bottom, p);

        // el completo y, aparte, el contorno de siempre
        Assert.Equal(2, r.Files.Count);
        Assert.EndsWith("_completo.nc", r.Files[0].FileName);
        Assert.EndsWith("_3_contorno.nc", r.Files[1].FileName);
        Assert.Equal(separate.Files[^1], r.Files[1]);
        Assert.True(r.SingleFile);
        Assert.Equal(2, r.ToolChangeCount);

        string g = r.Files[0].Content;
        var lines = g.Replace("\r\n", "\n").Split('\n');
        Assert.Contains("( Herramientas: 1 V-bit 0.2 mm, 2 broca 0.9 mm, 3 broca 1.0 mm )", lines);

        // un M6 por broca, en orden ascendente, cada uno con su comentario antes y su M0 justo después
        Assert.Equal(2, lines.Count(l => !l.StartsWith("(") && l.Contains("M6")));
        Assert.Equal(2, lines.Count(l => l.Trim() == "M0"));
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Trim() == "M0") Assert.EndsWith("M6", lines[i - 1].Trim());
        int c1 = Array.IndexOf(lines, "( CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos )");
        int t2 = Array.IndexOf(lines, "T2 M6");
        int c2 = Array.IndexOf(lines, "( CAMBIO DE HERRAMIENTA: broca 1.0 mm - 2 barrenos )");
        int t3 = Array.IndexOf(lines, "T3 M6");
        Assert.True(c1 > 0 && t2 == c1 + 1 && c2 > t2 && t3 == c2 + 1);
        Assert.Equal(new[] { "M5", "G0 Z15.000" }, lines[(c1 - 2)..c1]);
        Assert.Equal(new[] { "M0", "G0 Z15.000", "M3 S10000", "G4 P3" }, lines[(t2 + 1)..(t2 + 5)]);
        Assert.True(Array.IndexOf(lines, "G1 Z-0.100 F50") < c1);   // el aislamiento va antes
        Assert.True(Array.IndexOf(lines, "G1 Z-1.800 F30") > t2);   // los barrenos después del cambio
        Assert.Equal("M2", lines.Last(l => l.Length > 0));

        // los cuerpos son los mismos de los archivos separados
        Assert.Contains(Body(separate.Files[0].Content), g);
        Assert.Contains(Body(separate.Files[1].Content), g);
        Assert.Contains(Body(separate.Files[2].Content), g);

        // comentarios: ASCII y sin paréntesis anidados (el parser corta en el primer ')')
        foreach (var l in lines)
        {
            Assert.True(l.All(ch => ch < 128), $"Carácter no ASCII en: {l}");
            Assert.True(l.Count(ch => ch == '(') <= 1 && l.Count(ch => ch == ')') <= 1, $"Paréntesis anidados en: {l}");
        }

        var program = GCodeProgram.FromText(g, r.Files[0].FileName);
        Assert.Equal(2, program.Lines.Count(l => l.Command == "M06"));
        Assert.Equal(2, program.Lines.Count(l => l.Command == "M00"));
        Assert.Equal(-1.8, program.MinZ, 3);
        Assert.Equal("CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos",
            ToolChangeText.Describe(program, program.Lines.First(l => l.Command == "M06").SourceIndex));

        string report = CamReport.Build(r, p, new CamOptions(), null);
        Assert.Contains("Un solo archivo con 2 cambios de herramienta", report);
        Assert.Contains(r.Files[0].FileName, report);

        // el repaso parte solo del aislamiento
        var (isoName, isoContent) = CamGenerator.IsolationFile(r, p);
        Assert.Equal(separate.Files[0], (isoName, isoContent));
    }

    [Fact]
    public void SinArchivoUnicoLosArchivosNoCambianYElPresetLoGuarda()
    {
        var board = DemoBoard();
        var a = CamGenerator.Generate(board, BoardFace.Bottom, new CamPreset());
        var b = CamGenerator.Generate(board, BoardFace.Bottom, new CamPreset { SingleFile = false });
        Assert.Equal(a.Files, b.Files);
        Assert.False(a.SingleFile);
        Assert.Equal(4, a.Files.Count); // aislamiento + 2 brocas + contorno
        Assert.DoesNotContain(a.Files, f => f.Content.Contains("M6"));
        Assert.DoesNotContain("Un solo archivo", CamReport.Build(a, new CamPreset(), new CamOptions(), null));

        Assert.True(new CamPreset { SingleFile = true }.Clone().SingleFile);
        string path = Path.Combine(Path.GetTempPath(), $"presets_{Guid.NewGuid():N}.json");
        try
        {
            CamPresetStore.Save(new List<CamPreset> { new() { Name = "uno", SingleFile = true }, new() { Name = "dos" } }, path);
            var loaded = CamPresetStore.Load(path);
            Assert.True(loaded[0].SingleFile);
            Assert.False(loaded[1].SingleFile);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ElParserTomaT2M6ComoCambioDeHerramienta()
    {
        var p = new GCodeParser();
        Assert.Null(p.ParseLine("( CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos )", 0));
        var m6 = p.ParseLine("T2 M6", 1)!;
        Assert.Equal("M06", m6.Command);
        var m3 = p.ParseLine("M3 S10000", 2)!;
        Assert.Equal("M03", m3.Command);
        Assert.Equal(10000, m3.S);
        Assert.Equal("M06", p.ParseLine("M06 T3", 3)!.Command);
    }

    // ---- Wegstr (simulador) ----

    private const string Job = """
        G0 Z2
        M3
        G1 X10 Y5 F150
        M5
        G0 Z15.000
        ( CAMBIO DE HERRAMIENTA: broca 0.9 mm - 1 barreno )
        T2 M6
        G0 Z15.000
        M3 S10000
        G0 X5 Y5
        G0 Z1
        M5
        M2
        """;

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 20000)
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - start > timeoutMs)
                throw new TimeoutException("La condición no se cumplió a tiempo.");
            await Task.Delay(15);
        }
    }

    private static string TempProgram(string text)
    {
        string path = Path.Combine(Path.GetTempPath(), "cambio_" + Guid.NewGuid().ToString("N") + ".nc");
        File.WriteAllText(path, text);
        return path;
    }

    private static async Task<MachineController> WegstrAsync(bool auto = true)
    {
        var c = new MachineController(new MachineSettings { GrblSpindleSpinUpS = 0, AutoToolChange = auto }) { SimulationMode = true };
        Assert.True(await c.ConnectAsync());
        c.Simulator!.CommandPeriodMs = 0;
        c.Simulator.SurfaceZMm = (_, _) => -5.0; // placa plana 5 mm abajo del arranque
        return c;
    }

    [Fact]
    public async Task WegstrSubeEsperaTocaEnX0Y0YTerminaConElZ0Nuevo()
    {
        using var c = await WegstrAsync();
        var sim = c.Simulator!;
        var warnings = new List<string>();
        c.Warning += w => { lock (warnings) warnings.Add(w); };
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);

            // subió SOLO Z a 25 mm sobre el Z0; XY donde quedó; husillo apagado
            Assert.Equal(6250, c.ZSteps);
            Assert.Equal(2500, c.XSteps);
            Assert.Equal(1250, c.YSteps);
            Assert.False(sim.SpindleOn);
            Assert.False(c.SpindleOn);
            string? wait = c.Job!.WaitMessage;
            Assert.NotNull(wait);
            Assert.Contains("CAMBIO DE HERRAMIENTA: broca 0.9 mm - 1 barreno", wait);
            Assert.Contains("X0 Y0", wait);
            lock (warnings) Assert.Contains(wait, warnings);

            // durante la espera se puede mover a mano
            await c.JogStepAsync(Axis.Y, +1, 1.0);
            Assert.Equal(1500, c.YSteps);

            // herramienta nueva 1 mm más larga: el cobre queda 1 mm más cerca
            sim.SurfaceZMm = (_, _) => -4.0;
            bool touchedAtOrigin = false;
            c.Changed += () => { if (c.XSteps == 0 && c.YSteps == 0 && c.ZSteps == 0) touchedAtOrigin = true; };
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);

            Assert.True(touchedAtOrigin);
            Assert.False(c.ProbeLatch);
            // terminó en X5 Y5 Z1 sobre el Z0 nuevo = contacto en -4 mm absolutos
            Assert.Equal(1250, c.XSteps);
            Assert.Equal(1250, c.YSteps);
            Assert.Equal(250, c.ZSteps);
            Assert.Equal(1250, sim.XSteps);
            Assert.Equal(1250, sim.YSteps);
            Assert.Equal(-1000 + 250, sim.ZSteps);
            Assert.False(sim.SpindleOn);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrConCalibracionDeAlturaElSegundoCorteSigueLaSuperficie()
    {
        // el mapa está referido al toque en X0 Y0; el cambio vuelve a tocar ahí, así que el
        // corte de la herramienta nueva debe seguir la placa igual que el de la primera
        using var c = await WegstrAsync();
        var sim = c.Simulator!;
        sim.SurfaceZMm = (x, _) => -2.0 + 0.02 * x;
        string path = TempProgram("""
            G0 X0 Y0
            G1 Z-0.1 F100
            G1 X10 F150
            G0 Z2
            M5
            G0 Z15
            T2 M6
            G0 Z2
            G0 X10 Y0
            G1 Z-0.1 F100
            M2
            """);
        try
        {
            c.LoadProgram(path);
            await c.AutoLevelAsync();
            Assert.NotNull(c.Leveling);
            Assert.True(c.ApplyLeveling);

            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            sim.SurfaceZMm = (x, _) => -1.0 + 0.02 * x; // herramienta nueva 1 mm más larga
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);

            Assert.Equal(2500, c.XSteps);
            long surfSteps = (long)Math.Round((-1.0 + 0.02 * 10.0) / 0.004); // −200
            long depth = sim.ZSteps - surfSteps;
            Assert.InRange(depth, -33, -17); // 0.1 mm bajo la superficie local ± rezago de la rampa
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrSinContactoVuelveAEsperarYSePuedeReintentar()
    {
        using var c = await WegstrAsync();
        var sim = c.Simulator!;
        var warnings = new List<string>();
        c.Warning += w => { lock (warnings) warnings.Add(w); };
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);

            sim.SurfaceZMm = null; // la pinza no está conectada
            c.StartOrResumeJob();
            await WaitForAsync(() => { lock (warnings) return warnings.Any(w => w.Contains("no tocó el cobre")); });
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            // bajó como máximo 5 mm bajo el Z0 anterior y volvió a la altura de cambio en X0 Y0
            Assert.Equal(6250, sim.ZSteps); // física: 25 mm sobre el arranque
            Assert.Equal(6250, c.ZSteps);
            Assert.Equal(0, c.XSteps);
            Assert.Equal(0, c.YSteps);
            Assert.False(c.Job!.IsFinished);

            sim.SurfaceZMm = (_, _) => -5.0;
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(250, c.ZSteps);
            Assert.Equal(-1250 + 250, sim.ZSteps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrSinContactoLaHerramientaNoBajaMasDelMargen()
    {
        using var c = await WegstrAsync();
        var sim = c.Simulator!;
        long lowest = long.MaxValue;
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            sim.SurfaceZMm = null;
            c.Changed += () => lowest = Math.Min(lowest, c.ZSteps);
            var warned = new TaskCompletionSource();
            c.Warning += w => { if (w.Contains("no tocó el cobre")) warned.TrySetResult(); };
            c.StartOrResumeJob();
            await warned.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(-1250, lowest); // 5 mm (ToolChangeProbeExtraMm) bajo el Z0 anterior
            c.EmergencyStop();
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrParadaDuranteLaEsperaDejaDetenidoYInicioSigue()
    {
        using var c = await WegstrAsync();
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            c.StopJob();
            Assert.Equal(MachineStatus.Detenido, c.Status);
            await Task.Delay(100);
            Assert.Equal(MachineStatus.Detenido, c.Status);
            Assert.Equal(6250, c.ZSteps); // no se movió
            Assert.False(c.Simulator!.SpindleOn);

            // INICIO después de PARADA sigue con el cambio (la Wegstr detenida es reanudable)
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(250, c.ZSteps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrParoDeEmergenciaDuranteLaEsperaCancelaElTrabajo()
    {
        using var c = await WegstrAsync();
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            c.EmergencyStop();
            await WaitForAsync(() => c.Status == MachineStatus.Detenido);
            Assert.False(c.Job!.IsStarted); // trabajo nuevo, sin empezar
        }
        finally { File.Delete(path); }
    }

    private static List<MachineStatus> TrackStatus(IMachineController c)
    {
        var seen = new List<MachineStatus>();
        c.Changed += () =>
        {
            lock (seen)
                if (seen.Count == 0 || seen[^1] != c.Status) seen.Add(c.Status);
        };
        return seen;
    }

    [Fact]
    public async Task WegstrM6SeguidoDeM0NoPausaDosVeces()
    {
        using var c = await WegstrAsync();
        var seen = TrackStatus(c);
        string path = TempProgram("G0 Z2\nG1 X4 F150\nM6\nM0\nG0 X2\nM2\n");
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            lock (seen) Assert.Equal(1, seen.Count(s => s == MachineStatus.EsperandoHerramienta));
            Assert.Equal(500, c.XSteps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrSinCambioAutomaticoElM6ConM0PausaComoAntes()
    {
        using var c = await WegstrAsync(auto: false);
        var seen = TrackStatus(c);
        string path = TempProgram("G0 Z10\nG1 X4 F150\nM6\nM0\nG0 X2\nM2\n");
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(2500, c.ZSteps); // no sube a la altura de cambio
            Assert.Equal(1000, c.XSteps);
            Assert.Equal("Cambia la herramienta y presiona INICIO para continuar.", c.Job!.WaitMessage);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            lock (seen) Assert.Equal(1, seen.Count(s => s == MachineStatus.EsperandoHerramienta));
            Assert.Equal(500, c.XSteps);
            Assert.Equal(2500, c.ZSteps); // Z0 sin tocar
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrSinCambioAutomaticoElM6SoloPausaYRegresaSinArrastrar()
    {
        using var c = await WegstrAsync(auto: false);
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(3750, c.ZSteps); // se queda en la Z de traslado del programa
            Assert.Contains("fija Z0 a mano", c.Job!.WaitMessage);
            Assert.False(c.Simulator!.SpindleOn);

            // el usuario baja hasta el cobre con la herramienta nueva: el toque fija Z0 ahí
            await c.JogStepAsync(Axis.Z, -1, 30.0);
            Assert.True(c.ProbeLatch);
            Assert.Equal(0, c.ZSteps);
            await c.JogStepAsync(Axis.Z, +1, 0.1); // suelta la sonda
            long zAtStart = c.ZSteps;
            long lowestAfterResume = long.MaxValue;
            bool xyMovedLow = false;
            c.Changed += () =>
            {
                if (c.Status == MachineStatus.Regresando)
                    lowestAfterResume = Math.Min(lowestAfterResume, c.ZSteps);
                if (c.Status == MachineStatus.Regresando && c.ZSteps < 3000 && (c.XSteps != 2500 || c.YSteps != 1250))
                    xyMovedLow = true;
            };
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.False(xyMovedLow);                 // primero subió y luego XY
            Assert.True(lowestAfterResume >= zAtStart - 1);
            Assert.Equal(250, c.ZSteps);              // Z1 sobre el Z0 fijado a mano
            Assert.Equal(-1250 + 250, c.Simulator.ZSteps);
        }
        finally { File.Delete(path); }
    }

    // ---- GRBL (simulador) ----

    private static async Task<GrblController> GrblAsync(bool auto = true)
    {
        var c = new GrblController(new MachineSettings
        {
            MachineKind = MachineKind.Grbl, GrblSpindleSpinUpS = 0, AutoToolChange = auto,
        }) { SimulationMode = true };
        Assert.True(await c.ConnectAsync());
        c.Simulator!.Instant = true;
        c.Simulator.SurfaceZMm = (_, _) => -5.0;
        return c;
    }

    [Fact]
    public async Task GrblSubeEsperaTocaEnX0Y0YTerminaConElZ0Nuevo()
    {
        using var c = await GrblAsync();
        var sim = c.Simulator!;
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(25.0, sim.WorkZ, 3);
            Assert.Equal(10.0, sim.WorkX, 3);
            Assert.Equal(5.0, sim.WorkY, 3);
            Assert.False(sim.SpindleOn);
            Assert.Contains("CAMBIO DE HERRAMIENTA: broca 0.9 mm - 1 barreno", ((GrblJob)c.Job!).WaitMessage);

            sim.SurfaceZMm = (_, _) => -4.0; // herramienta nueva 1 mm más larga
            int before = sim.ReceivedLines.Count;
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);

            Assert.Equal(5.0, sim.WorkX, 3);
            Assert.Equal(5.0, sim.WorkY, 3);
            Assert.Equal(1.0, sim.WorkZ, 3);
            Assert.Equal(-3.0, sim.MachineZ, 3); // Z0 de trabajo = contacto en -4 de máquina
            var after = sim.ReceivedLines.Skip(before).ToList();
            int xy0 = after.IndexOf("G0X0Y0");
            int probe = after.FindIndex(l => l.StartsWith("G38.3", StringComparison.Ordinal));
            int zero = after.IndexOf("G10L20P0Z0");
            int spindle = after.FindIndex(l => l.StartsWith("M3", StringComparison.Ordinal));
            Assert.True(xy0 >= 0 && probe > xy0 && zero > probe && spindle > zero);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task GrblSinContactoVuelveAEsperarYSePuedeReintentar()
    {
        using var c = await GrblAsync();
        var sim = c.Simulator!;
        var warnings = new List<string>();
        c.Warning += w => { lock (warnings) warnings.Add(w); };
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);

            sim.SurfaceZMm = null;
            c.StartOrResumeJob();
            await WaitForAsync(() => { lock (warnings) return warnings.Any(w => w.Contains("no tocó el cobre")); });
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(25.0, sim.WorkZ, 3);
            Assert.Equal(0.0, sim.WorkX, 3);
            Assert.Contains("G38.3G91Z-30.000F240", sim.ReceivedLines); // 25 mm + 5 de margen

            sim.SurfaceZMm = (_, _) => -5.0;
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(1.0, sim.WorkZ, 3);
            Assert.Equal(-4.0, sim.MachineZ, 3);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task GrblParadaDuranteLaEsperaDejaDetenido()
    {
        using var c = await GrblAsync();
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            c.StopJob();
            await WaitForAsync(() => c.Status == MachineStatus.Detenido);
            Assert.False(c.Job!.IsFinished);
            Assert.Equal(25.0, c.Simulator!.WorkZ, 3);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task GrblM6SeguidoDeM0NoPausaDosVeces()
    {
        using var c = await GrblAsync();
        var seen = TrackStatus(c);
        string path = TempProgram("G0 Z2\nG1 X4 F150\nM6\nM0\nG0 X2\nM2\n");
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            lock (seen) Assert.Equal(1, seen.Count(s => s == MachineStatus.EsperandoHerramienta));
            Assert.Equal(2.0, c.Simulator!.WorkX, 3);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task GrblSinCambioAutomaticoElM6SoloPausaSinSondear()
    {
        using var c = await GrblAsync(auto: false);
        var sim = c.Simulator!;
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(15.0, sim.WorkZ, 3);
            Assert.Contains("fija Z0 a mano", ((GrblJob)c.Job!).WaitMessage);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.DoesNotContain(sim.ReceivedLines, l => l.StartsWith("G38", StringComparison.Ordinal));
            Assert.Equal(1.0, sim.WorkZ, 3);
            Assert.Equal(1.0, sim.MachineZ, 3); // Z0 sin cambiar
        }
        finally { File.Delete(path); }
    }
}
