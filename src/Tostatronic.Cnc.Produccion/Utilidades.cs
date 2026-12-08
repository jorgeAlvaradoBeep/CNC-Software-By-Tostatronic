using System.Globalization;

namespace Tostatronic.Cnc.Produccion;

/// <summary>Formato de números para mensajes: siempre con punto decimal, sin ceros de más.</summary>
public static class Formato
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Número con hasta 3 decimales: 0.9, 0.889, 10.</summary>
    public static string Num(double v, string fmt = "0.###") => v.ToString(fmt, Inv);

    /// <summary>Dinero: "$1,234.50" o "$80".</summary>
    public static string Dinero(decimal v) => "$" + v.ToString("#,0.##", Inv);

    /// <summary>Dinero con dos decimales siempre: "$0.52".</summary>
    public static string Dinero2(decimal v) => "$" + v.ToString("#,0.00", Inv);
}

/// <summary>Escritura atómica: se escribe un temporal junto al destino y luego se reemplaza de un golpe,
/// para que un corte de luz a media escritura no deje el archivo a medias.</summary>
internal static class ArchivoAtomico
{
    public static void Escribir(string path, string contenido)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir != null) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, contenido);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Aparta un archivo dañado como "nombre.corrupto" (o "nombre.corrupto-fecha" si ya hay uno) y regresa la nueva ruta.</summary>
    public static string Apartar(string path)
    {
        string destino = path + ".corrupto";
        if (File.Exists(destino))
            destino = path + ".corrupto-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        File.Move(path, destino);
        return destino;
    }
}

/// <summary>Números de teléfono para WhatsApp.</summary>
public static class Telefono
{
    /// <summary>
    /// Deja solo los dígitos y regresa los 10 del número nacional. Acepta 10 dígitos, o ya con el prefijo
    /// del país (52 + 10, o el antiguo 521 + 10). Lanza ArgumentException con un mensaje claro si no es válido.
    /// </summary>
    public static string Normalizar(string? telefono, string prefijoPais = "52")
    {
        string digitos = new((telefono ?? "").Where(char.IsAsciiDigit).ToArray());
        string prefijo = new((prefijoPais ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digitos.Length == 10) return digitos;
        if (prefijo.Length > 0)
        {
            if (digitos.Length == prefijo.Length + 10 && digitos.StartsWith(prefijo)) return digitos[prefijo.Length..];
            if (digitos.Length == prefijo.Length + 11 && digitos.StartsWith(prefijo + "1")) return digitos[(prefijo.Length + 1)..];
        }
        throw new ArgumentException(
            string.IsNullOrWhiteSpace(telefono)
                ? "Falta el teléfono del cliente."
                : $"El teléfono \"{telefono}\" no es válido: deben ser 10 dígitos (o con el prefijo {prefijo} al inicio).");
    }

    /// <summary>¿Es un teléfono válido?</summary>
    public static bool EsValido(string? telefono, string prefijoPais = "52")
    {
        try { Normalizar(telefono, prefijoPais); return true; }
        catch (ArgumentException) { return false; }
    }
}
