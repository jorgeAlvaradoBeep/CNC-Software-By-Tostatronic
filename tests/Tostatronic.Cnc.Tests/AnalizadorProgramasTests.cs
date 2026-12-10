using System.IO.Compression;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.Tests;

/// <summary>Trabajos registrados desde una carpeta (o ZIP) que trae solo los programas de CNC ya hechos.</summary>
public sealed class AnalizadorProgramasTests : IDisposable
{
    private readonly string _raiz = Path.Combine(Path.GetTempPath(), $"prod_programas_{Guid.NewGuid():N}");
    private readonly ConfiguracionProduccion _cfg;

    public AnalizadorProgramasTests()
    {
        Directory.CreateDirectory(_raiz);
        _cfg = new ConfiguracionProduccion { CarpetaDatos = Path.Combine(_raiz, "datos"), UnSoloArchivo = false };
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_raiz)) Directory.Delete(_raiz, true); }
        catch (IOException) { }
    }

    // un rectángulo de 40 × 30 mm a 150 mm/min: 140 mm de corte, una bajada
    private const string Aislamiento = """
        ( mi placa - Aislamiento )
        G21 G90 G17 G94
        G0 Z5.000
        M3 S10000
        G0 Z2.000
        G0 X10.000 Y10.000
        G1 Z-0.100 F60
        G1 X50.000 Y10.000 F150
        G1 X50.000 Y40.000
        G1 X10.000 Y40.000
        G1 X10.000 Y10.000
        G0 Z5.000
        M5
        G0 X0 Y0
        M2
        """;

    // tres barrenos de 0.8 mm: baja de 0.5 a -1.8 (2.3 mm) a 60 mm/min
    private const string Barrenos = """
        ( mi placa - Barrenos broca 0.8 mm )
        G21 G90 G17 G94
        G0 Z5.000
        M3 S10000
        G0 X12.000 Y12.000
        G0 Z0.500
        G1 Z-1.800 F60
        G0 Z2.000
        G0 X20.000 Y12.000
        G0 Z0.500
        G1 Z-1.800 F60
        G0 Z2.000
        G0 X20.000 Y30.000
        G0 Z0.500
        G1 Z-1.800 F60
        G0 Z2.000
        G0 Z5.000
        M5
        G0 X0 Y0
        M2
        """;

    private const string Contorno = """
        ( mi placa - Contorno )
        G0 Z2.000
        G0 X0.000 Y0.000
        G1 Z-0.600 F60
        G1 X60.000 Y0.000 F100
        G1 X60.000 Y50.000
        G1 X0.000 Y50.000
        G1 X0.000 Y0.000
        G0 Z5.000
        M2
        """;

    private string Carpeta(string nombre, params (string Archivo, string Texto)[] archivos)
    {
        string dir = Path.Combine(_raiz, nombre);
        Directory.CreateDirectory(dir);
        foreach (var (archivo, texto) in archivos) File.WriteAllText(Path.Combine(dir, archivo), texto);
        return dir;
    }

    [Fact]
    public void UnaCarpetaConSoloProgramasSeAnalizaSinGerber()
    {
        string dir = Carpeta("mi placa",
            ("placa_2_barrenos_0.8mm.nc", Barrenos), ("placa_3_contorno.nc", Contorno), ("placa_1_aislamiento.nc", Aislamiento));

        var a = AnalizadorFabricacion.Analizar(dir, _cfg);

        Assert.True(a.Legible);
        Assert.Equal(Veredicto.FabricableConAvisos, a.Veredicto);
        Assert.True(a.Tiene("SOLO_PROGRAMAS"));
        Assert.Equal("mi_placa", a.Placa);
        Assert.Equal(1, a.Caras);
        Assert.True(a.Cabe);

        // la medida sale de los cortes (incluido el contorno), contando desde el cero
        Assert.Equal(60, a.AnchoMm, 2);
        Assert.Equal(50, a.AltoMm, 2);

        Assert.Equal(3, a.TotalBarrenos);
        var b = Assert.Single(a.Barrenos);
        Assert.Equal(0.8, b.DiametroMm, 3);
        Assert.Equal(3, b.Cantidad);

        // tiempo con las fórmulas de siempre; el contorno no cuenta
        Assert.Equal(1, a.Anillos);
        Assert.Equal(140, a.AislamientoMm, 3);
        Assert.Equal(140 / 150.0 + _cfg.SegundosPorBajadaAislamiento / 60.0, a.Tiempo.Aislamiento, 6);
        Assert.Equal(3 * (2.3 / 60.0 + _cfg.SegundosExtraPorBarreno / 60.0), a.Tiempo.Barrenos, 6);
        Assert.Equal(_cfg.SegundosPorCambioHerramienta / 60.0, a.Tiempo.CambiosHerramienta, 6);

        // programas en orden de uso, tal cual
        var archivos = Assert.Single(a.CarasGeneradas).Archivos;
        Assert.Equal(new[] { "placa_1_aislamiento.nc", "placa_2_barrenos_0.8mm.nc", "placa_3_contorno.nc" }, archivos.Select(f => f.Nombre));
        Assert.Equal(new[] { "V-bit", "broca 0.8 mm", "fresa contorno" }, archivos.Select(f => f.Herramienta));
        Assert.Equal(new[] { false, false, true }, archivos.Select(f => f.Opcional));
        Assert.Equal(Aislamiento, archivos[0].Contenido);
    }

    [Fact]
    public void SeRegistraConSusProgramasTalCual()
    {
        string dir = Carpeta("placa cliente", ("a_aislamiento.nc", Aislamiento), ("b_barrenos.nc", Barrenos));
        var a = AnalizadorFabricacion.Analizar(dir, _cfg);
        var almacen = new AlmacenProduccion(_cfg);

        var t = almacen.Registrar(a, Cotizador.Cotizar(a, _cfg), "Ana", "55 1234 5678");

        Assert.Equal(1, t.Caras);
        Assert.Equal(3, t.Barrenos);
        Assert.Equal(2, t.Archivos.Count);
        Assert.All(t.Archivos, f => Assert.True(File.Exists(t.RutaDe(f)), f.Nombre));
        Assert.Equal(Aislamiento, File.ReadAllText(Path.Combine(t.Carpeta, "cnc", "a_aislamiento.nc")));
        Assert.True(File.Exists(Path.Combine(t.Carpeta, "original", "placa cliente", "b_barrenos.nc")));
        Assert.Equal("a_aislamiento.nc", t.SiguientePendiente()!.Nombre);
    }

    [Fact]
    public void UnZipConSoloProgramasTambienSirve()
    {
        // así viaja el original al servidor: la carpeta comprimida
        string zip = Path.Combine(_raiz, "placa.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("a_aislamiento.nc").Open())) w.Write(Aislamiento);
            using (var w = new StreamWriter(z.CreateEntry("b_barrenos.nc").Open())) w.Write(Barrenos);
        }

        var a = AnalizadorFabricacion.Analizar(zip, _cfg);

        Assert.True(a.Legible);
        Assert.True(a.Tiene("SOLO_PROGRAMAS"));
        Assert.Equal("placa", a.Placa);
        Assert.Equal(new[] { "a_aislamiento.nc", "b_barrenos.nc" }, a.CarasGeneradas[0].Archivos.Select(f => f.Nombre));
    }

    [Fact]
    public void UnArchivoConCambiosDeHerramientaCuentaCadaBroca()
    {
        string completo = """
            ( placa - Aislamiento y barrenos )
            ( Herramientas: 1 V-bit 0.2 mm, 2 broca 0.8 mm, 3 broca 1 mm )
            G0 Z2.000
            G0 X10.000 Y10.000
            G1 Z-0.100 F60
            G1 X30.000 Y10.000 F150
            M5
            G0 Z25.000
            ( CAMBIO DE HERRAMIENTA: broca 0.8 mm - 2 barrenos )
            T2 M6
            M0
            G0 X12.000 Y12.000
            G0 Z0.500
            G1 Z-1.800 F60
            G0 Z2.000
            G0 X20.000 Y12.000
            G0 Z0.500
            G1 Z-1.800 F60
            G0 Z2.000
            M5
            G0 Z25.000
            ( CAMBIO DE HERRAMIENTA: broca 1 mm - 1 barreno )
            T3 M6
            M0
            G0 X25.000 Y20.000
            G0 Z0.500
            G1 Z-1.800 F60
            G0 Z2.000
            M2
            """;
        string dir = Carpeta("combinado", ("placa_completo.nc", completo));

        var a = AnalizadorFabricacion.Analizar(dir, _cfg);

        Assert.Equal(3, a.TotalBarrenos);
        Assert.Equal(new[] { 0.8, 1.0 }, a.Barrenos.Select(b => b.DiametroMm));
        Assert.Equal(new[] { 2, 1 }, a.Barrenos.Select(b => b.Cantidad));
        Assert.Equal(2 * _cfg.SegundosPorCambioHerramienta / 60.0, a.Tiempo.CambiosHerramienta, 6);
        Assert.Equal("varias herramientas (pausa en cada cambio)", a.CarasGeneradas[0].Archivos[0].Herramienta);
    }

    [Fact]
    public void SiNoCabeOUnProgramaEstaMalNoEsFabricable()
    {
        string grande = Aislamiento.Replace("X50.000", "X150.000");
        var a = AnalizadorFabricacion.Analizar(Carpeta("grande", ("aislamiento.nc", grande)), _cfg);
        Assert.True(a.Tiene("NO_CABE"));
        Assert.Equal(Veredicto.NoFabricable, a.Veredicto);

        var b = AnalizadorFabricacion.Analizar(
            Carpeta("mala", ("aislamiento.nc", Aislamiento), ("arco.nc", "G0 X0 Y0\nG18\nG2 X5 Y5\n")), _cfg);
        Assert.True(b.Legible);
        Assert.True(b.Tiene("PROGRAMA_INVALIDO"));
        Assert.Equal(Veredicto.NoFabricable, b.Veredicto);
    }

    [Fact]
    public void SiLaCarpetaTraeElCobreSeAnalizaComoPlaca()
    {
        // programas viejos junto a un Gerber de cobre: manda la placa (aquí el Gerber está vacío y no se puede leer)
        string dir = Carpeta("mixta", ("aislamiento.nc", Aislamiento), ("placa.gbl", ""));
        var a = AnalizadorFabricacion.Analizar(dir, _cfg);
        Assert.False(a.Tiene("SOLO_PROGRAMAS"));
    }
}
