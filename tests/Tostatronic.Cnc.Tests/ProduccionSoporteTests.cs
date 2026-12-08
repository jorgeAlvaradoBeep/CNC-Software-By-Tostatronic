using Tostatronic.Cnc.Produccion;
using static Tostatronic.Cnc.Tests.PlacasSinteticas;

namespace Tostatronic.Cnc.Tests;

/// <summary>Lo que la interfaz de Producción usa de la librería: reporte al cliente, validación de la
/// configuración, carpeta redirigida, búsqueda por ruta y desmarcar programas.</summary>
public sealed class ProduccionSoporteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"prod_soporte_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
        catch (IOException) { }
    }

    private static Analisis ConHallazgos(params Hallazgo[] h)
    {
        var a = CotizadorTests.Placa(45.2, 30.1);
        a.Placa = "Sensor";
        a.Hallazgos.AddRange(h);
        a.Barrenos = new List<BarrenosDiametro> { new(0.9, 10), new(1.016, 2) };
        return a;
    }

    [Fact]
    public void ElReporteParaElClienteTraeVeredictoErroresYAvisosConComoResolver()
    {
        var a = ConHallazgos(
            new Hallazgo(Severidad.Error, "REDES_PEGADAS", "2 lugares donde dos redes quedan pegadas.", "Sube la separación a 0.40 mm."),
            new Hallazgo(Severidad.Aviso, "PISTA_DELGADA", "3 tramos delgados.", "Ensancha las pistas."),
            new Hallazgo(Severidad.Info, "BROCAS", "Barrenos: 0.9 mm × 10.", ""));

        string t = ReporteCliente.Texto(a);

        Assert.Contains("\"Sensor\"", t);
        Assert.Contains("NO FABRICABLE", t);
        Assert.Contains("45.2 × 30.1 mm", t);
        Assert.Contains("2 lugares donde dos redes quedan pegadas.", t);
        Assert.Contains("Cómo resolver: Sube la separación a 0.40 mm.", t);
        Assert.Contains("3 tramos delgados.", t);
        Assert.Contains("Cómo resolver: Ensancha las pistas.", t);
        Assert.True(t.IndexOf("ERRORES", StringComparison.Ordinal) < t.IndexOf("AVISOS", StringComparison.Ordinal));
        Assert.DoesNotContain("Barrenos: 0.9", t);      // lo Info no se le manda al cliente
        Assert.DoesNotContain("REDES_PEGADAS", t);      // ni los códigos internos
    }

    [Fact]
    public void ElReporteDeUnaPlacaSinProblemasLoDiceClaro()
    {
        string t = ReporteCliente.Texto(ConHallazgos());
        Assert.Contains("FABRICABLE", t);
        Assert.Contains("Todo en orden", t);
        Assert.DoesNotContain("ERRORES", t);
        Assert.DoesNotContain("AVISOS", t);
    }

    [Fact]
    public void LasBrocasSeListanConSuDiametroReal()
    {
        Assert.Equal("0.9 mm × 10, 1.016 mm × 2", ReporteCliente.Brocas(ConHallazgos()));
        Assert.Equal("sin barrenos", ReporteCliente.Brocas(CotizadorTests.Placa()));
    }

    [Fact]
    public void LaConfiguracionPorDefectoEsValidaYLosNumerosMalosSeReportan()
    {
        Assert.Empty(new ConfiguracionProduccion().Validar());

        var c = new ConfiguracionProduccion
        {
            CostoMaquina = 0,
            VidaBrocaDesbasteCm2 = -1,
            PorcentajeUtilidadAlFondo = 120,
            SeparacionMinimaMm = 0.5,
            SeparacionRecomendadaMm = 0.4,
            PrefijoPais = "+52",
            Tarifas = new List<Tarifa> { new(10, 0, 50m) },
        };
        var p = c.Validar();
        Assert.Contains(p, x => x.Contains("costo de la máquina"));
        Assert.Contains(p, x => x.Contains("vida de la broca de desbaste"));
        Assert.Contains(p, x => x.Contains("fondo"));
        Assert.Contains(p, x => x.Contains("recomendada no puede ser menor"));
        Assert.Contains(p, x => x.Contains("prefijo"));
        Assert.Contains(p, x => x.Contains("tarifa 1"));
        Assert.Contains("Hace falta al menos una tarifa.", new ConfiguracionProduccion { Tarifas = new() }.Validar());
    }

    [Fact]
    public void LaVariableDeEntornoRedirigeLaConfiguracionYLosDatos()
    {
        string? antes = Environment.GetEnvironmentVariable(ConfiguracionProduccion.VariableDirectorio);
        try
        {
            Environment.SetEnvironmentVariable(ConfiguracionProduccion.VariableDirectorio, _dir);
            Assert.Equal(Path.Combine(_dir, "produccion.json"), ConfiguracionProduccion.RutaDefault);
            Assert.Equal(Path.Combine(_dir, "Produccion"), ConfiguracionProduccion.CarpetaDatosDefault);

            // guardar y leer sin ruta usa la carpeta redirigida
            var cfg = ConfiguracionProduccion.Load();
            Assert.Equal(Path.Combine(_dir, "Produccion"), cfg.CarpetaDatos);
            cfg.CostoMaquina = 7777m;
            cfg.Save();
            Assert.True(File.Exists(Path.Combine(_dir, "produccion.json")));
            Assert.Equal(7777m, ConfiguracionProduccion.Load().CostoMaquina);

            Environment.SetEnvironmentVariable(ConfiguracionProduccion.VariableDirectorio, null);
            Assert.NotEqual(Path.Combine(_dir, "produccion.json"), ConfiguracionProduccion.RutaDefault);
            Assert.Null(ConfiguracionProduccion.DirectorioRedirigido);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ConfiguracionProduccion.VariableDirectorio, antes);
        }
    }

    [Fact]
    public void BuscarPorRutaNoMarcaYDesmarcarQuitaLaMarca()
    {
        var cfg = new ConfiguracionProduccion { CarpetaDatos = _dir, UnSoloArchivo = false };
        string zip = Zip(PlacaLimpia());
        try
        {
            var a = AnalizadorFabricacion.Analizar(zip, cfg);
            var almacen = new AlmacenProduccion(cfg);
            var t = almacen.Registrar(a, Cotizador.Cotizar(a, cfg), "Ana", "5512345678");
            var primero = t.Archivos[0];
            string ruta = t.RutaDe(primero);

            var hallado = almacen.BuscarPorRuta(ruta.ToLowerInvariant());
            Assert.NotNull(hallado);
            Assert.Equal(t.Id, hallado!.Value.Trabajo.Id);
            Assert.Equal(primero.Nombre, hallado.Value.Archivo.Nombre);
            Assert.False(primero.Hecho);
            Assert.Equal(EstadoTrabajo.Agendado, t.Estado);
            Assert.Null(almacen.BuscarPorRuta(Path.Combine(_dir, "otro.nc")));
            Assert.Null(almacen.BuscarPorRuta(""));

            Assert.Same(primero, t.SiguientePendiente());
            almacen.MarcarArchivoHecho(t.Id, primero.Nombre);
            Assert.True(primero.Hecho);
            Assert.NotSame(primero, t.SiguientePendiente());

            almacen.DesmarcarArchivoHecho(t.Id, primero.Nombre);
            Assert.False(primero.Hecho);
            Assert.Null(primero.FechaHecho);
            Assert.False(new AlmacenProduccion(cfg).Obtener(t.Id).Archivos[0].Hecho); // quedó guardado
            Assert.Throws<ArgumentException>(() => almacen.DesmarcarArchivoHecho(t.Id, "no_existe.nc"));
        }
        finally { Borrar(zip); }
    }

    [Fact]
    public void LaPromesaVencidaSoloCuentaEnLaCola()
    {
        var hoy = new DateTime(2026, 12, 7, 15, 0, 0);
        var t = new Trabajo { FechaPromesa = new DateTime(2026, 12, 6) };
        Assert.True(t.PromesaVencida(hoy));
        t.FechaPromesa = new DateTime(2026, 12, 7);
        Assert.False(t.PromesaVencida(hoy)); // vence hoy: todavía no
        t.FechaPromesa = new DateTime(2026, 12, 1);
        t.Estado = EstadoTrabajo.Entregado;
        Assert.False(t.PromesaVencida(hoy));
        Assert.False(new Trabajo().PromesaVencida(hoy));
    }
}
