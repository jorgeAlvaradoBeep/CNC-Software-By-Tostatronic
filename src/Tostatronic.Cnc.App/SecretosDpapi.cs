using System.IO;
using System.Security.Cryptography;
using System.Text;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>
/// La contraseña o la llave del servidor, cifradas con DPAPI para el usuario de Windows (solo él, en esta
/// computadora, las puede leer). Un archivo por secreto en %APPDATA%\TostatronicCnc\ (o en la carpeta de
/// TOSTATRONIC_CNC_PRODUCCION_DIR si está definida). Nunca en produccion.json.
/// </summary>
public sealed class SecretosDpapi : IAlmacenSecretos
{
    private static readonly byte[] Entropia = Encoding.UTF8.GetBytes("Tostatronic.Cnc.Produccion.Servidor");

    public SecretosDpapi(string? carpeta = null)
    {
        Carpeta = carpeta ?? ConfiguracionProduccion.DirectorioRedirigido
                  ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TostatronicCnc");
    }

    public string Carpeta { get; }

    private string Ruta(string nombre) =>
        Path.Combine(Carpeta, new string(nombre.Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_').ToArray()) + ".secreto");

    public string? Leer(string nombre)
    {
        try
        {
            string ruta = Ruta(nombre);
            if (!File.Exists(ruta)) return null;
            byte[] claro = ProtectedData.Unprotect(File.ReadAllBytes(ruta), Entropia, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(claro);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null; // de otro usuario o dañado: se vuelve a pedir
        }
    }

    public void Guardar(string nombre, string? valor)
    {
        string ruta = Ruta(nombre);
        if (string.IsNullOrEmpty(valor))
        {
            if (File.Exists(ruta)) File.Delete(ruta);
            return;
        }
        Directory.CreateDirectory(Carpeta);
        byte[] cifrado = ProtectedData.Protect(Encoding.UTF8.GetBytes(valor), Entropia, DataProtectionScope.CurrentUser);
        string tmp = ruta + ".tmp";
        File.WriteAllBytes(tmp, cifrado);
        File.Move(tmp, ruta, overwrite: true);
    }
}
