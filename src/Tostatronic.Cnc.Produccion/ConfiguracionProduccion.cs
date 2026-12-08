using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Tostatronic.Cnc.Produccion;

/// <summary>Dónde viven los trabajos: solo en esta computadora, o sincronizados con un servidor.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModoDatos
{
    /// <summary>Todo en la carpeta de datos de esta computadora (lo de siempre).</summary>
    Local,
    /// <summary>La carpeta local es la copia de trabajo y se sincroniza con un servidor (varias sucursales).</summary>
    Remoto,
}

/// <summary>Cómo se identifica esta computadora ante el servidor.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutenticacionServidor
{
    /// <summary>POST Auth/login con usuario y contraseña; luego "Authorization: Bearer".</summary>
    UsuarioContrasena,
    /// <summary>Cabecera "X-Api-Key" en cada petición, sin login.</summary>
    Llave,
}

/// <summary>Precio fijo por medida de placa (una cara). Una placa paga la tarifa más barata en la que cabe.</summary>
public sealed class Tarifa
{
    public double AnchoCm { get; set; }
    public double AltoCm { get; set; }
    public decimal Precio { get; set; }

    public Tarifa() { }

    public Tarifa(double anchoCm, double altoCm, decimal precio)
    {
        AnchoCm = anchoCm;
        AltoCm = altoCm;
        Precio = precio;
    }

    /// <summary>Nombre legible, p. ej. "10×5 cm".</summary>
    public string Nombre => $"{Formato.Num(AnchoCm)}×{Formato.Num(AltoCm)} cm";

    /// <summary>¿Cabe una placa de esas medidas (cm) en esta tarifa, en cualquiera de las dos orientaciones?</summary>
    public bool Cabe(double anchoCm, double altoCm)
    {
        const double tol = 0.01;
        return (anchoCm <= AnchoCm + tol && altoCm <= AltoCm + tol) ||
               (anchoCm <= AltoCm + tol && altoCm <= AnchoCm + tol);
    }

    public double AreaCm2 => AnchoCm * AltoCm;
}

/// <summary>
/// Números del taller para validar, cotizar y llevar la producción. Todo es editable; los defaults son
/// los costos reales del dueño. Se guarda como JSON en %APPDATA%\TostatronicCnc\produccion.json
/// (o en la carpeta de <see cref="VariableDirectorio"/>, si está definida).
/// </summary>
public sealed class ConfiguracionProduccion
{
    // ---- máquina ----

    /// <summary>Lo que cuesta una máquina nueva (MXN): meta del fondo de reposición.</summary>
    public decimal CostoMaquina { get; set; } = 5000m;

    /// <summary>Horas de trabajo que se espera que dure la máquina, para amortizarla por minuto.</summary>
    public double VidaUtilMaquinaHoras { get; set; } = 300;

    // ---- consumibles ----
    // El contorno (fresa de 1 mm) NO se cobra ni se costea: decisión actual del taller, porque casi
    // siempre se corta a mano. Si algún día se cobra, aquí iría su costo y vida.

    /// <summary>Costo de una broca de desbaste (V-bit de aislamiento), MXN.</summary>
    public decimal CostoBrocaDesbaste { get; set; } = 15m;

    /// <summary>Área (cm² de placa, por cara fresada) que aguanta una broca de desbaste: ~4 trabajos de 14×13 cm.</summary>
    public double VidaBrocaDesbasteCm2 { get; set; } = 728;

    /// <summary>Costo de una broca de perforación (caja de 10 por $85), MXN.</summary>
    public decimal CostoBrocaPerforacion { get; set; } = 8.5m;

    /// <summary>Orificios que aguanta una broca de perforación.</summary>
    public double VidaBrocaPerforacionOrificios { get; set; } = 1000;

    // ---- precios ----

    /// <summary>Margen mínimo sobre el costo (%): el precio nunca baja de costo × (1 + margen).</summary>
    public decimal MargenMinimoPct { get; set; } = 30m;

    /// <summary>Tarifas por medida (una cara). Se aplica la más barata en la que la placa cabe.</summary>
    public List<Tarifa> Tarifas { get; set; } = TarifasDefault();

    /// <summary>Multiplicador del precio de tarifa cuando la placa es de dos caras.</summary>
    public decimal FactorDobleCara { get; set; } = 2m;

    /// <summary>Qué parte (%) de (precio cobrado − consumibles) de cada trabajo pagado va al fondo para reponer la máquina.</summary>
    public decimal PorcentajeUtilidadAlFondo { get; set; } = 100m;

    // ---- tiempos para estimar ----

    public double SegundosPorCambioHerramienta { get; set; } = 120;
    public double SegundosExtraPorBarreno { get; set; } = 3;
    public double SegundosPorBajadaAislamiento { get; set; } = 2.5;

    // ---- reglas del taller ----

    public double RecorridoXMm { get; set; } = 100;
    public double RecorridoYMm { get; set; } = 140;

    /// <summary>
    /// Separación entre pistas por debajo de la cual la placa NO se acepta (mm). La fresa mide 0.2 de ancho
    /// efectivo, pero una separación de 0.20 justos no deja margen (así venían los originales que hubo que
    /// rediseñar); 0.25 es la regla que se le pide al cliente.
    /// </summary>
    public double SeparacionMinimaMm { get; set; } = 0.25;

    /// <summary>
    /// true = un solo G-code con aislamiento y barrenos, con pausa en cada cambio de herramienta;
    /// false = un archivo por herramienta. El contorno siempre va aparte.
    /// </summary>
    public bool UnSoloArchivo { get; set; } = true;

    /// <summary>Separación entre pistas con la que la fresa deja un corte limpio (mm).</summary>
    public double SeparacionRecomendadaMm { get; set; } = 0.40;

    /// <summary>Ancho mínimo de pista que sobrevive bien al fresado (mm).</summary>
    public double PistaMinimaMm { get; set; } = 0.40;

    /// <summary>Broca más chica que hay en el taller (mm).</summary>
    public double BrocaMinimaMm { get; set; } = 0.6;

    /// <summary>Broca más grande que la máquina puede usar (mm).</summary>
    public double BrocaMaximaMm { get; set; } = 3.2;

    /// <summary>Más diámetros distintos que esto = demasiados cambios de broca.</summary>
    public int MaxDiametrosDistintos { get; set; } = 4;

    // ---- datos y avisos ----

    /// <summary>Carpeta con trabajos.json, gastos.json y una carpeta por trabajo.</summary>
    public string CarpetaDatos { get; set; } = CarpetaDatosDefault;

    /// <summary>Mensaje para avisar al cliente; marcadores {cliente} {folio} {placa} {total}.</summary>
    public string PlantillaMensaje { get; set; } =
        "Hola {cliente}, tu placa {placa} (folio {folio}) ya está lista para recoger. Total: {total}. ¡Gracias! — Tostatronic";

    /// <summary>Prefijo de país para WhatsApp (México = 52).</summary>
    public string PrefijoPais { get; set; } = "52";

    // ---- dónde se guardan los datos (LOCALES de cada computadora: nunca se sincronizan) ----

    /// <summary>Local (por omisión) o sincronizado con un servidor.</summary>
    public ModoDatos ModoDatos { get; set; } = ModoDatos.Local;

    /// <summary>Dirección base del servidor, p. ej. "http://host:5100/api" (http o https, con o sin "/" final).</summary>
    public string ServidorUrl { get; set; } = "";

    /// <summary>Clave de esta sucursal; se manda como "X-Sucursal-Id" y queda en los trabajos que registra.</summary>
    public string ServidorSucursal { get; set; } = "";

    public AutenticacionServidor ServidorAutenticacion { get; set; } = AutenticacionServidor.UsuarioContrasena;

    /// <summary>Usuario para el login. La contraseña o la llave NO van aquí: van en <see cref="IAlmacenSecretos"/>.</summary>
    public string ServidorUsuario { get; set; } = "";

    /// <summary>
    /// Campos propios de cada computadora: no viajan en el documento compartido "configuracion" ni se
    /// sobrescriben al bajarlo.
    /// </summary>
    public static readonly IReadOnlyList<string> CamposLocales = new[]
    {
        nameof(CarpetaDatos), nameof(ModoDatos), nameof(ServidorUrl), nameof(ServidorSucursal),
        nameof(ServidorAutenticacion), nameof(ServidorUsuario),
    };

    public static List<Tarifa> TarifasDefault() => new()
    {
        new Tarifa(5, 5, 30m),
        new Tarifa(10, 5, 50m),
        new Tarifa(10, 10, 80m),
        new Tarifa(10, 15, 100m),
    };

    /// <summary>
    /// Variable de entorno que redirige la configuración y los datos de producción a otra carpeta (para pruebas
    /// o para tener un taller "de práctica" sin tocar los datos reales): si apunta a una carpeta, la configuración
    /// se lee/guarda en &lt;carpeta&gt;\produccion.json y la carpeta de datos por defecto es &lt;carpeta&gt;\Produccion.
    /// </summary>
    public const string VariableDirectorio = "TOSTATRONIC_CNC_PRODUCCION_DIR";

    /// <summary>La carpeta de <see cref="VariableDirectorio"/>, o null si no está definida.</summary>
    public static string? DirectorioRedirigido =>
        Environment.GetEnvironmentVariable(VariableDirectorio) is { } d && !string.IsNullOrWhiteSpace(d)
            ? Path.GetFullPath(d.Trim().Trim('"'))
            : null;

    public static string CarpetaDatosDefault =>
        DirectorioRedirigido is { } d
            ? Path.Combine(d, "Produccion")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Tostatronic CNC", "Produccion");

    public static string RutaDefault =>
        DirectorioRedirigido is { } d
            ? Path.Combine(d, "produccion.json")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TostatronicCnc", "produccion.json");

    /// <summary>
    /// Revisa que los números tengan sentido antes de guardar. Regresa la lista de problemas en español
    /// (vacía si todo está bien).
    /// </summary>
    public List<string> Validar()
    {
        var p = new List<string>();
        void Positivo(double v, string nombre) { if (!(v > 0) || !double.IsFinite(v)) p.Add($"{nombre} debe ser mayor que 0."); }
        void PositivoM(decimal v, string nombre) { if (v <= 0) p.Add($"{nombre} debe ser mayor que 0."); }
        void NoNegativo(double v, string nombre) { if (!(v >= 0) || !double.IsFinite(v)) p.Add($"{nombre} no puede ser negativo."); }

        PositivoM(CostoMaquina, "El costo de la máquina");
        Positivo(VidaUtilMaquinaHoras, "La vida útil de la máquina");
        PositivoM(CostoBrocaDesbaste, "El costo de la broca de desbaste");
        Positivo(VidaBrocaDesbasteCm2, "La vida de la broca de desbaste");
        PositivoM(CostoBrocaPerforacion, "El costo de la broca de perforación");
        Positivo(VidaBrocaPerforacionOrificios, "La vida de la broca de perforación");
        if (MargenMinimoPct < 0) p.Add("El margen mínimo no puede ser negativo.");
        if (PorcentajeUtilidadAlFondo < 0 || PorcentajeUtilidadAlFondo > 100)
            p.Add("El % de utilidad al fondo debe estar entre 0 y 100.");
        PositivoM(FactorDobleCara, "El factor de doble cara");

        if (Tarifas == null || Tarifas.Count == 0) p.Add("Hace falta al menos una tarifa.");
        else
            for (int i = 0; i < Tarifas.Count; i++)
            {
                var t = Tarifas[i];
                if (!(t.AnchoCm > 0) || !(t.AltoCm > 0) || t.Precio <= 0)
                    p.Add($"La tarifa {i + 1} debe tener ancho, alto y precio mayores que 0.");
            }

        NoNegativo(SegundosPorCambioHerramienta, "El tiempo por cambio de herramienta");
        NoNegativo(SegundosExtraPorBarreno, "El tiempo extra por barreno");
        NoNegativo(SegundosPorBajadaAislamiento, "El tiempo por bajada de aislamiento");

        Positivo(RecorridoXMm, "El recorrido en X");
        Positivo(RecorridoYMm, "El recorrido en Y");
        Positivo(SeparacionMinimaMm, "La separación mínima");
        Positivo(SeparacionRecomendadaMm, "La separación recomendada");
        if (SeparacionRecomendadaMm < SeparacionMinimaMm)
            p.Add("La separación recomendada no puede ser menor que la mínima.");
        Positivo(PistaMinimaMm, "La pista mínima");
        Positivo(BrocaMinimaMm, "La broca mínima");
        Positivo(BrocaMaximaMm, "La broca máxima");
        if (BrocaMaximaMm < BrocaMinimaMm) p.Add("La broca máxima no puede ser menor que la mínima.");
        if (MaxDiametrosDistintos < 1) p.Add("El máximo de diámetros distintos debe ser al menos 1.");

        if (string.IsNullOrWhiteSpace(CarpetaDatos)) p.Add("Falta la carpeta de datos.");
        if (string.IsNullOrWhiteSpace(PlantillaMensaje)) p.Add("Falta la plantilla del mensaje al cliente.");
        if (string.IsNullOrWhiteSpace(PrefijoPais) || !PrefijoPais.Trim().All(char.IsAsciiDigit))
            p.Add("El prefijo de país deben ser solo dígitos (México = 52).");
        if (ModoDatos == ModoDatos.Remoto)
        {
            if (!EsUrlServidorValida(ServidorUrl))
                p.Add("La dirección del servidor debe empezar con http:// o https:// (p. ej. http://192.168.1.50:5100/api).");
            if (string.IsNullOrWhiteSpace(ServidorSucursal))
                p.Add("Falta la clave de sucursal (el servidor la exige para guardar cambios), p. ej. «centro».");
            if (ServidorAutenticacion == AutenticacionServidor.UsuarioContrasena && string.IsNullOrWhiteSpace(ServidorUsuario))
                p.Add("Falta el usuario del servidor.");
        }
        return p;
    }

    /// <summary>¿Es una dirección absoluta http:// o https://?</summary>
    public static bool EsUrlServidorValida(string? url) =>
        Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) &&
        (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(u.Host);

    /// <summary>La dirección del servidor sin espacios ni "/" final y con esquema y host en minúsculas ("" si no es válida).</summary>
    public static string NormalizarUrl(string? url)
    {
        if (!EsUrlServidorValida(url)) return "";
        var u = new Uri(url!.Trim());
        string ruta = u.AbsolutePath.TrimEnd('/');
        return $"{u.Scheme}://{u.Host.ToLowerInvariant()}{(u.IsDefaultPort ? "" : ":" + u.Port)}{ruta}{u.Query}";
    }

    /// <summary>¿La dirección viaja sin cifrar (http://)?</summary>
    public static bool UrlSinCifrar(string? url) =>
        EsUrlServidorValida(url) && new Uri(url!.Trim()).Scheme == Uri.UriSchemeHttp;

    // ---- documento compartido "configuracion" ----

    /// <summary>Los campos de negocio (costos, tarifas, márgenes, reglas, mensaje…) como JSON compacto, sin los locales.</summary>
    public string NegocioJson()
    {
        var nodo = JsonSerializer.SerializeToNode(this, JsonCompacto)!.AsObject();
        foreach (var c in CamposLocales) nodo.Remove(c);
        return nodo.ToJsonString(JsonCompacto);
    }

    /// <summary>
    /// Copia los campos de negocio de <paramref name="json"/> (como lo da <see cref="NegocioJson"/>) a esta
    /// configuración, sin tocar los campos locales. Lanza JsonException si el JSON no es válido.
    /// </summary>
    public void AplicarNegocio(string json)
    {
        var otra = JsonSerializer.Deserialize<ConfiguracionProduccion>(json, Json) ?? throw new JsonException("configuración vacía");
        foreach (var p in typeof(ConfiguracionProduccion).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite || CamposLocales.Contains(p.Name)) continue;
            p.SetValue(this, p.GetValue(otra));
        }
        Tarifas = (otra.Tarifas ?? TarifasDefault()).Select(t => new Tarifa(t.AnchoCm, t.AltoCm, t.Precio)).ToList();
    }

    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Igual que <see cref="Json"/> pero sin sangría (lo que viaja al servidor).</summary>
    internal static readonly JsonSerializerOptions JsonCompacto = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Lee la configuración; si el archivo no existe o está dañado regresa los defaults (nunca lanza).</summary>
    public static ConfiguracionProduccion Load(string? path = null)
    {
        path ??= RutaDefault;
        try
        {
            if (File.Exists(path) &&
                JsonSerializer.Deserialize<ConfiguracionProduccion>(File.ReadAllText(path), Json) is { } cfg)
            {
                cfg.Tarifas ??= TarifasDefault();
                if (string.IsNullOrWhiteSpace(cfg.CarpetaDatos)) cfg.CarpetaDatos = CarpetaDatosDefault;
                return cfg;
            }
        }
        catch (Exception)
        {
            // archivo dañado o ilegible: se regresa a los defaults
        }
        return new ConfiguracionProduccion();
    }

    public void Save(string? path = null)
    {
        path ??= RutaDefault;
        ArchivoAtomico.Escribir(path, JsonSerializer.Serialize(this, Json));
    }

    public ConfiguracionProduccion Clone()
    {
        var c = (ConfiguracionProduccion)MemberwiseClone();
        c.Tarifas = Tarifas.Select(t => new Tarifa(t.AnchoCm, t.AltoCm, t.Precio)).ToList();
        return c;
    }
}
