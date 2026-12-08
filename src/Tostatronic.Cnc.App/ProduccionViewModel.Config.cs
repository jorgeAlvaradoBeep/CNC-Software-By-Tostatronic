using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>Pestaña «Configuración»: copia editable de <see cref="ConfiguracionProduccion"/>.</summary>
public partial class ProduccionViewModel
{
    /// <summary>Copia que se edita; no se aplica hasta «Guardar».</summary>
    [ObservableProperty] private ConfiguracionProduccion configEdit = new();
    public ObservableCollection<Tarifa> TarifasEdit { get; } = new();
    [ObservableProperty] private Tarifa? tarifaSeleccionada;
    [ObservableProperty] private string carpetaDatosEdit = "";
    [ObservableProperty] private string plantillaEdit = "";
    [ObservableProperty] private string prefijoEdit = "";
    [ObservableProperty] private string vistaPrevia = "";
    [ObservableProperty] private string configEstado = "";

    public string Marcadores => "Marcadores: {cliente} {folio} {placa} {total}";
    public string RutaConfiguracion => ConfiguracionProduccion.RutaDefault;

    private void CargarConfigEnEditor(ConfiguracionProduccion cfg)
    {
        ConfigEdit = cfg.Clone();
        TarifasEdit.Clear();
        foreach (var t in ConfigEdit.Tarifas) TarifasEdit.Add(t);
        CarpetaDatosEdit = cfg.CarpetaDatos;
        PlantillaEdit = cfg.PlantillaMensaje;
        PrefijoEdit = cfg.PrefijoPais;
        CargarServidorEnEditor(cfg);
        ActualizarVistaPrevia();
    }

    partial void OnPlantillaEditChanged(string value) => ActualizarVistaPrevia();
    partial void OnPrefijoEditChanged(string value) => ActualizarVistaPrevia();

    private void ActualizarVistaPrevia()
    {
        var ejemplo = new Trabajo
        {
            Folio = "T-0007",
            Cliente = "Ana López",
            Placa = "SensorHumedad",
            PrecioFinal = 80m,
            Cantidad = 2,
            Baquelita = 20m,
        };
        var cfg = new ConfiguracionProduccion { PlantillaMensaje = PlantillaEdit ?? "", PrefijoPais = PrefijoEdit ?? "" };
        VistaPrevia = Notificador.Mensaje(ejemplo, cfg);
    }

    [RelayCommand]
    private void AgregarTarifa() => TarifasEdit.Add(new Tarifa(10, 10, 80m));

    [RelayCommand]
    private void QuitarTarifa()
    {
        if (TarifaSeleccionada != null) TarifasEdit.Remove(TarifaSeleccionada);
    }

    [RelayCommand]
    private void ElegirCarpetaDatos()
    {
        var dlg = new OpenFolderDialog { Title = "Carpeta de datos de producción" };
        if (Directory.Exists(CarpetaDatosEdit)) dlg.InitialDirectory = CarpetaDatosEdit;
        if (dlg.ShowDialog() == true) CarpetaDatosEdit = dlg.FolderName;
    }

    [RelayCommand]
    private void AbrirCarpetaDatos() => Hacer(() => AbrirEnExplorador(_svc.Config.CarpetaDatos), "abrir la carpeta de datos");

    /// <summary>La ventana ya revisó que no haya campos con texto que no es número.</summary>
    public async Task GuardarConfiguracionAsync()
    {
        var cfg = ConfigEdit.Clone();
        cfg.Tarifas = TarifasEdit.Select(t => new Tarifa(t.AnchoCm, t.AltoCm, t.Precio)).ToList();
        cfg.CarpetaDatos = (CarpetaDatosEdit ?? "").Trim();
        cfg.PlantillaMensaje = PlantillaEdit ?? "";
        cfg.PrefijoPais = (PrefijoEdit ?? "").Trim();
        LeerServidorDelEditor(cfg);
        string secreto = SecretoEdit ?? "";

        var problemas = cfg.Validar();
        if (cfg.ModoDatos == ModoDatos.Remoto && secreto.Length == 0 && !_svc.TieneSecreto(cfg.ServidorAutenticacion))
            problemas.Add(cfg.ServidorAutenticacion == AutenticacionServidor.Llave
                ? "Falta la llave del servidor." : "Falta la contraseña del servidor.");
        if (problemas.Count > 0)
        {
            _dlg.Error("No se guardó. Corrige esto:\n\n• " + string.Join("\n• ", problemas));
            ConfigEstado = "⚠ No se guardó: hay valores no válidos.";
            return;
        }
        bool cambioCarpeta;
        try
        {
            cambioCarpeta = !string.Equals(Path.GetFullPath(cfg.CarpetaDatos), Path.GetFullPath(_svc.Config.CarpetaDatos),
                                           StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _dlg.Error($"La carpeta de datos no es válida: {cfg.CarpetaDatos}\n\n{ex.Message}");
            return;
        }
        if (cambioCarpeta && !_dlg.Confirmar(
                $"Vas a cambiar la carpeta de datos a:\n{cfg.CarpetaDatos}\n\nLos trabajos que ya existen NO se mueven: se quedan en\n" +
                $"{_svc.Config.CarpetaDatos}\ny la ventana mostrará lo que haya en la carpeta nueva. ¿Continuar?", "Carpeta de datos"))
            return;

        bool eraRemoto = _svc.EsRemoto;
        if (cfg.ModoDatos == ModoDatos.Remoto && !eraRemoto &&
            !_dlg.Confirmar("Vas a guardar los datos en el servidor. Los trabajos de esta computadora se suben; si algún folio " +
                            "ya existe en el servidor, ese trabajo recibe un folio nuevo (se te avisa cuál).\n\n¿Continuar?",
                            "Datos en el servidor"))
            return;

        ResultadoSincronizacion? sync;
        ConfigEstado = cfg.ModoDatos == ModoDatos.Remoto ? "Guardando y sincronizando con el servidor…" : "";
        try { sync = await _svc.GuardarConfiguracionAsync(cfg, secreto.Length > 0 ? secreto : null); }
        catch (Exception ex)
        {
            _dlg.Error($"No se pudo guardar la configuración:\n\n{ex.Message}");
            ConfigEstado = "⚠ No se pudo guardar.";
            return;
        }
        CargarConfigEnEditor(_svc.Config);
        ConfigEstado = $"✓ Guardado {DateTime.Now:HH:mm}." + (_svc.ErrorAlmacen is { } e ? " ⚠ " + e : "") +
                       (sync != null ? " ☁ " + sync.Resumen() : "");
        EstadoTexto = "✓ Configuración guardada.";
        ActualizarSync();
        if (sync != null)
        {
            var lineas = new List<string> { sync.Resumen() };
            lineas.AddRange(sync.Conflictos.Select(c => "• " + c));
            lineas.AddRange(sync.Avisos.Select(c => "• " + c));
            if (!sync.Conectado)
                lineas.Add("\nLos cambios se quedan guardados aquí y se suben cuando haya conexión. Para registrar trabajos nuevos sí hace falta el servidor (da el folio).");
            _dlg.Info(string.Join("\n", lineas), "Sincronización con el servidor");
        }
        // la cotización en pantalla se rehace con los números nuevos
        if (_analisis is { Legible: true }) Recotizar(false);
    }

    [RelayCommand]
    private void RestablecerConfiguracion()
    {
        if (!_dlg.Confirmar("¿Poner todos los valores por defecto en el editor? La carpeta de datos se conserva. " +
                            "No se aplica hasta que pulses «Guardar».", "Restablecer valores"))
            return;
        var def = new ConfiguracionProduccion { CarpetaDatos = CarpetaDatosEdit };
        LeerServidorDelEditor(def); // lo de esta computadora no se restablece
        CargarConfigEnEditor(def);
        CarpetaDatosEdit = def.CarpetaDatos;
        ConfigEstado = "Valores por defecto en el editor: pulsa «Guardar» para aplicarlos.";
    }

    [RelayCommand]
    private void DescartarCambiosConfiguracion()
    {
        CargarConfigEnEditor(_svc.Config);
        ConfigEstado = "Cambios descartados.";
    }
}
