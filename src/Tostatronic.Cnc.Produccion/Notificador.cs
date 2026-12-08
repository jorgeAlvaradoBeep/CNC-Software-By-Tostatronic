namespace Tostatronic.Cnc.Produccion;

/// <summary>Mensaje para avisar al cliente que su placa está lista, y el enlace de WhatsApp que lo abre ya escrito.</summary>
public static class Notificador
{
    /// <summary>La plantilla de la configuración con {cliente} {folio} {placa} {total} reemplazados.</summary>
    public static string Mensaje(Trabajo trabajo, ConfiguracionProduccion cfg)
    {
        ArgumentNullException.ThrowIfNull(trabajo);
        ArgumentNullException.ThrowIfNull(cfg);
        return (cfg.PlantillaMensaje ?? "")
            .Replace("{cliente}", trabajo.Cliente)
            .Replace("{folio}", trabajo.Folio)
            .Replace("{placa}", trabajo.Placa)
            .Replace("{total}", Formato.Dinero(trabajo.Total));
    }

    /// <summary>https://wa.me/&lt;prefijo&gt;&lt;10 dígitos&gt;?text=&lt;mensaje&gt;. Lanza ArgumentException si el teléfono no es válido.</summary>
    public static string EnlaceWhatsApp(Trabajo trabajo, ConfiguracionProduccion cfg)
    {
        string prefijo = new((cfg.PrefijoPais ?? "").Where(char.IsAsciiDigit).ToArray());
        string numero = Telefono.Normalizar(trabajo.Telefono, prefijo);
        return $"https://wa.me/{prefijo}{numero}?text={Uri.EscapeDataString(Mensaje(trabajo, cfg))}";
    }
}
