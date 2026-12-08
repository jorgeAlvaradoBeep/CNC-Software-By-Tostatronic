using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.Tests;

public class CotizadorTests
{
    private static readonly ConfiguracionProduccion Cfg = new();

    /// <summary>Placa de prueba con números redondos: 5×5 cm, 50 barrenos, 20 minutos.</summary>
    internal static Analisis Placa(double anchoMm = 50, double altoMm = 50, int caras = 1, int barrenos = 50, double minutos = 20) => new()
    {
        Legible = true,
        Placa = "prueba",
        Cad = "KiCad",
        AnchoMm = anchoMm,
        AltoMm = altoMm,
        Caras = caras,
        Cabe = true,
        TotalBarrenos = barrenos,
        Tiempo = new TiempoEstimado { Aislamiento = minutos },
    };

    private static void Cerca(double esperado, decimal real, int decimales = 4) =>
        Assert.Equal(esperado, (double)real, decimales);

    [Fact]
    public void ElDesgloseCuadraConLaCuentaAMano()
    {
        var c = Cotizador.Cotizar(Placa(), Cfg);
        Cerca(25.0 / 728 * 15, c.DesgasteBrocaDesbaste);    // 0.5151
        Cerca(0.425, c.BrocasPerforacion);                  // 50/1000 × 8.5
        Cerca(20.0 * 5000 / 18000, c.AmortizacionMaquina);  // 5.5556
        double costo = 25.0 / 728 * 15 + 0.425 + 20.0 * 5000 / 18000;
        Cerca(costo, c.CostoTotal);
        Cerca(costo * 1.3, c.PrecioMinimo);
        Assert.Equal(30m, c.PrecioTarifa);
        Assert.Equal("5×5 cm", c.TarifaAplicada);
        Assert.Equal(30m, c.PrecioSugerido);
        Assert.Equal((double)Math.Round((30 - costo) / costo * 100, 1), (double)c.MargenPct, 1);
        Assert.Equal(30m, c.Total);
        Assert.Equal(25.0, c.AreaCm2, 6);
        Cerca(25.0 / 728 * 15 + 0.425, c.Consumibles);
    }

    [Theory]
    [InlineData(5, 5, 30)]
    [InlineData(6, 4, 50)]
    [InlineData(4, 6, 50)]
    [InlineData(10, 5, 50)]
    [InlineData(10, 10, 80)]
    [InlineData(14, 10, 100)]
    [InlineData(10, 14, 100)]
    public void SeAplicaLaTarifaMasBarataDondeCabe(double anchoCm, double altoCm, int precio)
    {
        var (p, _) = Cotizador.PrecioPorMedida(anchoCm, altoCm, Cfg);
        Assert.Equal(precio, p);
    }

    [Fact]
    public void SiNoCabeEnNingunaTarifaEsProporcionalAlArea()
    {
        var (p, nombre) = Cotizador.PrecioPorMedida(16, 10, Cfg);
        Cerca(100.0 / 150 * 160, p);
        Assert.Contains("proporcional", nombre);
    }

    [Fact]
    public void DobleCaraMultiplicaLaTarifa()
    {
        var c = Cotizador.Cotizar(Placa(caras: 2), Cfg);
        Assert.Equal(60m, c.PrecioTarifa);
        Assert.Equal(60m, c.PrecioSugerido);
        Assert.Contains("dos caras", c.TarifaAplicada);
        Cerca(25.0 * 2 / 728 * 15, c.DesgasteBrocaDesbaste); // dos caras fresadas
    }

    [Fact]
    public void ElPrecioMinimoLeGanaALaTarifaCuandoElCostoEsAlto()
    {
        var c = Cotizador.Cotizar(Placa(minutos: 200), Cfg);
        double costo = 25.0 / 728 * 15 + 0.425 + 200.0 * 5000 / 18000; // 56.50
        Cerca(costo * 1.3, c.PrecioMinimo);                           // 73.45
        Assert.Equal(75m, c.PrecioSugerido);                         // redondeado hacia arriba a $5
        Assert.True(c.MargenPct >= 30m);
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(30.01, 35)]
    [InlineData(34.99, 35)]
    [InlineData(0, 0)]
    public void SeRedondeaHaciaArribaAMultiploDeCinco(double precio, int esperado)
    {
        Assert.Equal(esperado, Cotizador.RedondearArriba((decimal)precio));
    }

    [Fact]
    public void LaBaquelitaVaAparteYNoEntraAlMargen()
    {
        var sin = Cotizador.Cotizar(Placa(), Cfg);
        var con = Cotizador.Cotizar(Placa(), Cfg, cantidad: 3, baquelita: 20m);
        Assert.Equal(sin.MargenPct, con.MargenPct);
        Assert.Equal(sin.PrecioSugerido, con.PrecioSugerido);
        Assert.Equal(30m * 3 + 20m, con.Total);
        Assert.Equal(20m, con.Baquelita);
    }

    [Fact]
    public void SeRecalculaElMargenConUnPrecioEscritoAMano()
    {
        var c = Cotizador.Cotizar(Placa(), Cfg);
        double costo = (double)c.CostoTotal;
        Assert.Equal(Math.Round((25 - costo) / costo * 100, 1), (double)c.MargenPara(25m), 1);
        Assert.True(c.RespetaMinimo(25m));
        Assert.False(c.RespetaMinimo(5m));
        Assert.Equal(25m + 0m, c.TotalPara(25m));
    }

    [Fact]
    public void LasTarifasSonEditables()
    {
        var cfg = new ConfiguracionProduccion { Tarifas = new() { new Tarifa(5, 5, 40m) } };
        Assert.Equal(40m, Cotizador.Cotizar(Placa(), cfg).PrecioTarifa);
    }

    [Fact]
    public void LaConfiguracionSeGuardaYSeLeeYToleraArchivoDanado()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"prod_{Guid.NewGuid():N}");
        string ruta = Path.Combine(dir, "produccion.json");
        try
        {
            var cfg = new ConfiguracionProduccion { CostoMaquina = 7000m, MargenMinimoPct = 40m };
            cfg.Tarifas.Add(new Tarifa(15, 15, 150m));
            cfg.Save(ruta);
            var leida = ConfiguracionProduccion.Load(ruta);
            Assert.Equal(7000m, leida.CostoMaquina);
            Assert.Equal(40m, leida.MargenMinimoPct);
            Assert.Equal(5, leida.Tarifas.Count);
            Assert.Contains("\"CostoMaquina\": 7000", File.ReadAllText(ruta));

            File.WriteAllText(ruta, "{ esto no es json");
            var defaults = ConfiguracionProduccion.Load(ruta);
            Assert.Equal(5000m, defaults.CostoMaquina);
            Assert.Equal(4, defaults.Tarifas.Count);
            Assert.Equal(5000m, ConfiguracionProduccion.Load(Path.Combine(dir, "no_existe.json")).CostoMaquina);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
