using Tostatronic.Cnc.Cam.Board;
using Tostatronic.Cnc.Cam.Gerber;
using Tostatronic.Cnc.Cam.Jobs;
using Tostatronic.Cnc.Produccion;
using static Tostatronic.Cnc.Tests.PlacasSinteticas;

namespace Tostatronic.Cnc.Tests;

/// <summary>
/// Cada patrón del clasificador contra el texto REAL que produce el motor: si alguien cambia el texto de un
/// aviso en BoardLoader / ExcellonParser / CamGenerator, la prueba correspondiente falla.
/// </summary>
public class ClasificadorAvisosMotorTests
{
    private static BoardModel Cargar(params (string, string)[] archivos)
    {
        string zip = Zip(archivos);
        try { return BoardLoader.LoadZip(zip); }
        finally { Borrar(zip); }
    }

    /// <summary>Clasifica todos los avisos y exige que exactamente uno tenga el código esperado.</summary>
    private static void UnoEs(IEnumerable<string> avisos, string codigo, Severidad severidad)
    {
        var clasificados = avisos.Select(t => (Texto: t, C: ClasificadorAvisosMotor.Clasificar(t))).ToList();
        var hallado = Assert.Single(clasificados, x => x.C.Codigo == codigo);
        Assert.Equal(severidad, hallado.C.Severidad);
        Assert.False(string.IsNullOrWhiteSpace(hallado.C.ComoResolver));
    }

    [Fact]
    public void ReconoceNoCabe()
    {
        var b = Cargar(("Gerber_BottomLayer.GBL", Gerber(Ap(10, 1.8), Usar(10), Pad(10, 10), Pad(140, 140))),
                       ("Gerber_BoardOutlineLayer.GKO", Contorno(150, 150)));
        var r = CamGenerator.Generate(b, BoardFace.Bottom, new CamPreset(), new CamOptions());
        UnoEs(r.Warnings, "NO_CABE", Severidad.Error);
    }

    [Fact]
    public void ReconoceRedesPegadas()
    {
        var b = Cargar(PlacaCon(Ap(20, 1.5), Usar(20), Pad(10, 15), Pad(11.6, 15)));
        var r = CamGenerator.Generate(b, BoardFace.Bottom, new CamPreset(), new CamOptions());
        UnoEs(r.Warnings, "REDES_PEGADAS", Severidad.Error);
    }

    [Fact]
    public void ReconoceDosCaras()
    {
        var b = BoardLoader.LoadZip(Fixtures.GerberExample("Gerber_Demo_DosCaras.zip"));
        UnoEs(b.Warnings, "DOS_CARAS", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceSinBarrenos()
    {
        var b = Cargar(PlacaLimpia().Where(f => !f.Item1.EndsWith(".DRL")).ToArray());
        UnoEs(b.Warnings, "SIN_BARRENOS", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceSinContorno()
    {
        var b = Cargar(PlacaLimpia().Where(f => !f.Item1.EndsWith(".GKO")).ToArray());
        Assert.True(b.OutlineSynthetic);
        UnoEs(b.Warnings, "SIN_CONTORNO", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceContornoAbierto()
    {
        string abierto = Gerber(Ap(10, 0.1), Usar(10), "X0Y0D02*", $"X{C(40)}Y0D01*", $"X{C(40)}Y{C(30)}D01*", $"X0Y{C(30)}D01*");
        var b = Cargar(PlacaLimpia().Select(f => f.Item1.EndsWith(".GKO") ? (f.Item1, abierto) : f).ToArray());
        UnoEs(b.Warnings, "CONTORNO_ABIERTO", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceCobreSuelto()
    {
        var b = Cargar(PlacaCon(Ap(20, 1.5), Usar(20), Pad(90, 15)));
        UnoEs(b.Warnings, "COBRE_SUELTO", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceCobreFueraDelContorno()
    {
        var b = Cargar(PlacaCon(Ap(20, 1.5), Usar(20), Pad(40, 15)));
        UnoEs(b.Warnings, "COBRE_FUERA_CONTORNO", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceBarrenoSinCobre()
    {
        var archivos = PlacaLimpia().Select(f => f.Item1.EndsWith(".DRL")
            ? (f.Item1, Taladro((0.9, 5, 5), (3.0, 30, 10)))
            : f).ToArray();
        UnoEs(Cargar(archivos).Warnings, "BARRENO_SIN_COBRE", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceAnilloDelgado()
    {
        var archivos = PlacaLimpia().Select(f => f.Item1.EndsWith(".DRL")
            ? (f.Item1, Taladro((1.7, 5, 5)))
            : f).ToArray();
        UnoEs(Cargar(archivos).Warnings, "ANILLO_DELGADO", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceRanuraEnGerberDeTaladro()
    {
        string drill = Gerber(Ap(10, 1.0), Usar(10), Pad(5, 5), Linea(20, 5, 22, 5));
        var archivos = PlacaLimpia().Where(f => !f.Item1.EndsWith(".DRL")).Append(("PTH_Drill.gbr", drill)).ToArray();
        UnoEs(Cargar(archivos).Warnings, "RANURA", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceRanuraG85()
    {
        var warnings = new List<string>();
        ExcellonParser.Parse("""
            M48
            METRIC,LZ,000.000
            T01C1.016
            %
            T01
            X010000Y010000G85X015000Y010000
            M30
            """, warnings);
        UnoEs(warnings, "RANURA", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceCapaQueNoEsGerber()
    {
        var archivos = PlacaLimpia().Append(("Gerber_TopLayer.GTL", "\0\0binario\0*%")).ToArray();
        UnoEs(Cargar(archivos).Warnings, "CAPA_ILEGIBLE", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceGerberDanado()
    {
        var archivos = PlacaLimpia().Append(("Gerber_TopLayer.GTL", "%FSLAX34Y34*%\n%MOMM*%\n%ADD10C,abc*%\nM02*\n")).ToArray();
        UnoEs(Cargar(archivos).Warnings, "CAPA_ILEGIBLE", Severidad.Aviso);
    }

    [Fact]
    public void ReconoceCaraSinPistas()
    {
        var archivos = PlacaLimpia().Append(("Gerber_TopLayer.GTL", Gerber(Ap(10, 1.8), Usar(10), Pad(5, 5)))).ToArray();
        var b = Cargar(archivos);
        var r = CamGenerator.Generate(b, BoardFace.Top, new CamPreset(), new CamOptions());
        UnoEs(r.Warnings, "CARA_SIN_PISTAS", Severidad.Aviso);
    }

    [Fact]
    public void LoQueNoReconoceEsMotor()
    {
        var c = ClasificadorAvisosMotor.Clasificar("Un aviso nuevo que nadie conoce.");
        Assert.Equal("MOTOR", c.Codigo);
        Assert.Equal(Severidad.Aviso, c.Severidad);
    }

    [Fact]
    public void UnaPlacaLimpiaNoTraeAvisosDelMotor()
    {
        var b = Cargar(PlacaLimpia());
        var r = CamGenerator.Generate(b, BoardFace.Bottom, new CamPreset(), new CamOptions());
        Assert.Empty(r.Warnings);
    }
}
