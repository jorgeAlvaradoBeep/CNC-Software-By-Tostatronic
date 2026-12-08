using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>Formatos de pantalla de Producción (moneda y fechas de México).</summary>
internal static class Fmt
{
    public static readonly CultureInfo Mx = CultureInfo.GetCultureInfo("es-MX");

    /// <summary>"$1,234.50".</summary>
    public static string Dinero(decimal v) => Formato.Dinero2(v);

    public static string Fecha(DateTime? d) => d?.ToString("dd/MM/yyyy", Mx) ?? "—";

    public static string Estado(EstadoTrabajo e) => e switch
    {
        EstadoTrabajo.Agendado => "Agendado",
        EstadoTrabajo.EnProceso => "En proceso",
        EstadoTrabajo.Manufacturado => "Manufacturado",
        EstadoTrabajo.Entregado => "Entregado",
        _ => "Cancelado",
    };

    /// <summary>Acepta "1234.5", "1,234.50", "1234,5" y "$80".</summary>
    public static bool TryDecimal(string? texto, out decimal v)
    {
        string t = (texto ?? "").Trim().Replace("$", "").Replace(" ", "");
        if (t.Contains(',') && t.Contains('.')) t = t.Replace(",", "");
        else t = t.Replace(',', '.');
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out v);
    }

    public static string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>Un trabajo en la tabla de la cola o del historial.</summary>
public sealed class TrabajoFila
{
    public TrabajoFila(Trabajo t, int posicion = 0)
    {
        T = t;
        Posicion = posicion;
    }

    public Trabajo T { get; }
    public Guid Id => T.Id;

    /// <summary>Lugar en la cola (1 = el siguiente); 0 en el historial.</summary>
    public int Posicion { get; }
    public bool EsSiguiente => Posicion == 1;
    public string PosicionTexto => EsSiguiente ? "SIGUIENTE" : Posicion > 0 ? Posicion.ToString(CultureInfo.InvariantCulture) : "";

    public string Folio => T.Folio;

    /// <summary>Sucursal que registró el trabajo (modo servidor).</summary>
    public string Sucursal => T.Sucursal;
    public string Cliente => T.Cliente;
    public string Telefono => T.Telefono;
    public string Placa => T.Placa;
    public string Medida => $"{Formato.Num(T.AnchoMm, "0.0")} × {Formato.Num(T.AltoMm, "0.0")}";
    public int Caras => T.Caras;
    public int Cantidad => T.Cantidad;
    public string Minutos => Formato.Num(T.MinutosEstimados, "0");
    public string Total => Fmt.Dinero(T.Total);
    public string Estado => Fmt.Estado(T.Estado);
    public string Promesa => T.FechaPromesa?.ToString("dd/MM", Fmt.Mx) ?? "—";
    public bool Vencida => T.PromesaVencida(DateTime.Now);

    public bool ConAvisos => T.Veredicto == Veredicto.FabricableConAvisos;
    public bool Forzado => T.Veredicto == Veredicto.NoFabricable;
    public string Marcas => Forzado ? "⛔ forzado" : ConAvisos ? "⚠ avisos" : "";

    public string Notificado => T.Notificado ? "✓" : "—";
    public string Pagado => T.Pagado ? "✓" : "—";
    public string Entregado => T.Estado == EstadoTrabajo.Entregado ? "✓" : "—";
    public string FechaFin => Fmt.Fecha(T.FechaEntregado ?? T.FechaCancelado ?? T.FechaManufacturado);
}

/// <summary>Un programa .nc del trabajo, con su casilla de hecho.</summary>
public sealed partial class ArchivoFila : ObservableObject
{
    private readonly Action<ArchivoFila, bool> _alCambiar;
    private bool _cargando;

    public ArchivoFila(Trabajo t, ArchivoTrabajo a, int orden, Action<ArchivoFila, bool> alCambiar)
    {
        Trabajo = t;
        Archivo = a;
        Orden = orden;
        _alCambiar = alCambiar;
        _cargando = true;
        Hecho = a.Hecho;
        _cargando = false;
    }

    public Trabajo Trabajo { get; }
    public ArchivoTrabajo Archivo { get; }
    public int Orden { get; }
    public string Nombre => Archivo.Nombre;
    public string Herramienta => Archivo.Herramienta + (Archivo.Opcional ? " · opcional" : "");
    public string Ruta => Trabajo.RutaDe(Archivo);

    [ObservableProperty] private bool hecho;

    partial void OnHechoChanged(bool value)
    {
        if (!_cargando) _alCambiar(this, value);
    }
}

/// <summary>Un gasto en la tabla de Finanzas.</summary>
public sealed class GastoFila
{
    public GastoFila(Gasto g) => G = g;
    public Gasto G { get; }
    public string Fecha => Fmt.Fecha(G.Fecha);
    public string Concepto => G.Concepto;
    public string Categoria => G.Categoria == CategoriaGasto.Maquina ? "Máquina" : G.Categoria.ToString();
    public string Monto => Fmt.Dinero(G.Monto);
}

/// <summary>Una tarjeta de número en Finanzas.</summary>
public sealed record Tarjeta(string Titulo, string Valor, string Detalle);
