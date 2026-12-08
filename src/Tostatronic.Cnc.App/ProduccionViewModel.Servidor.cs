using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tostatronic.Cnc.Cam.Jobs;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>
/// Modo servidor: bloque «Dónde se guardan los datos» de Configuración, indicador de sincronización, avisos de
/// conflicto y la preparación de los programas de un trabajo registrado en otra sucursal.
/// </summary>
public partial class ProduccionViewModel
{
    // ---- editor ----
    [ObservableProperty] private bool modoLocalEdit = true;
    [ObservableProperty] private bool modoRemotoEdit;
    [ObservableProperty] private string servidorUrlEdit = "";
    [ObservableProperty] private string servidorSucursalEdit = "";
    [ObservableProperty] private bool accesoUsuarioEdit = true;
    [ObservableProperty] private bool accesoLlaveEdit;
    [ObservableProperty] private string servidorUsuarioEdit = "";
    [ObservableProperty] private string secretoGuardadoTexto = "";
    [ObservableProperty] private string pruebaConexionTexto = "";
    [ObservableProperty] private bool avisoSinCifrar;

    /// <summary>Lo escrito en la caja de contraseña/llave (la ventana lo pasa; no se muestra lo guardado).</summary>
    public string SecretoEdit { get; set; } = "";

    /// <summary>Pide a la ventana vaciar la caja de contraseña.</summary>
    public event Action? LimpiarSecreto;

    // ---- indicador ----
    [ObservableProperty] private string syncTexto = "Local";
    [ObservableProperty] private bool esRemoto;
    [ObservableProperty] private bool hayAvisosSync;
    [ObservableProperty] private string avisosSyncTexto = "";
    [ObservableProperty] private bool preparandoArchivos;

    private void CargarServidorEnEditor(ConfiguracionProduccion cfg)
    {
        ModoRemotoEdit = cfg.ModoDatos == ModoDatos.Remoto;
        ModoLocalEdit = !ModoRemotoEdit;
        ServidorUrlEdit = cfg.ServidorUrl;
        ServidorSucursalEdit = cfg.ServidorSucursal;
        AccesoLlaveEdit = cfg.ServidorAutenticacion == AutenticacionServidor.Llave;
        AccesoUsuarioEdit = !AccesoLlaveEdit;
        ServidorUsuarioEdit = cfg.ServidorUsuario;
        SecretoEdit = "";
        LimpiarSecreto?.Invoke();
        PruebaConexionTexto = "";
        ActualizarTextoSecreto();
    }

    partial void OnModoRemotoEditChanged(bool value) { if (ModoLocalEdit == value) ModoLocalEdit = !value; }
    partial void OnModoLocalEditChanged(bool value) { if (ModoRemotoEdit == value) ModoRemotoEdit = !value; }
    partial void OnAccesoLlaveEditChanged(bool value) { if (AccesoUsuarioEdit == value) AccesoUsuarioEdit = !value; ActualizarTextoSecreto(); }
    partial void OnAccesoUsuarioEditChanged(bool value) { if (AccesoLlaveEdit == value) AccesoLlaveEdit = !value; ActualizarTextoSecreto(); }
    partial void OnServidorUrlEditChanged(string value) => AvisoSinCifrar = ConfiguracionProduccion.UrlSinCifrar(value);

    private AutenticacionServidor AccesoEdit => AccesoLlaveEdit ? AutenticacionServidor.Llave : AutenticacionServidor.UsuarioContrasena;

    private void ActualizarTextoSecreto()
    {
        bool hay;
        try { hay = _svc.TieneSecreto(AccesoEdit); }
        catch (Exception) { hay = false; }
        string que = AccesoLlaveEdit ? "llave" : "contraseña";
        SecretoGuardadoTexto = hay
            ? $"Hay una {que} guardada (cifrada para tu usuario de Windows). Déjalo vacío para conservarla."
            : $"No hay {que} guardada: escríbela.";
    }

    /// <summary>Pone en <paramref name="cfg"/> lo del bloque «Dónde se guardan los datos».</summary>
    private void LeerServidorDelEditor(ConfiguracionProduccion cfg)
    {
        cfg.ModoDatos = ModoRemotoEdit ? ModoDatos.Remoto : ModoDatos.Local;
        cfg.ServidorUrl = (ServidorUrlEdit ?? "").Trim();
        cfg.ServidorSucursal = (ServidorSucursalEdit ?? "").Trim();
        cfg.ServidorAutenticacion = AccesoEdit;
        cfg.ServidorUsuario = (ServidorUsuarioEdit ?? "").Trim();
    }

    [RelayCommand]
    private async Task ProbarConexionAsync()
    {
        var cfg = new ConfiguracionProduccion();
        LeerServidorDelEditor(cfg);
        PruebaConexionTexto = "Probando…";
        PruebaConexionTexto = await _svc.ProbarConexionAsync(cfg, SecretoEdit);
    }

    // ---- indicador y avisos ----

    /// <summary>Lo llama la ventana cuando cambia el estado de la sincronización.</summary>
    public void ActualizarSync()
    {
        EsRemoto = _svc.EsRemoto;
        SyncTexto = _svc.TextoSync;
        HayAvisosSync = _svc.AvisosSync.Count > 0;
        AvisosSyncTexto = string.Join(Environment.NewLine, _svc.AvisosSync.TakeLast(5));
    }

    [RelayCommand]
    private async Task SincronizarAhoraAsync()
    {
        if (!_svc.EsRemoto) { EstadoTexto = "Modo local: no hay servidor con el cual sincronizar."; return; }
        SyncTexto = "☁ Sincronizando…";
        var r = await _svc.SincronizarAsync();
        if (r != null) EstadoTexto = "☁ " + r.Resumen();
        ActualizarSync();
    }

    [RelayCommand]
    private void CerrarAvisosSync()
    {
        _svc.AvisosSync.Clear();
        ActualizarSync();
    }

    // ---- programas de un trabajo de otra sucursal ----

    /// <summary>
    /// En modo servidor, se asegura de que estén los programas (y el original) del trabajo en esta computadora:
    /// si faltan, los baja/regenera. Regresa false (y ya avisó) si no se pudo.
    /// </summary>
    private async Task<bool> AsegurarArchivosAsync(Guid id)
    {
        if (!_svc.EsRemoto || !_svc.HayAlmacen) return true;
        var t = _svc.Almacen.Buscar(id);
        if (t == null) return false;
        CamPreset preset;
        try { preset = (CamPresetStore.Load().FirstOrDefault() ?? new CamPreset()).Clone(); }
        catch (Exception) { preset = new CamPreset(); }
        PreparandoArchivos = true;
        EstadoTexto = $"{t.Folio}: revisando que estén sus programas en esta computadora…";
        try
        {
            var r = await _svc.Almacen.AsegurarArchivosLocalesAsync(id, preset);
            if (!r.Listo)
            {
                _dlg.Error(r.Mensaje);
                EstadoTexto = "⚠ " + r.Mensaje;
                return false;
            }
            if (r.Mensaje.Length > 0) EstadoTexto = "✓ " + r.Mensaje;
            return true;
        }
        catch (Exception ex)
        {
            _dlg.Error($"No se pudieron preparar los programas de {t.Folio}:\n\n{ex.Message}");
            return false;
        }
        finally { PreparandoArchivos = false; }
    }
}
