using Tostatronic.Cnc.Produccion;
using static Tostatronic.Cnc.Tests.PlacasSinteticas;

namespace Tostatronic.Cnc.Tests;

public sealed class AlmacenProduccionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"prod_almacen_{Guid.NewGuid():N}");
    private readonly ConfiguracionProduccion _cfg;

    public AlmacenProduccionTests()
    {
        _cfg = new ConfiguracionProduccion { CarpetaDatos = _dir, UnSoloArchivo = false };
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
        catch (IOException) { }
    }

    private Trabajo RegistrarSimple(AlmacenProduccion almacen, string cliente = "Ana", int cantidad = 1, decimal baquelita = 0)
    {
        var a = CotizadorTests.Placa();
        return almacen.Registrar(a, Cotizador.Cotizar(a, _cfg, cantidad, baquelita), cliente, "55 1234 5678");
    }

    [Fact]
    public void RegistrarCreaLaCarpetaConElOriginalYLosProgramas()
    {
        string zip = Zip(PlacaLimpia());
        try
        {
            var a = AnalizadorFabricacion.Analizar(zip, _cfg);
            var almacen = new AlmacenProduccion(_cfg);
            var t = almacen.Registrar(a, Cotizador.Cotizar(a, _cfg), "Ana López", "(55) 1234-5678", fechaPromesa: new DateTime(2026, 12, 24));

            Assert.Equal("T-0001", t.Folio);
            Assert.Equal("5512345678", t.Telefono);
            Assert.Equal(EstadoTrabajo.Agendado, t.Estado);
            Assert.Equal(Path.Combine(_dir, "T-0001 - PlacaPrueba"), t.Carpeta);
            Assert.True(File.Exists(Path.Combine(t.Carpeta, "original", "Gerber_PlacaPrueba.zip")));
            Assert.All(t.Archivos, f => Assert.True(File.Exists(t.RutaDe(f)), f.Nombre));
            Assert.True(File.Exists(Path.Combine(t.Carpeta, "cnc", "PlacaPrueba_reporte.txt")));
            Assert.Equal("V-bit", t.Archivos[0].Herramienta);
            Assert.True(t.Archivos[^1].Opcional); // el contorno se escribe pero no se cobra
            Assert.Equal(t.Cotizacion.PrecioSugerido, t.PrecioFinal);
            Assert.Equal(new DateTime(2026, 12, 24), t.FechaPromesa);
        }
        finally { Borrar(zip); }
    }

    [Fact]
    public void LosFoliosSonConsecutivosYNoSeReutilizan()
    {
        var almacen = new AlmacenProduccion(_cfg);
        var t1 = RegistrarSimple(almacen);
        var t2 = RegistrarSimple(almacen);
        almacen.Cancelar(t2.Id, "el cliente se arrepintió");
        var t3 = RegistrarSimple(almacen);
        Assert.Equal(new[] { "T-0001", "T-0002", "T-0003" }, new[] { t1.Folio, t2.Folio, t3.Folio });
        Assert.Equal("T-0004", new AlmacenProduccion(_cfg).SiguienteFolio);
    }

    [Fact]
    public void LaColaRespetaElOrdenYSePuedeMover()
    {
        var almacen = new AlmacenProduccion(_cfg);
        var a = RegistrarSimple(almacen, "A");
        var b = RegistrarSimple(almacen, "B");
        var c = RegistrarSimple(almacen, "C");
        string Orden() => string.Concat(almacen.Cola().Select(t => t.Cliente));

        Assert.Equal("ABC", Orden());
        Assert.Equal(a.Id, almacen.Siguiente()!.Id);
        almacen.Subir(c.Id);
        Assert.Equal("ACB", Orden());
        almacen.Bajar(a.Id);
        Assert.Equal("CAB", Orden());
        almacen.Subir(c.Id); // ya es el primero: no pasa nada
        Assert.Equal("CAB", Orden());
        almacen.MoverA(b.Id, 0);
        Assert.Equal("BCA", Orden());
        almacen.MoverA(b.Id, 99);
        Assert.Equal("CAB", Orden());
        almacen.Cancelar(a.Id);
        Assert.Equal("CB", Orden());
        Assert.Contains(almacen.Historial(), t => t.Id == a.Id);
        Assert.Equal("CB", string.Concat(new AlmacenProduccion(_cfg).Cola().Select(t => t.Cliente)));
    }

    [Fact]
    public void AlTerminarLosProgramasObligatoriosPasaSoloAManufacturado()
    {
        string zip = Zip(PlacaLimpia());
        try
        {
            var a = AnalizadorFabricacion.Analizar(zip, _cfg);
            var almacen = new AlmacenProduccion(_cfg);
            var t = almacen.Registrar(a, Cotizador.Cotizar(a, _cfg), "Ana", "5512345678");
            var obligatorios = t.Archivos.Where(f => !f.Opcional).ToList();
            Assert.True(obligatorios.Count >= 2);

            Assert.False(almacen.MarcarArchivoHecho(t.Id, obligatorios[0].Nombre));
            Assert.Equal(EstadoTrabajo.EnProceso, t.Estado);
            Assert.NotNull(t.FechaInicio);
            for (int i = 1; i < obligatorios.Count - 1; i++)
                Assert.False(almacen.MarcarArchivoHecho(t.Id, obligatorios[i].Nombre));

            // el último, por su ruta completa (como lo hará la app cuando la máquina termine)
            string ruta = t.RutaDe(obligatorios[^1]);
            var marcado = almacen.MarcarArchivoHechoPorRuta(OperatingSystem.IsWindows() ? ruta.ToUpperInvariant() : ruta);
            Assert.NotNull(marcado);
            Assert.Equal(t.Id, marcado!.Trabajo.Id);
            Assert.True(marcado.PasoAManufacturado);
            Assert.Equal(EstadoTrabajo.Manufacturado, t.Estado);
            Assert.NotNull(t.FechaManufacturado);
            Assert.False(t.Archivos[^1].Hecho); // el contorno no hacía falta
            Assert.Empty(almacen.Cola());

            Assert.Null(almacen.MarcarArchivoHechoPorRuta(Path.Combine(_dir, "otro.nc")));
            Assert.Throws<ArgumentException>(() => almacen.MarcarArchivoHecho(t.Id, "no_existe.nc"));
        }
        finally { Borrar(zip); }
    }

    [Fact]
    public void TodoSeConservaAlVolverAAbrir()
    {
        var almacen = new AlmacenProduccion(_cfg);
        var t = RegistrarSimple(almacen, "Beto", cantidad: 2, baquelita: 15m);
        almacen.Iniciar(t.Id);
        almacen.MarcarManufacturado(t.Id);
        almacen.MarcarPagado(t.Id);
        almacen.MarcarNotificado(t.Id);
        almacen.CambiarPrecioFinal(t.Id, 45m);
        almacen.Modificar(t.Id, x => x.Notas = "lleva conector");
        almacen.RegistrarGasto("Caja de brocas", CategoriaGasto.Brocas, 85m, new DateTime(2026, 12, 1));

        var otra = new AlmacenProduccion(_cfg);
        Assert.Empty(otra.AvisosCarga);
        var r = Assert.Single(otra.Trabajos);
        Assert.Equal("Beto", r.Cliente);
        Assert.Equal(EstadoTrabajo.Manufacturado, r.Estado);
        Assert.True(r.Pagado);
        Assert.True(r.Notificado);
        Assert.Equal(45m, r.PrecioFinal);
        Assert.Equal(15m, r.Baquelita);
        Assert.Equal(2, r.Cantidad);
        Assert.Equal("lleva conector", r.Notas);
        Assert.Equal(t.Cotizacion.CostoTotal, r.Cotizacion.CostoTotal);
        Assert.Equal(45m * 2 + 15m, r.Total);
        var g = Assert.Single(otra.Gastos());
        Assert.Equal(85m, g.Monto);
        Assert.Equal(CategoriaGasto.Brocas, g.Categoria);
    }

    [Fact]
    public void UnJsonDanadoSeApartaYSeEmpiezaVacio()
    {
        var almacen = new AlmacenProduccion(_cfg);
        RegistrarSimple(almacen);
        RegistrarSimple(almacen);
        string ruta = Path.Combine(_dir, AlmacenProduccion.ArchivoTrabajos);
        File.WriteAllText(ruta, "{ \"Trabajos\": [ {{{ roto");
        File.WriteAllText(Path.Combine(_dir, AlmacenProduccion.ArchivoGastos), "[ roto");

        var otra = new AlmacenProduccion(_cfg);
        Assert.Empty(otra.Trabajos);
        Assert.Equal(2, otra.AvisosCarga.Count);
        Assert.Contains("dañado", otra.AvisosCarga[0]);
        Assert.True(File.Exists(ruta + ".corrupto"));
        Assert.Equal("{ \"Trabajos\": [ {{{ roto", File.ReadAllText(ruta + ".corrupto")); // no se pierde
        // aunque se perdió la lista, el folio no se reutiliza: las carpetas T-0001 y T-0002 siguen ahí
        Assert.Equal("T-0003", RegistrarSimple(otra).Folio);
    }

    [Fact]
    public void ElFondoDeMaquinaSumaLosTrabajosPagados()
    {
        var almacen = new AlmacenProduccion(_cfg);
        var t1 = RegistrarSimple(almacen, baquelita: 10m);
        var t2 = RegistrarSimple(almacen);
        RegistrarSimple(almacen); // sin pagar: no cuenta
        almacen.MarcarPagado(t1.Id);
        almacen.MarcarPagado(t2.Id);
        almacen.RegistrarGasto("Baquelita", CategoriaGasto.Baquelita, 40m);

        var r = almacen.Resumen();
        decimal consumibles = t1.Cotizacion.Consumibles; // ≈ 0.94 por pieza
        Assert.Equal(30m + 10m + 30m, r.Ingresos);
        Assert.Equal(40m, r.GastosRegistrados);
        Assert.Equal(30m, r.Utilidad);
        Assert.Equal(2 * consumibles, r.ConsumiblesEstimados);
        Assert.Equal(2 * (30m - consumibles), r.FondoAcumulado); // la baquelita no va al fondo
        Assert.Equal(5000m, r.FondoMeta);
        Assert.Equal(5000m - r.FondoAcumulado, r.FondoFaltante);
        Assert.Equal(r.FondoAcumulado / 2, r.AportePromedioPorTrabajo);
        Assert.Equal((int)Math.Ceiling(r.FondoFaltante / r.AportePromedioPorTrabajo), r.TrabajosFaltantesEstimados);
        Assert.Equal(Math.Round(r.FondoAcumulado / 5000m * 100m, 1), r.FondoPorcentaje);
        Assert.Equal(3, r.TrabajosPorEstado[EstadoTrabajo.Agendado]);
        Assert.Equal(2, r.TrabajosPagados);

        _cfg.PorcentajeUtilidadAlFondo = 50m;
        Assert.Equal(30m - consumibles, almacen.Resumen().FondoAcumulado);
    }

    [Fact]
    public void ElDesgasteSeAcumulaAlManufacturarYSeReiniciaConBrocaNueva()
    {
        var almacen = new AlmacenProduccion(_cfg);
        var t1 = RegistrarSimple(almacen, cantidad: 2); // 25 cm² × 2 piezas, 50 barrenos × 2
        var t2 = RegistrarSimple(almacen);
        almacen.MarcarManufacturado(t1.Id);
        almacen.MarcarEntregado(t1.Id); // no vuelve a sumar

        var r = almacen.Resumen();
        Assert.Equal(50.0, r.Cm2DesdeCambioDesbaste, 6);
        Assert.Equal(100, r.OrificiosDesdeCambioPerforacion);
        Assert.Equal(Math.Round(50.0 / 728 * 100, 1), r.VidaUsadaDesbastePct, 6);
        Assert.Equal(10.0, r.VidaUsadaPerforacionPct, 6);

        almacen.RegistrarCambioBroca(TipoBroca.Desbaste);
        almacen.MarcarEntregado(t2.Id); // entregar también lo marca manufacturado
        r = new AlmacenProduccion(_cfg).Resumen();
        Assert.Equal(25.0, r.Cm2DesdeCambioDesbaste, 6);
        Assert.Equal(150, r.OrificiosDesdeCambioPerforacion);
        Assert.NotNull(r.UltimoCambioDesbaste);
        Assert.Null(r.UltimoCambioPerforacion);
    }

    [Fact]
    public void ElTelefonoYElClienteSonObligatorios()
    {
        var almacen = new AlmacenProduccion(_cfg);
        var a = CotizadorTests.Placa();
        var c = Cotizador.Cotizar(a, _cfg);
        var ex = Assert.Throws<ArgumentException>(() => almacen.Registrar(a, c, "Ana", "12345"));
        Assert.Contains("10 dígitos", ex.Message);
        Assert.Throws<ArgumentException>(() => almacen.Registrar(a, c, "Ana", ""));
        Assert.Throws<ArgumentException>(() => almacen.Registrar(a, c, "  ", "5512345678"));
        Assert.Empty(almacen.Trabajos);
    }

    [Theory]
    [InlineData("5512345678")]
    [InlineData("(55) 1234-5678")]
    [InlineData("+52 55 1234 5678")]
    [InlineData("521 55 1234 5678")]
    public void ElTelefonoSeNormalizaADiezDigitos(string tel)
    {
        Assert.Equal("5512345678", Telefono.Normalizar(tel));
    }

    [Fact]
    public void UnaPlacaNoFabricableSoloSeRegistraForzando()
    {
        var almacen = new AlmacenProduccion(_cfg);
        var a = CotizadorTests.Placa();
        a.Hallazgos.Add(new Hallazgo(Severidad.Error, "REDES_PEGADAS", "pegadas"));
        var c = Cotizador.Cotizar(a, _cfg);
        Assert.Throws<InvalidOperationException>(() => almacen.Registrar(a, c, "Ana", "5512345678"));
        var t = almacen.Registrar(a, c, "Ana", "5512345678", forzar: true);
        Assert.Equal(Veredicto.NoFabricable, t.Veredicto);
        Assert.Contains("REDES_PEGADAS", t.Notas);
    }

    [Fact]
    public void ElEnlaceDeWhatsAppLlevaElPrefijoYElMensaje()
    {
        var almacen = new AlmacenProduccion(_cfg);
        var t = RegistrarSimple(almacen, "Ana María", cantidad: 2, baquelita: 20m);
        string msg = Notificador.Mensaje(t, _cfg);
        Assert.Contains("Ana María", msg);
        Assert.Contains("T-0001", msg);
        Assert.Contains("prueba", msg);
        Assert.Contains("$80", msg); // 30 × 2 + 20
        string link = Notificador.EnlaceWhatsApp(t, _cfg);
        Assert.StartsWith("https://wa.me/525512345678?text=", link);
        Assert.Contains("Ana%20Mar%C3%ADa", link);
        Assert.Equal(msg, Uri.UnescapeDataString(link[(link.IndexOf("text=") + 5)..]));
    }
}
