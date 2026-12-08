using System.Windows;

namespace Tostatronic.Cnc.App;

public partial class App : Application
{
    /// <summary>
    /// Argumentos de la línea de comandos:
    /// "archivo.nc" lo carga en la máquina;
    /// "--repaso archivo.nc" abre el repaso de pistas con ese aislamiento;
    /// "--gerber [zip|carpeta]" abre «PCB desde Gerber» (y carga la placa si viene);
    /// "--produccion [zip|carpeta]" abre Producción (y deja la placa analizada en «Nuevo trabajo» si viene).
    /// </summary>
    public static string[] StartupArgs { get; private set; } = Array.Empty<string>();

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupArgs = e.Args;
        base.OnStartup(e);
    }
}
