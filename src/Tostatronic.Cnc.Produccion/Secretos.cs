namespace Tostatronic.Cnc.Produccion;

/// <summary>
/// Dónde se guardan la contraseña o la llave del servidor. NUNCA van en produccion.json: la aplicación de
/// escritorio los cifra por usuario de Windows; las pruebas usan <see cref="SecretosEnMemoria"/>.
/// </summary>
public interface IAlmacenSecretos
{
    /// <summary>El secreto guardado con ese nombre, o null si no hay.</summary>
    string? Leer(string nombre);

    /// <summary>Guarda (o borra, con null o vacío) el secreto.</summary>
    void Guardar(string nombre, string? valor);
}

/// <summary>Nombres de los secretos del servidor.</summary>
public static class SecretosServidor
{
    public const string Contrasena = "servidor-contrasena";
    public const string Llave = "servidor-llave";

    /// <summary>El nombre del secreto que usa ese tipo de acceso.</summary>
    public static string Nombre(AutenticacionServidor auth) =>
        auth == AutenticacionServidor.Llave ? Llave : Contrasena;
}

/// <summary>Secretos en memoria (pruebas, o cuando no se quiere guardar nada en disco).</summary>
public sealed class SecretosEnMemoria : IAlmacenSecretos
{
    private readonly Dictionary<string, string> _valores = new(StringComparer.Ordinal);

    public string? Leer(string nombre)
    {
        lock (_valores) return _valores.TryGetValue(nombre, out var v) ? v : null;
    }

    public void Guardar(string nombre, string? valor)
    {
        lock (_valores)
        {
            if (string.IsNullOrEmpty(valor)) _valores.Remove(nombre);
            else _valores[nombre] = valor;
        }
    }
}
