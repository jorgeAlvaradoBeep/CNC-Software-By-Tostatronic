using System.Text.Json;
using System.Text.Json.Nodes;
using Tostatronic.Cnc.Produccion;
using static Tostatronic.Cnc.Tests.PlacasSinteticas;

namespace Tostatronic.Cnc.Tests;

public sealed class SincronizacionRemotaTests : IDisposable
{
    private readonly List<string> _dirs = new();
    private readonly List<string> _zips = new();
    private readonly ServidorFalso _srv = new();

    public void Dispose()
    {
        foreach (var d in _dirs)
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch (IOException) { }
        foreach (var z in _zips) Borrar(z);
    }

    private string Dir(string nombre)
    {
        string d = Path.Combine(Path.GetTempPath(), $"prod_sync_{nombre}_{Guid.NewGuid():N}");
        _dirs.Add(d);
        return d;
    }

    private static ConfiguracionProduccion CfgRemota(string dir, ServidorFalso srv, string sucursal) => new()
    {
        CarpetaDatos = dir,
        UnSoloArchivo = false,
        ModoDatos = ModoDatos.Remoto,
        ServidorUrl = srv.Base + "/",
        ServidorSucursal = sucursal,
        ServidorUsuario = "taller",
    };

    private static AlmacenProduccion Abrir(ConfiguracionProduccion cfg, ServidorFalso srv, string secreto = "secreta")
    {
        var s = new SecretosEnMemoria();
        s.Guardar(SecretosServidor.Nombre(cfg.ServidorAutenticacion), secreto);
        return new AlmacenProduccion(cfg, ClienteServidor.Crear(cfg, s, srv));
    }

    private AlmacenProduccion Sucursal(string nombre, ServidorFalso? srv = null, string? dir = null) =>
        Abrir(CfgRemota(dir ?? Dir(nombre), srv ?? _srv, nombre), srv ?? _srv);

    private static Task<Trabajo> Registrar(AlmacenProduccion a, string cliente = "Ana")
    {
        var an = CotizadorTests.Placa();
        return a.RegistrarAsync(an, Cotizador.Cotizar(an, a.Configuracion), cliente, "5512345678");
    }

    private Task<Trabajo> RegistrarConZip(AlmacenProduccion a, string cliente = "Ana")
    {
        string zip = Zip(PlacaLimpia());
        _zips.Add(zip);
        var an = AnalizadorFabricacion.Analizar(zip, a.Configuracion);
        return a.RegistrarAsync(an, Cotizador.Cotizar(an, a.Configuracion), cliente, "5512345678");
    }

    private static async Task<ResultadoSincronizacion> Sync(AlmacenProduccion a)
    {
        var r = await a.SincronizarAsync();
        Assert.True(r.Conectado, r.Error);
        return r;
    }

    [Fact]
    public async Task DosSucursalesConvergenEnLaMismaColaConLosMismosFolios()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        var t1 = await Registrar(a, "Uno");
        var t2 = await Registrar(a, "Dos");
        await Sync(a);

        var rb = await Sync(b);
        Assert.True(rb.Bajados >= 2);
        Assert.Equal(new[] { "Uno", "Dos" }, b.Cola().Select(t => t.Cliente));
        Assert.Equal(new[] { t1.Folio, t2.Folio }, b.Cola().Select(t => t.Folio));
        Assert.Equal("centro", b.Buscar(t1.Id)!.Sucursal);
        Assert.StartsWith(b.Carpeta, b.Buscar(t1.Id)!.Carpeta); // la carpeta se resuelve en ESTA computadora

        // B lo inicia y lo sube a la cola; A lo ve
        b.Iniciar(t2.Id);
        b.Subir(t2.Id);
        await Sync(b);
        await Sync(a);
        Assert.Equal(EstadoTrabajo.EnProceso, a.Buscar(t2.Id)!.Estado);
        Assert.Equal(new[] { "Dos", "Uno" }, a.Cola().Select(t => t.Cliente));
        Assert.Equal(0, a.Remoto!.ContarPendientes());
        Assert.Equal(0, b.Remoto!.ContarPendientes());
    }

    [Fact]
    public async Task SiLasDosEditanElMismoTrabajoGanaElPrimeroEnSubirYElOtroRecibeAviso()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        var t = await Registrar(a);
        await Sync(a);
        await Sync(b);

        a.Modificar(t.Id, x => x.Notas = "de A");
        b.Modificar(t.Id, x => x.Notas = "de B");
        await Sync(a); // A sube primero
        var rb = await Sync(b);

        Assert.Equal("de A", b.Buscar(t.Id)!.Notas);
        var aviso = Assert.Single(rb.Conflictos);
        Assert.Contains(t.Folio, aviso);
        Assert.Contains("se cargó su versión", aviso);
        Assert.Equal(0, b.Remoto!.ContarPendientes());
        await Sync(a);
        Assert.Equal("de A", a.Buscar(t.Id)!.Notas);
    }

    [Fact]
    public async Task Un409AlSubirCargaLaVersionDelServidorYAvisa()
    {
        var a = Sucursal("centro");
        var t = await Registrar(a);
        await Sync(a);
        a.Modificar(t.Id, x => x.Notas = "local");
        // otra sucursal sube su cambio justo después de que A bajó los cambios y antes de que suba
        _srv.DespuesDeCambios = () =>
        {
            _srv.DespuesDeCambios = null;
            _srv.CambiarTrabajo(t.Id, n => n["Notas"] = "de la otra");
        };
        var r = await Sync(a);
        Assert.Equal("de la otra", a.Buscar(t.Id)!.Notas);
        Assert.Contains(r.Conflictos, c => c.Contains(t.Folio) && c.Contains("al mismo tiempo"));
        Assert.Equal(0, a.Remoto!.ContarPendientes());
    }

    [Fact]
    public async Task SinConexionLosCambiosQuedanPendientesYSubenAlVolverLaRed()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        var t = await Registrar(a);
        await Sync(a);

        _srv.SinRed = true;
        a.Iniciar(t.Id);
        a.RegistrarGasto("Brocas", CategoriaGasto.Brocas, 85m);
        var r = await a.SincronizarAsync();
        Assert.False(r.Conectado);
        Assert.Contains("Sin conexión", r.Error);
        Assert.Equal(2, r.Pendientes);

        // registrar necesita folio del servidor: falla claro y no deja nada
        int carpetas = Directory.GetDirectories(a.Carpeta).Length;
        var ex = await Assert.ThrowsAsync<ServidorNoDisponibleException>(() => Registrar(a, "Nuevo"));
        Assert.StartsWith("Sin conexión con el servidor: no se puede asignar folio. Reintenta cuando haya red.", ex.Message);
        Assert.Single(a.Trabajos);
        Assert.Equal(carpetas, Directory.GetDirectories(a.Carpeta).Length);

        _srv.SinRed = false;
        r = await Sync(a);
        Assert.True(r.Subidos >= 2);
        Assert.Equal(0, r.Pendientes);
        await Sync(b);
        Assert.Equal(EstadoTrabajo.EnProceso, b.Buscar(t.Id)!.Estado);
        Assert.Single(b.Gastos());
    }

    [Fact]
    public async Task UnServidorOcupado503SeTrataComoSinConexionYSeReintenta()
    {
        var a = Sucursal("centro");
        var t = await Registrar(a);
        await Sync(a);
        a.Modificar(t.Id, x => x.Notas = "pendiente");
        _srv.Ocupado = true;
        var r = await a.SincronizarAsync();
        Assert.False(r.Conectado);
        Assert.Contains("no está disponible (503: La base de datos está ocupada.)", r.Error);
        Assert.Empty(r.Conflictos);
        Assert.Equal(1, r.Pendientes);
        _srv.Ocupado = false;
        r = await Sync(a);
        Assert.Equal(0, r.Pendientes);
        Assert.Contains("pendiente", _srv.DatosTrabajo(t.Id));
    }

    [Fact]
    public async Task LosFoliosSonUnicosEntreSucursales()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        var folios = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            folios.Add((await Registrar(a, "A" + i)).Folio);
            folios.Add((await Registrar(b, "B" + i)).Folio);
        }
        Assert.Equal(6, folios.Distinct().Count());
        await Sync(a);
        await Sync(b);
        await Sync(a);
        Assert.Equal(folios.OrderBy(f => f), a.Trabajos.Select(t => t.Folio).OrderBy(f => f));
        Assert.Equal(folios.OrderBy(f => f), b.Trabajos.Select(t => t.Folio).OrderBy(f => f));
    }

    [Fact]
    public async Task AlActivarElServidorConTrabajosLocalesSeRenumeranLosFoliosQueChocan()
    {
        // la sucursal norte ya trabaja con el servidor
        var b = Sucursal("norte");
        var tb = await Registrar(b, "DeNorte");
        await Sync(b);

        // centro venía trabajando en local
        string dir = Dir("centro");
        var cfgLocal = new ConfiguracionProduccion { CarpetaDatos = dir, UnSoloArchivo = false };
        var local = new AlmacenProduccion(cfgLocal);
        string zip = Zip(PlacaLimpia());
        _zips.Add(zip);
        var an = AnalizadorFabricacion.Analizar(zip, cfgLocal);
        var l1 = local.Registrar(an, Cotizador.Cotizar(an, cfgLocal), "Local1", "5512345678");
        var l2 = local.Registrar(CotizadorTests.Placa(), Cotizador.Cotizar(CotizadorTests.Placa(), cfgLocal), "Local2", "5512345678");
        Assert.Equal(new[] { "T-0001", "T-0002" }, new[] { l1.Folio, l2.Folio });

        var a = Abrir(CfgRemota(dir, _srv, "centro"), _srv);
        var r = await Sync(a);
        var n1 = a.Buscar(l1.Id)!;
        var n2 = a.Buscar(l2.Id)!;
        Assert.Equal("T-0002", n1.Folio);
        Assert.Equal("T-0003", n2.Folio);
        Assert.Contains(r.Avisos, x => x.Contains("T-0001") && x.Contains("ahora es T-0002"));
        Assert.StartsWith("T-0002", Path.GetFileName(n1.Carpeta));
        Assert.True(File.Exists(n1.RutaDe(n1.Archivos[0]))); // la carpeta se renombró con todo
        Assert.Equal("centro", n1.Sucursal);
        Assert.True(_srv.TieneOriginal(l1.Id));
        Assert.Equal(0, r.Pendientes);

        await Sync(b);
        Assert.Equal(new[] { "T-0001", "T-0002", "T-0003" }, b.Trabajos.Select(t => t.Folio).OrderBy(f => f));
        Assert.Equal(tb.Id, b.BuscarFolio("T-0001")!.Id);

        // y el siguiente folio que da el servidor ya no choca
        Assert.Equal("T-0004", (await Registrar(a)).Folio);
    }

    [Fact]
    public async Task AlActivarElServidorVacioSeConservanLosFoliosLocales()
    {
        string dir = Dir("centro");
        var cfgLocal = new ConfiguracionProduccion { CarpetaDatos = dir, UnSoloArchivo = false };
        var local = new AlmacenProduccion(cfgLocal);
        for (int i = 0; i < 3; i++)
            local.Registrar(CotizadorTests.Placa(), Cotizador.Cotizar(CotizadorTests.Placa(), cfgLocal), "L" + i, "5512345678");
        var a = Abrir(CfgRemota(dir, _srv, "centro"), _srv);
        var r = await Sync(a);
        Assert.Empty(r.Avisos.Where(x => x.Contains("ahora es")));
        Assert.Equal(new[] { "T-0001", "T-0002", "T-0003" }, a.Trabajos.Select(t => t.Folio));
        Assert.Equal("T-0004", (await Registrar(a)).Folio);
    }

    [Fact]
    public async Task OtraSucursalFabricaUnTrabajoBajandoElZipYRegenerandoLosMismosProgramas()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        var t = await RegistrarConZip(a);
        await Sync(a);
        Assert.True(_srv.TieneOriginal(t.Id));

        await Sync(b);
        var tb = b.Buscar(t.Id)!;
        Assert.False(File.Exists(tb.RutaDe(tb.Archivos[0])));
        var res = await b.AsegurarArchivosLocalesAsync(t.Id);
        Assert.True(res.Listo, res.Mensaje);
        Assert.True(res.OriginalBajado);
        Assert.Equal(t.Archivos.Select(f => f.Nombre), res.Regenerados);
        tb = b.Buscar(t.Id)!;
        foreach (var f in tb.Archivos)
        {
            Assert.True(File.Exists(tb.RutaDe(f)), f.Nombre);
            Assert.Equal(File.ReadAllText(t.RutaDe(t.Archivos.First(x => x.Nombre == f.Nombre))), File.ReadAllText(tb.RutaDe(f)));
        }
        Assert.True(File.Exists(Path.Combine(tb.Carpeta, "original", "Gerber_PlacaPrueba.zip")));

        // ya están: no vuelve a pedir nada
        int peticiones = _srv.Peticiones.Count;
        Assert.True((await b.AsegurarArchivosLocalesAsync(t.Id)).Listo);
        Assert.Equal(peticiones, _srv.Peticiones.Count);

        // y la máquina de B lo marca por la ruta de B
        Assert.NotNull(b.MarcarArchivoHechoPorRuta(tb.RutaDe(tb.Archivos[0])));
    }

    [Fact]
    public async Task SinOriginalEnElServidorAsegurarArchivosLoDiceClaro()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        var an = CotizadorTests.Placa(); // sin original
        var t = await a.RegistrarAsync(an, Cotizador.Cotizar(an, a.Configuracion), "Ana", "5512345678");
        a.Modificar(t.Id, x => x.Archivos.Add(new ArchivoTrabajo { Nombre = "x.nc", RutaRelativa = Path.Combine("cnc", "x.nc") }));
        await Sync(a);
        await Sync(b);
        var res = await b.AsegurarArchivosLocalesAsync(t.Id);
        Assert.False(res.Listo);
        Assert.Contains("no tiene su original", res.Mensaje);
        Assert.Contains("centro", res.Mensaje);
    }

    [Fact]
    public async Task LosGastosYSuBorradoViajanEntreSucursales()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        var g = a.RegistrarGasto("Caja de brocas", CategoriaGasto.Brocas, 85m, new DateTime(2026, 12, 1));
        await Sync(a);
        await Sync(b);
        var gb = Assert.Single(b.Gastos());
        Assert.Equal(85m, gb.Monto);
        Assert.Equal(g.Id, gb.Id);

        Assert.True(b.EliminarGasto(g.Id));
        Assert.Equal(1, b.Remoto!.ContarPendientes());
        await Sync(b);
        Assert.Equal(0, b.Remoto.ContarPendientes());
        await Sync(a);
        Assert.Empty(a.Gastos());
        Assert.Equal(0, a.Resumen().GastosRegistrados);
    }

    [Fact]
    public async Task LaConfiguracionCompartidaLlegaALaOtraSucursalSinTocarSusCamposLocales()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        await Sync(a);
        await Sync(b);
        string carpetaB = b.Configuracion.CarpetaDatos;

        a.Configuracion.Tarifas[0].Precio = 45m; // 5×5 cm
        a.Configuracion.MargenMinimoPct = 40m;
        await Sync(a);
        bool avisada = false;
        b.Remoto!.ConfiguracionRecibida += () => avisada = true;
        var r = await Sync(b);

        Assert.True(r.ConfiguracionCambiada);
        Assert.True(avisada);
        Assert.Equal(45m, b.Configuracion.Tarifas[0].Precio);
        Assert.Equal(40m, b.Configuracion.MargenMinimoPct);
        Assert.Equal(45m, Cotizador.Cotizar(CotizadorTests.Placa(), b.Configuracion).PrecioTarifa);
        Assert.Equal(carpetaB, b.Configuracion.CarpetaDatos);
        Assert.Equal("norte", b.Configuracion.ServidorSucursal);
        Assert.Equal(ModoDatos.Remoto, b.Configuracion.ModoDatos);

        // lo que viaja no lleva los campos locales
        string doc = _srv.Peticiones.Last(p => p.Ruta == "Cnc/documentos/configuracion").Cuerpo;
        Assert.DoesNotContain("CarpetaDatos", doc);
        Assert.DoesNotContain("ServidorUrl", doc);
        Assert.DoesNotContain("ServidorSucursal", doc);
    }

    [Fact]
    public async Task ElDesgasteSeCompartaYSeSumaAunqueLasDosManufacturenALaVez()
    {
        var a = Sucursal("centro");
        var b = Sucursal("norte");
        var t1 = await Registrar(a);
        var t2 = await Registrar(a);
        await Sync(a);
        await Sync(b);

        a.MarcarManufacturado(t1.Id); // 25 cm², 50 barrenos
        b.MarcarManufacturado(t2.Id);
        await Sync(a);
        var rb = await Sync(b);
        await Sync(a);
        Assert.Equal(50.0, a.Resumen().Cm2DesdeCambioDesbaste, 6);
        Assert.Equal(50.0, b.Resumen().Cm2DesdeCambioDesbaste, 6);
        Assert.Equal(100, a.Resumen().OrificiosDesdeCambioPerforacion);

        b.RegistrarCambioBroca(TipoBroca.Desbaste);
        await Sync(b);
        await Sync(a);
        Assert.Equal(0.0, a.Resumen().Cm2DesdeCambioDesbaste, 6);
        Assert.NotNull(a.Resumen().UltimoCambioDesbaste);
        Assert.Equal(100, a.Resumen().OrificiosDesdeCambioPerforacion);
    }

    [Fact]
    public async Task SiElTokenCaducaSeVuelveAIniciarSesionYSeReintenta()
    {
        var a = Sucursal("centro");
        var t = await Registrar(a);
        await Sync(a);
        Assert.Equal(1, _srv.Logins);
        _srv.InvalidarTokens();
        a.Modificar(t.Id, x => x.Notas = "tras 401");
        var r = await Sync(a);
        Assert.Equal(2, _srv.Logins);
        Assert.Equal(0, r.Pendientes);
        Assert.Contains("tras 401", _srv.DatosTrabajo(t.Id));
    }

    [Fact]
    public async Task ConLlaveNoHayLoginYConContrasenaMalaSeDiceClaro()
    {
        var cfg = CfgRemota(Dir("llave"), _srv, "centro");
        cfg.ServidorAutenticacion = AutenticacionServidor.Llave;
        var a = Abrir(cfg, _srv, "llave-123");
        await Registrar(a);
        await Sync(a);
        Assert.Equal(0, _srv.Logins);

        var mala = Abrir(CfgRemota(Dir("mala"), _srv, "sur"), _srv, "otra");
        var r = await mala.SincronizarAsync();
        Assert.False(r.Conectado);
        Assert.Equal("Usuario o contraseña incorrectos.", r.Error);
    }

    [Fact]
    public async Task ProbarConexionRegresaUnTextoUtil()
    {
        var s = new SecretosEnMemoria();
        var cfg = CfgRemota(Dir("p"), _srv, "centro");
        s.Guardar(SecretosServidor.Contrasena, "secreta");
        Assert.StartsWith("Conectado: servidor en rev ", await ClienteServidor.Crear(cfg, s, _srv).ProbarConexionAsync());
        s.Guardar(SecretosServidor.Contrasena, "mala");
        Assert.Equal("Usuario o contraseña incorrectos.", await ClienteServidor.Crear(cfg, s, _srv).ProbarConexionAsync());
        s.Guardar(SecretosServidor.Contrasena, "secreta");
        _srv.SinRed = true;
        Assert.StartsWith("No se pudo conectar: ", await ClienteServidor.Crear(cfg, s, _srv).ProbarConexionAsync());
        _srv.SinRed = false;
        cfg.ServidorSucursal = "";
        Assert.Contains("clave de sucursal", await ClienteServidor.Crear(cfg, s, _srv).ProbarConexionAsync());
        cfg.ServidorUrl = "ftp://x";
        Assert.Contains("no es válida", await ClienteServidor.Crear(cfg, s, _srv).ProbarConexionAsync());
    }

    [Fact]
    public async Task SinClaveDeSucursalElServidorRechazaLasEscriturasYSeMuestraSuMensaje()
    {
        var cfg = CfgRemota(Dir("sin"), _srv, "");
        Assert.Contains(cfg.Validar(), p => p.Contains("clave de sucursal"));
        var a = Abrir(cfg, _srv);
        var ex = await Assert.ThrowsAsync<ServidorNoDisponibleException>(() => Registrar(a));
        Assert.Contains("Falta la cabecera X-Sucursal-Id.", ex.Message);
        Assert.Empty(a.Trabajos);

        a.RegistrarGasto("Brocas", CategoriaGasto.Brocas, 10m);
        var r = await a.SincronizarAsync();
        Assert.Contains("Falta la cabecera X-Sucursal-Id.", r.Error);
        Assert.Contains("gasto Brocas", a.Remoto!.Pendientes()); // el gasto sigue pendiente
    }

    [Fact]
    public async Task LosIdsViajanComoGuidEnMinusculas()
    {
        var a = Sucursal("centro");
        var t = await Registrar(a);
        var g = a.RegistrarGasto("Brocas", CategoriaGasto.Brocas, 10m);
        await Sync(a);
        Assert.Contains(_srv.Peticiones, p => p.Metodo == "PUT" && p.Ruta == $"Cnc/trabajos/{t.Id.ToString().ToLowerInvariant()}");
        Assert.Contains(_srv.Peticiones, p => p.Metodo == "PUT" && p.Ruta == $"Cnc/gastos/{g.Id.ToString().ToLowerInvariant()}");
        foreach (var p in _srv.Peticiones.Where(p => p.Metodo == "PUT"))
            foreach (var seg in p.Ruta.Split('/').Where(s => Guid.TryParse(s, out _)))
                Assert.Equal(seg.ToLowerInvariant(), seg);
        // y lo que regresa en minúsculas se reconoce como el mismo registro
        var r = await Sync(a);
        Assert.Equal(0, r.Bajados);
        Assert.Single(a.Trabajos);
    }

    [Fact]
    public async Task CambiarDeServidorEmpiezaElEstadoDeCero()
    {
        string dir = Dir("centro");
        var a = Abrir(CfgRemota(dir, _srv, "centro"), _srv);
        var t = await Registrar(a);
        await Sync(a);
        await Sync(a);
        Assert.True(a.Remoto!.RevVisto > 0);

        var otro = new ServidorFalso("https://otro-servidor/api");
        var a2 = Abrir(CfgRemota(dir, otro, "centro"), otro);
        Assert.Equal(0, a2.Remoto!.RevVisto);
        Assert.True(a2.Remoto.ContarPendientes() > 0); // para el servidor nuevo todo está por subir
        await Sync(a2);
        Assert.Contains(otro.Peticiones, p => p.Ruta == "Cnc/cambios?desde=0");
        Assert.Equal(1, otro.CuantosTrabajos);
        Assert.Equal(t.Folio, a2.Buscar(t.Id)!.Folio);
        string estado = File.ReadAllText(Path.Combine(dir, SincronizadorRemoto.ArchivoEstado));
        Assert.Contains("https://otro-servidor/api", estado);
    }

    [Fact]
    public async Task NadaDeRutasAbsolutasViajaAlServidor()
    {
        var a = Sucursal("centro");
        var t = await RegistrarConZip(a);
        a.MarcarArchivoHecho(t.Id, t.Archivos[0].Nombre);
        await Sync(a);

        var puts = _srv.Peticiones.Where(p => p.Metodo == "PUT" && p.Cuerpo.Length > 0).ToList();
        Assert.NotEmpty(puts);
        foreach (var p in puts)
        {
            Assert.DoesNotContain(a.Carpeta, p.Cuerpo);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\'), p.Cuerpo);
            var datos = (string)JsonNode.Parse(p.Cuerpo)!["datos"]!;
            RevisarSinRutas(JsonNode.Parse(datos));
        }
        var subido = JsonNode.Parse(_srv.DatosTrabajo(t.Id)!)!;
        Assert.Equal(Path.GetFileName(t.Carpeta), (string)subido["Carpeta"]!);
        Assert.True((bool)subido["Archivos"]![0]!["Hecho"]!);
        Assert.NotNull(subido["Archivos"]![0]!["FechaHecho"]);
    }

    private static void RevisarSinRutas(JsonNode? n)
    {
        switch (n)
        {
            case JsonObject o: foreach (var kv in o) RevisarSinRutas(kv.Value); break;
            case JsonArray arr: foreach (var x in arr) RevisarSinRutas(x); break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                Assert.False(Path.IsPathFullyQualified(s) || s.Contains(":\\"), "Ruta absoluta en lo que se sube: " + s);
                break;
        }
    }

    [Fact]
    public async Task EnModoLocalNoSeHaceNingunaPeticion()
    {
        var cfg = new ConfiguracionProduccion { CarpetaDatos = Dir("local"), UnSoloArchivo = false };
        var a = new AlmacenProduccion(cfg, ClienteServidor.Crear(CfgRemota(Dir("x"), _srv, "centro"), new SecretosEnMemoria(), _srv));
        Assert.False(a.EsRemoto);
        var t = await Registrar(a);
        Assert.Equal("T-0001", t.Folio);
        var r = await a.SincronizarAsync();
        Assert.True(r.EsModoLocal);
        await a.AsegurarArchivosLocalesAsync(t.Id);
        a.RegistrarGasto("x", CategoriaGasto.Otro, 1m);
        Assert.Empty(_srv.Peticiones);
        Assert.False(File.Exists(Path.Combine(cfg.CarpetaDatos, SincronizadorRemoto.ArchivoEstado)));
    }

    [Fact]
    public void ElTokenSeEncuentraEnLaRaizOUnNivelAdentro()
    {
        string? T(string json) => ClienteServidor.BuscarToken(JsonDocument.Parse(json).RootElement, 0);
        Assert.Equal("a", T("{\"token\":\"a\"}"));
        Assert.Equal("b", T("{\"TOKEN\":\"b\"}"));
        Assert.Equal("c", T("{\"data\":{\"Token\":\"c\"}}"));
        Assert.Null(T("{\"data\":{\"x\":{\"token\":\"d\"}}}"));
    }
}
