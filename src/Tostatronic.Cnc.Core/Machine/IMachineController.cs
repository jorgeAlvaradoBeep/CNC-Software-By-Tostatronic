using Tostatronic.Cnc.Core.Config;
using Tostatronic.Cnc.Core.GCode;
using Tostatronic.Cnc.Core.Leveling;
using Tostatronic.Cnc.Core.Motion;

namespace Tostatronic.Cnc.Core.Machine;

/// <summary>Lo que la interfaz necesita saber del trabajo en curso, sin importar la máquina.</summary>
public interface IJobInfo
{
    GCodeProgram Program { get; }
    bool IsStarted { get; }
    bool IsRunning { get; }
    bool IsFinished { get; }
    int CurrentSourceLine { get; }
    string CurrentLineText { get; }
    double ProgressPercent { get; }
    TimeSpan Elapsed { get; }
}

/// <summary>
/// Operaciones de máquina que usa la ventana principal. La implementan
/// <see cref="MachineController"/> (Wegstr) y <see cref="GrblController"/> (GRBL 1.1).
/// </summary>
public interface IMachineController : IDisposable
{
    MachineKind Kind { get; }
    MachineSettings Settings { get; }

    /// <summary>Posición de trabajo en mm.</summary>
    double Xmm { get; }
    double Ymm { get; }
    double Zmm { get; }

    bool SpindleOn { get; }
    int SpeedPercent { get; set; }
    MachineStatus Status { get; }
    bool IsConnected { get; }
    bool SimulationMode { get; set; }
    bool ProbeLatch { get; }

    GCodeProgram? Program { get; }
    IJobInfo? Job { get; }

    LevelingMap? Leveling { get; }
    bool HasPausedCalibration { get; }
    LevelingMap? CalibrationMap { get; }
    int CalibrationDone { get; }
    bool ApplyLeveling { get; set; }

    /// <summary>
    /// Profundidad extra de corte en mm (0 = ninguna; positivo = más abajo; negativo = más arriba),
    /// entre <see cref="ExtraDepth.MinMm"/> y <see cref="ExtraDepth.MaxMm"/>. Mueve toda la Z del
    /// trabajo esa cantidad, como si Z0 estuviera más abajo (o más arriba). Se puede cambiar con el trabajo corriendo o en pausa: se aplica en los comandos
    /// siguientes. No se guarda en disco: cada sesión empieza en 0.
    /// </summary>
    double ExtraDepthMm { get; set; }

    /// <summary>(puntos sondeados, total, desnivel del último punto en mm).</summary>
    event Action<int, int, double>? LevelingProgress;
    event Action? Changed;
    event Action<string>? Log;
    event Action<string>? Warning;
    /// <summary>(datos, esSalida). Wegstr: bytes del paquete; GRBL: la línea en ASCII.</summary>
    event Action<byte[], bool>? RawTraffic;

    Task<bool> ConnectAsync(string? portName = null);
    Task<string?> SearchPortsAsync();
    void Disconnect();

    void ZeroAxis(Axis axis);
    void ZeroAll();
    Task SetSpindleAsync(bool on);

    void StartJog(Axis axis, int direction);
    void StopJog(Axis axis);
    void StopAllJog();
    Task JogStepAsync(Axis axis, int direction, double mm);
    Task MoveToAsync(double? xMm, double? yMm, double? zMm, bool relative);
    Task GoToZeroAsync();

    void LoadProgram(string path);
    void CloseProgram();
    /// <summary>Gira 90° más el programa cargado (a la cuarta vuelve al original). El trabajo empieza
    /// de nuevo y el mapa de alturas se descarta, porque ya no corresponde. Devuelve false si no se pudo.</summary>
    bool RotateProgram();
    void StartOrResumeJob();
    void PauseJob();
    void StopJob();
    void RewindJob();

    Task AutoLevelAsync();
    void EmergencyStop();

    /// <summary>La máquina acepta comandos de texto desde la consola (GRBL: $$, $H, $X, G-code).</summary>
    bool SupportsConsoleCommands { get; }
    /// <summary>Quita el bloqueo de alarma (GRBL: $X). Sin efecto en Wegstr.</summary>
    Task UnlockAsync();
    Task SendConsoleCommandAsync(string command);
}

/// <summary>Límites del ajuste de profundidad extra de la ventana principal.</summary>
public static class ExtraDepth
{
    /// <summary>Cuánto cambia con cada pulsación (mm).</summary>
    public const double StepMm = 0.01;
    /// <summary>Por encima de esto se avisa: el V-bit corta más ancho y las pistas adelgazan.</summary>
    public const double WarnAboveMm = 0.05;
    /// <summary>Tope duro (mm): más que esto ya no es un ajuste fino; hay que revisar Z0 o recalibrar.</summary>
    public const double MaxMm = 0.30;
    /// <summary>Tope hacia arriba (mm, negativo = el corte queda más arriba que lo calibrado).</summary>
    public const double MinMm = -MaxMm;

    public static double Clamp(double mm) =>
        double.IsFinite(mm) ? Math.Round(Math.Clamp(mm, MinMm, MaxMm), 3) + 0.0 : 0;

    /// <summary>«0.02 mm más abajo», «0.02 mm más arriba» o «sin ajuste».</summary>
    public static string Describe(double mm) =>
        mm > 0 ? $"{mm:0.00} mm más abajo" : mm < 0 ? $"{-mm:0.00} mm más arriba" : "sin ajuste";
}

public static class MachineFactory
{
    /// <summary>Crea el controlador que corresponde a <see cref="MachineSettings.MachineKind"/>.</summary>
    public static IMachineController Create(MachineSettings settings) => settings.MachineKind switch
    {
        MachineKind.Grbl => new GrblController(settings),
        _ => new MachineController(settings),
    };
}
