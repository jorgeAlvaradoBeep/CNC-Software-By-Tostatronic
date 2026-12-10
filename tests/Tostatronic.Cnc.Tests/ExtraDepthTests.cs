using Tostatronic.Cnc.Cam.Jobs;
using Tostatronic.Cnc.Core.Config;
using Tostatronic.Cnc.Core.Machine;

namespace Tostatronic.Cnc.Tests;

/// <summary>
/// Profundidad extra de la ventana principal (bajar el corte de 0.01 en 0.01 mm, también a medio
/// trabajo) en la Wegstr y en GRBL, y el paso del preset de ancho efectivo 0.3.
/// </summary>
public class ExtraDepthTests
{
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
        string path = Path.Combine(Path.GetTempPath(), "prof_" + Guid.NewGuid().ToString("N") + ".nc");
        File.WriteAllText(path, text);
        return path;
    }

    private const string Job = """
        G0 Z2
        G0 X0 Y0
        G1 Z-0.1 F100
        G1 X5 F150
        M0
        G1 X10
        G1 Y3
        M2
        """;

    // ---- límites ----

    [Fact]
    public void ElAjusteSeLimitaEntreCeroYElTope()
    {
        using var c = new MachineController(new MachineSettings());
        int changes = 0;
        c.Changed += () => changes++;

        c.ExtraDepthMm = 0.01;
        Assert.Equal(0.01, c.ExtraDepthMm, 6);
        Assert.Equal(3, c.ExtraDepthSteps);          // 0.01 mm = 2.5 pasos → 3 (0.012 mm)
        c.ExtraDepthMm = 0.02;
        Assert.Equal(5, c.ExtraDepthSteps);
        c.ExtraDepthMm = 5;
        Assert.Equal(ExtraDepth.MaxMm, c.ExtraDepthMm, 6);
        c.ExtraDepthMm = -0.02;                      // negativo = el corte queda más arriba
        Assert.Equal(-0.02, c.ExtraDepthMm, 6);
        Assert.Equal(-5, c.ExtraDepthSteps);
        c.ExtraDepthMm = -1;
        Assert.Equal(ExtraDepth.MinMm, c.ExtraDepthMm, 6);
        c.ExtraDepthMm = double.NaN;
        Assert.Equal(0, c.ExtraDepthMm, 6);
        Assert.Equal(6, changes);

        using var g = new GrblController(new MachineSettings { MachineKind = MachineKind.Grbl });
        g.ExtraDepthMm = 0.5;
        Assert.Equal(ExtraDepth.MaxMm, g.ExtraDepthMm, 6);
    }

    // ---- Wegstr (simulador) ----

    private static async Task<MachineController> WegstrAsync()
    {
        var c = new MachineController(new MachineSettings { GrblSpindleSpinUpS = 0 }) { SimulationMode = true };
        Assert.True(await c.ConnectAsync());
        c.Simulator!.CommandPeriodMs = 0;
        c.Simulator.SurfaceZMm = (_, _) => -5.0;
        return c;
    }

    [Fact]
    public async Task WegstrSinAjusteCortaALaProfundidadDelPrograma()
    {
        using var c = await WegstrAsync();
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(-25, c.ZSteps);
            Assert.Equal(-25, c.Simulator!.ZSteps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrBajaLaProfundidadExtraYSePuedeCambiarAMedioTrabajo()
    {
        using var c = await WegstrAsync();
        var sim = c.Simulator!;
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.ExtraDepthMm = 0.02;               // 5 pasos, puestos antes de empezar
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(1250, c.XSteps);
            Assert.Equal(-25 - 5, c.ZSteps);
            Assert.Equal(-25 - 5, sim.ZSteps);

            c.ExtraDepthMm = 0.04;               // a medio trabajo: 10 pasos en total
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(2500, c.XSteps);
            Assert.Equal(750, c.YSteps);
            Assert.Equal(-25 - 10, c.ZSteps);
            Assert.Equal(-25 - 10, sim.ZSteps);

            // el siguiente trabajo no acumula: la Z es absoluta respecto a Z0, y al quitar el
            // ajuste vuelve a la profundidad del programa
            c.ExtraDepthMm = 0;
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(-25, c.ZSteps);
            c.ExtraDepthMm = 0.01;               // 3 pasos
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(-25 - 3, c.ZSteps);
            Assert.Equal(-25 - 3, sim.ZSteps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrSubirElAjusteAMedioTrabajoRegresaElCorte()
    {
        using var c = await WegstrAsync();
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.ExtraDepthMm = 0.10;               // 25 pasos: no caben en un comando, salen repartidos
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(-50, c.ZSteps);
            c.ExtraDepthMm = 0;
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(-25, c.ZSteps);
            Assert.Equal(-25, c.Simulator!.ZSteps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WegstrSubeElCorteSiLaCalibracionQuedoDeMas()
    {
        using var c = await WegstrAsync();
        var sim = c.Simulator!;
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.ExtraDepthMm = -0.02;              // 5 pasos más arriba, sin haber bajado antes
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(-25 + 5, c.ZSteps);
            Assert.Equal(-25 + 5, sim.ZSteps);

            c.ExtraDepthMm = -0.04;              // a medio trabajo: 10 pasos más arriba
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(-25 + 10, c.ZSteps);
            Assert.Equal(-25 + 10, sim.ZSteps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task GrblSubeElCorteSiLaCalibracionQuedoDeMas()
    {
        using var c = new GrblController(new MachineSettings { MachineKind = MachineKind.Grbl, GrblSpindleSpinUpS = 0 })
            { SimulationMode = true };
        Assert.True(await c.ConnectAsync());
        var sim = c.Simulator!;
        sim.Instant = true;
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.ExtraDepthMm = -0.02;
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(-0.08, sim.WorkZ, 3);
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(-0.08, sim.WorkZ, 3);
        }
        finally { File.Delete(path); }
    }

    // ---- GRBL (simulador) ----

    [Fact]
    public async Task GrblBajaLaProfundidadExtraYSePuedeCambiarAMedioTrabajo()
    {
        using var c = new GrblController(new MachineSettings { MachineKind = MachineKind.Grbl, GrblSpindleSpinUpS = 0 })
            { SimulationMode = true };
        Assert.True(await c.ConnectAsync());
        var sim = c.Simulator!;
        sim.Instant = true;
        string path = TempProgram(Job);
        try
        {
            c.LoadProgram(path);
            c.ExtraDepthMm = 0.02;
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.EsperandoHerramienta);
            Assert.Equal(5.0, sim.WorkX, 3);
            Assert.Equal(-0.12, sim.WorkZ, 3);

            c.ExtraDepthMm = 0.03;               // a medio trabajo: el siguiente corte (solo X) lleva la Z nueva
            c.StartOrResumeJob();
            await WaitForAsync(() => c.Status == MachineStatus.Terminado);
            Assert.Equal(10.0, sim.WorkX, 3);
            Assert.Equal(3.0, sim.WorkY, 3);
            Assert.Equal(-0.13, sim.WorkZ, 3);
            lock (sim.ReceivedLines)
            {
                Assert.Contains(sim.ReceivedLines, l => l.Replace(" ", "").StartsWith("G1Z-0.120"));
                Assert.Contains(sim.ReceivedLines, l => l.Replace(" ", "").StartsWith("G1X10.000Z-0.130"));
                // ya con la Z nueva puesta, el corte que sigue no repite Z
                Assert.Contains(sim.ReceivedLines, l => l.Replace(" ", "") == "G1Y3.000");
            }
        }
        finally { File.Delete(path); }
    }

    // ---- preset de ancho efectivo 0.3 ----

    [Fact]
    public void LasPasadasDeLosPresetsDeFabricaSeTraslapan()
    {
        var presets = CamPresetStore.Defaults();
        var p03 = presets.Single(p => Math.Abs(p.ToolMm - 0.3) < 1e-9);
        // con 0.25 solo se traslapaban 0.05 mm si el corte medía 0.3 justos; el corte real a
        // 0.10 de profundidad es más angosto y quedaba un hilo de cobre entre pasadas
        Assert.Equal(0.15, p03.StepMm, 6);
        Assert.Equal(new CamPreset().StepMm, p03.StepMm, 6);   // el mismo paso del preset probado
        Assert.Equal(new CamPreset().DepthMm, p03.DepthMm, 6);
    }
}
