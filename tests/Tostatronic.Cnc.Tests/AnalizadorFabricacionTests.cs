using Tostatronic.Cnc.Cam.Board;
using Tostatronic.Cnc.Produccion;
using static Tostatronic.Cnc.Tests.PlacasSinteticas;

namespace Tostatronic.Cnc.Tests;

public class AnalizadorFabricacionTests
{
    /// <summary>Un archivo por herramienta: así se revisa cada programa por separado.</summary>
    private static readonly ConfiguracionProduccion Cfg = new() { UnSoloArchivo = false };

    private static Analisis Analizar((string, string)[] archivos, int? caras = null)
    {
        string zip = Zip(archivos);
        try { return AnalizadorFabricacion.Analizar(zip, Cfg, carasForzadas: caras); }
        finally { Borrar(zip); }
    }

    [Fact]
    public void UnaPlacaLimpiaEsFabricableSinAvisos()
    {
        var a = Analizar(PlacaLimpia());
        Assert.True(a.Legible);
        Assert.Equal(Veredicto.Fabricable, a.Veredicto);
        Assert.Equal("PlacaPrueba", a.Placa);
        Assert.Equal("EasyEDA", a.Cad);
        Assert.Equal(1, a.Caras);
        Assert.Equal(40.0, a.AnchoMm, 2);
        Assert.Equal(30.0, a.AltoMm, 2);
        Assert.True(a.Cabe);
        Assert.False(a.Girada);
        Assert.Equal(3, a.TotalBarrenos);
        Assert.Equal(new[] { new BarrenosDiametro(0.9, 2), new BarrenosDiametro(1.0, 1) }, a.Barrenos);
        Assert.DoesNotContain(a.Hallazgos, h => h.Severidad != Severidad.Info);
        var brocas = Assert.Single(a.Hallazgos, h => h.Codigo == "BROCAS");
        Assert.Contains("0.9 mm × 2, 1.0 mm × 1", brocas.Mensaje);
    }

    [Fact]
    public void LosProgramasVienenEnOrdenConSuHerramientaYElContornoEsOpcional()
    {
        var a = Analizar(PlacaLimpia());
        var cara = Assert.Single(a.CarasGeneradas);
        Assert.Equal(BoardFace.Bottom, cara.Cara);
        Assert.Equal("V-bit", cara.Archivos[0].Herramienta);
        Assert.Contains("aislamiento", cara.Archivos[0].Nombre);
        Assert.False(cara.Archivos[0].Opcional);
        Assert.StartsWith("broca ", cara.Archivos[1].Herramienta);
        Assert.Equal("fresa contorno", cara.Archivos[^1].Herramienta);
        Assert.True(cara.Archivos[^1].Opcional);
        Assert.All(cara.Archivos, f => Assert.StartsWith("(", f.Contenido.TrimStart()));
        Assert.Contains("reporte de validación", cara.Reporte);
        Assert.EndsWith("_reporte.txt", cara.NombreReporte);
    }

    /// <summary>Con la configuración tal como sale de fábrica (archivo único, separación mínima 0.25).</summary>
    private static Analisis ConDefaults((string, string)[] archivos)
    {
        string zip = PlacasSinteticas.Zip(archivos);
        try { return AnalizadorFabricacion.Analizar(zip, new ConfiguracionProduccion()); }
        finally { PlacasSinteticas.Borrar(zip); }
    }

    [Fact]
    public void PorOmisionSaleUnSoloProgramaConLosCambiosDeBrocaYElContornoAparte()
    {
        var a = ConDefaults(PlacaLimpia());
        var cara = Assert.Single(a.CarasGeneradas);
        Assert.Equal(2, cara.Archivos.Count);
        Assert.EndsWith("_completo.nc", cara.Archivos[0].Nombre);
        Assert.StartsWith("V-bit y luego brocas ", cara.Archivos[0].Herramienta);
        Assert.False(cara.Archivos[0].Opcional);
        Assert.Contains("M6", cara.Archivos[0].Contenido);
        Assert.True(cara.Archivos[1].Opcional); // el contorno
    }

    [Fact]
    public void UnaSeparacionIgualAlAnchoDeLaFresaNoSeAcepta()
    {
        // dos pistas a 0.20 mm justos: la fresa de 0.2 "pasa", pero el taller pide 0.25 como mínimo
        var justa = ConDefaults(PlacaCon(Ap(20, 1.5), Usar(20), Pad(10, 15), Pad(11.72, 15)));
        Assert.True(justa.Tiene("REDES_PEGADAS"));
        Assert.Equal(Veredicto.NoFabricable, justa.Veredicto);
        var holgada = ConDefaults(PlacaCon(Ap(20, 1.5), Usar(20), Pad(10, 15), Pad(11.80, 15)));
        Assert.False(holgada.Tiene("REDES_PEGADAS"));
        Assert.True(holgada.Tiene("SEPARACION_JUSTA"));
    }

    [Fact]
    public void ElTiempoSumaAislamientoBarrenosYCambios()
    {
        var a = Analizar(PlacaLimpia());
        var p = new Tostatronic.Cnc.Cam.Jobs.CamPreset();
        double aislamiento = a.AislamientoMm / p.FeedMmMin + a.Anillos * Cfg.SegundosPorBajadaAislamiento / 60;
        double barrenos = 3 * ((1.6 + 0.2 + 0.5) / 30.0 + 3 / 60.0);
        Assert.Equal(aislamiento, a.Tiempo.Aislamiento, 6);
        Assert.Equal(barrenos, a.Tiempo.Barrenos, 6);
        Assert.True(a.Tiempo.CambiosHerramienta >= 2.0); // al menos un cambio de V-bit a broca (120 s)
        Assert.Equal(a.Tiempo.Aislamiento + a.Tiempo.Barrenos + a.Tiempo.CambiosHerramienta, a.MinutosEstimados, 6);
        Assert.True(a.AislamientoMm > 0 && a.Anillos > 0);
    }

    [Fact]
    public void LaPlacaQueNoCabeEsNoFabricable()
    {
        var a = Analizar(new[]
        {
            ("Gerber_BottomLayer.GBL", Gerber(Ap(10, 1.8), Usar(10), Pad(10, 10), Pad(140, 140))),
            ("Gerber_BoardOutlineLayer.GKO", Contorno(150, 150)),
            ("Drill_PTH_Through.DRL", Taladro((0.9, 10, 10))),
        });
        Assert.Equal(Veredicto.NoFabricable, a.Veredicto);
        var h = Assert.Single(a.Hallazgos, x => x.Codigo == "NO_CABE"); // sin repetir el texto del motor
        Assert.Equal(Severidad.Error, h.Severidad);
        Assert.Contains("150.0 × 150.0", h.Mensaje);
        Assert.Equal("NO_CABE", a.Hallazgos[0].Codigo); // errores primero
    }

    [Fact]
    public void LaPlacaLargaSeGiraYSeAvisaComoInfo()
    {
        var a = Analizar(new[]
        {
            ("Gerber_BottomLayer.GBL", Gerber(Ap(10, 1.8), Usar(10), Pad(10, 10), Pad(110, 50))),
            ("Gerber_BoardOutlineLayer.GKO", Contorno(120, 60)),
            ("Drill_PTH_Through.DRL", Taladro((0.9, 10, 10))),
        });
        Assert.True(a.Girada);
        Assert.True(a.Cabe);
        Assert.Equal(60.0, a.AnchoMm, 2);
        Assert.Equal(120.0, a.AltoMm, 2);
        Assert.Equal(Severidad.Info, Assert.Single(a.Hallazgos, h => h.Codigo == "GIRADA").Severidad);
    }

    [Fact]
    public void LasRedesPegadasSonErrorConCoordenadas()
    {
        // dos pads de 1.5 a 0.1 mm: la punta de 0.2 no pasa entre ellos
        var a = Analizar(PlacaCon(Ap(20, 1.5), Usar(20), Pad(10, 15), Pad(11.6, 15)));
        Assert.Equal(Veredicto.NoFabricable, a.Veredicto);
        var h = Assert.Single(a.Hallazgos, x => x.Codigo == "REDES_PEGADAS");
        Assert.Equal(Severidad.Error, h.Severidad);
        Assert.NotNull(h.X);
        Assert.NotNull(h.Y);
        Assert.Contains("0.40", h.ComoResolver);
        Assert.DoesNotContain(a.Hallazgos, x => x.Codigo == "SEPARACION_JUSTA"); // el mismo lugar no se repite
    }

    [Fact]
    public void UnaSeparacionDe03EsJustaPeroFabricable()
    {
        var a = Analizar(PlacaCon(Ap(20, 1.5), Usar(20), Pad(10, 15), Pad(11.8, 15)));
        Assert.Equal(Veredicto.FabricableConAvisos, a.Veredicto);
        Assert.DoesNotContain(a.Hallazgos, x => x.Codigo == "REDES_PEGADAS");
        var h = Assert.Single(a.Hallazgos, x => x.Codigo == "SEPARACION_JUSTA");
        Assert.Equal(Severidad.Aviso, h.Severidad);
        Assert.Contains("hilo de cobre", h.Mensaje);
    }

    [Fact]
    public void UnaSeparacionHolgadaNoAvisa()
    {
        var a = Analizar(PlacaCon(Ap(20, 1.5), Usar(20), Pad(10, 15), Pad(12.1, 15)));
        Assert.Equal(Veredicto.Fabricable, a.Veredicto);
    }

    [Fact]
    public void UnaPistaDe02EsDelgada()
    {
        var a = Analizar(PlacaCon(Ap(20, 1.8), Ap(21, 0.2), Usar(20), Pad(8, 15), Pad(28, 15), Usar(21), Linea(8, 15, 28, 15)));
        var h = Assert.Single(a.Hallazgos, x => x.Codigo == "PISTA_DELGADA");
        Assert.Equal(Severidad.Aviso, h.Severidad);
        Assert.Contains("0.40", h.Mensaje);
        Assert.NotNull(h.X);
    }

    [Fact]
    public void PistasAnchasYPadsCuadradosNoSonPistaDelgada()
    {
        // pads rectangulares (esquinas vivas), pistas de 0.5 y de exactamente 0.40 mm
        var a = Analizar(PlacaCon(ApR(20, 2.0, 1.5), Ap(21, 0.5), Ap(22, 0.4), Usar(20), Pad(8, 15), Pad(28, 15), Pad(8, 22), Pad(28, 22),
                                  Usar(21), Linea(8, 15, 28, 15), Usar(22), Linea(8, 22, 28, 22), Linea(28, 22, 33, 27)));
        Assert.DoesNotContain(a.Hallazgos, x => x.Codigo == "PISTA_DELGADA");
    }

    [Fact]
    public void SinArchivoDeTaladroAvisaSinBarrenos()
    {
        var archivos = PlacaLimpia().Where(f => !f.Item1.EndsWith(".DRL")).ToArray();
        var a = Analizar(archivos);
        Assert.Equal(0, a.TotalBarrenos);
        Assert.Equal(Severidad.Aviso, Assert.Single(a.Hallazgos, h => h.Codigo == "SIN_BARRENOS").Severidad);
        Assert.Equal(Veredicto.FabricableConAvisos, a.Veredicto);
    }

    [Fact]
    public void BrocasChicasGrandesYMuchas()
    {
        var a = Analizar(new[]
        {
            ("Gerber_BottomLayer.GBL", Gerber(Ap(10, 4.5), Usar(10), Pad(5, 5), Pad(12, 5), Pad(19, 5), Pad(26, 5), Pad(33, 5), Pad(5, 15))),
            ("Gerber_BoardOutlineLayer.GKO", Contorno(40, 30)),
            ("Drill_PTH_Through.DRL", Taladro((0.3, 5, 5), (0.9, 12, 5), (1.2, 19, 5), (1.6, 26, 5), (2.0, 33, 5), (3.5, 5, 15))),
        });
        Assert.Contains("0.3 mm × 1", Assert.Single(a.Hallazgos, h => h.Codigo == "BROCA_CHICA").Mensaje);
        Assert.Contains("3.5 mm × 1", Assert.Single(a.Hallazgos, h => h.Codigo == "BROCA_GRANDE").Mensaje);
        Assert.Contains("6 brocas distintas", Assert.Single(a.Hallazgos, h => h.Codigo == "MUCHAS_BROCAS").Mensaje);
    }

    [Fact]
    public void DiametrosCasiIgualesCuentanComoUnaBroca()
    {
        var a = Analizar(new[]
        {
            ("Gerber_BottomLayer.GBL", Gerber(Ap(10, 1.8), Usar(10), Pad(5, 5), Pad(10, 5), Pad(15, 5), Pad(20, 5), Pad(25, 5), Pad(30, 5))),
            ("Gerber_BoardOutlineLayer.GKO", Contorno(40, 30)),
            ("Drill_PTH_Through.DRL", Taladro((0.8, 5, 5), (0.801, 10, 5), (0.841, 15, 5), (1.0, 20, 5), (1.016, 25, 5), (1.001, 30, 5))),
        });
        Assert.Equal(6, a.Barrenos.Count); // la lista conserva los diámetros reales
        Assert.DoesNotContain(a.Hallazgos, h => h.Codigo == "MUCHAS_BROCAS"); // pero son 0.8 y 1.0
    }

    [Fact]
    public void ElDemoDip8SeLeeYSeGeneraUnaCara()
    {
        var a = AnalizadorFabricacion.Analizar(Fixtures.GerberExample("Gerber_Demo_DIP8.zip"), Cfg);
        Assert.True(a.Legible);
        Assert.Equal(1, a.Caras);
        Assert.NotEqual(Veredicto.NoFabricable, a.Veredicto);
        Assert.True(a.TotalBarrenos >= 8);
        Assert.True(a.MinutosEstimados > 0);
        Assert.Single(a.CarasGeneradas);
    }

    [Fact]
    public void ElDemoDeDosCarasSeCotizaADosCarasConAviso()
    {
        var a = AnalizadorFabricacion.Analizar(Fixtures.GerberExample("Gerber_Demo_DosCaras.zip"), Cfg);
        Assert.Equal(2, a.Caras);
        Assert.Equal(2, a.CarasGeneradas.Count);
        var h = Assert.Single(a.Hallazgos, x => x.Codigo == "DOS_CARAS");
        Assert.Equal(Severidad.Aviso, h.Severidad);
        Assert.Contains("puentes de alambre", h.Mensaje);
    }

    [Fact]
    public void DosCarasForzadaAUnaSoloGeneraLaPrincipal()
    {
        var a = AnalizadorFabricacion.Analizar(Fixtures.GerberExample("Gerber_Demo_DosCaras.zip"), Cfg, carasForzadas: 1);
        Assert.Equal(1, a.Caras);
        Assert.Single(a.CarasGeneradas);
        Assert.Contains("puentes de alambre", Assert.Single(a.Hallazgos, x => x.Codigo == "DOS_CARAS").Mensaje);
    }

    [Fact]
    public void UnaCaraForzadaADosDuplicaElAislamiento()
    {
        var una = Analizar(PlacaLimpia());
        var dos = Analizar(PlacaLimpia(), caras: 2);
        Assert.Equal(2, dos.Caras);
        Assert.Single(dos.CarasGeneradas);
        Assert.Equal(2 * una.AislamientoMm, dos.AislamientoMm, 6);
        Assert.Equal(una.TotalBarrenos, dos.TotalBarrenos); // se taladra una sola vez
        Assert.Equal(Severidad.Info, Assert.Single(dos.Hallazgos, h => h.Codigo == "CARAS_FORZADAS").Severidad);
        Assert.Equal(Veredicto.Fabricable, dos.Veredicto);
    }

    [Fact]
    public void UnZipQueNoExisteNoLanzaYEsNoFabricable()
    {
        var a = AnalizadorFabricacion.Analizar(Path.Combine(Path.GetTempPath(), "no_existe_" + Guid.NewGuid() + ".zip"), Cfg);
        Assert.False(a.Legible);
        Assert.Equal(Veredicto.NoFabricable, a.Veredicto);
        Assert.Equal("NO_LEGIBLE", Assert.Single(a.Hallazgos).Codigo);
    }

    [Fact]
    public void UnZipDanadoNoLanzaYEsNoFabricable()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"prod_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string zip = Path.Combine(dir, "roto.zip");
        File.WriteAllBytes(zip, new byte[] { 0x50, 0x4B, 1, 2, 3, 4, 5, 6, 7 });
        try
        {
            var a = AnalizadorFabricacion.Analizar(zip, Cfg);
            Assert.Equal(Veredicto.NoFabricable, a.Veredicto);
            Assert.Equal("NO_LEGIBLE", Assert.Single(a.Hallazgos).Codigo);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void UnZipSinCobreNoLanzaYEsNoFabricable()
    {
        var a = Analizar(new[] { ("Drill_PTH_Through.DRL", Taladro((0.9, 5, 5))) });
        Assert.Equal(Veredicto.NoFabricable, a.Veredicto);
        var h = Assert.Single(a.Hallazgos);
        Assert.Equal("NO_LEGIBLE", h.Codigo);
        Assert.Contains("cobre", h.Mensaje);
    }

    [Fact]
    public void UnAvisoDelMotorQueNoSeReconoceSePasaComoMotor()
    {
        // herramienta sin diámetro: el motor avisa con un texto que el clasificador no conoce
        var archivos = PlacaLimpia().Select(f => f.Item1.EndsWith(".DRL")
            ? (f.Item1, "M48\nMETRIC,LZ\n%\nT05\nX5.0Y5.0\nM30\n")
            : f).ToArray();
        var a = Analizar(archivos);
        var h = Assert.Single(a.Hallazgos, x => x.Codigo == ClasificadorAvisosMotor.Desconocido);
        Assert.Equal(Severidad.Aviso, h.Severidad);
        Assert.Contains("sin diámetro definido", h.Mensaje);
    }
}
