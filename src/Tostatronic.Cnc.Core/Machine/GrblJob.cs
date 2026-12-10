using System.Diagnostics;
using System.Globalization;
using System.Text;
using Tostatronic.Cnc.Core.GCode;
using Tostatronic.Cnc.Core.Leveling;
using Tostatronic.Cnc.Core.Motion;
using Tostatronic.Cnc.Core.Protocol;

namespace Tostatronic.Cnc.Core.Machine;

/// <summary>
/// Ejecuta un programa de G-code en GRBL. El programa pasa por el mismo parser que usa la
/// Wegstr (ciclos de taladrado expandidos, comando modal, comentarios fuera) y se vuelve a
/// escribir línea por línea en G-code limpio que GRBL entiende, esperando el "ok" de cada
/// una. Con la calibración de altura activa, cada corte se parte en tramos cortos y a cada
/// uno se le suma el desnivel de la placa en ese punto.
///
/// PAUSA es la pausa de GRBL (feed hold): la máquina frena al instante y sigue con INICIO,
/// pero mientras tanto no acepta movimientos manuales. PARADA frena, vacía la cola y apaga el
/// husillo: el trabajo termina ahí (INICIO lo empieza de nuevo). En un M0 (cambio de
/// herramienta) la máquina queda libre para mover y fijar Z0, y al continuar regresa sola.
/// </summary>
public sealed class GrblJob : IJobInfo
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly GrblController _m;
    private readonly GCodeProgram _program;
    private readonly GCodeStream _stream;
    private readonly Stopwatch _elapsed = new();

    private double _x, _y, _z;            // posición NOMINAL del programa (mm, sin compensación)
    private double _feed;
    private double _sentFeed = double.NaN;
    private string _lastCommand = "";
    private bool _programSpindle;
    private double _programRpm;
    private bool _toolChangeHandled;      // el último M6 ya pausó/cambió: un M0 inmediato no vuelve a pausar

    private LevelingMap? _map;
    private double _lastOff;
    private double _segMm = 1.0;
    private double _trimSent;             // profundidad extra que ya lleva la última Z mandada (mm)

    private volatile bool _holdPaused;
    private volatile bool _stopRequested;
    private volatile bool _discarded;
    private volatile TaskCompletionSource? _resumeSignal;
    private Task? _task;
    private bool _holdsActivity;

    public GrblJob(GrblController m, GCodeProgram program)
    {
        _m = m;
        _program = program;
        _stream = new GCodeStream(program);
        _feed = m.Settings.GrblDefaultFeedMmMin;
    }

    public GCodeProgram Program => _program;
    public bool IsStarted => _task != null;
    public bool IsRunning => _task is { IsCompleted: false };
    public bool IsFinished { get; private set; }
    /// <summary>El trabajo se detuvo o falló: ya no se puede reanudar, solo reiniciar.</summary>
    public bool IsDead { get; private set; }

    public int CurrentSourceLine { get; private set; }
    public string CurrentLineText { get; private set; } = "";
    public double ProgressPercent =>
        _stream.ParsedCount == 0 ? 0 : Math.Min(100.0, 100.0 * _stream.ParsedPosition / _stream.ParsedCount);
    public TimeSpan Elapsed => _elapsed.Elapsed;
    public string? WaitMessage { get; private set; }

    /// <summary>Líneas enviadas a GRBL (para diagnóstico y pruebas).</summary>
    public int SentLines { get; private set; }

    internal void Start()
    {
        // el que llama ya adquirió la actividad del controlador
        _holdsActivity = true;
        _map = _m.MapForJob();
        if (_map != null)
            _segMm = Math.Clamp(_map.RasterMm / 2.0, 0.5, 1.0);
        _task = Task.Run(() => RunAsync(_m.EstopToken));
    }

    public void RequestPause()
    {
        if (!IsRunning || _holdPaused || _resumeSignal != null) return;
        if (_m.Status != MachineStatus.Ejecutando) return;
        _holdPaused = true;
        _elapsed.Stop();
        _m.Link?.SendRealtime(GrblLink.FeedHold);
        _m.SetStatus(MachineStatus.Pausado);
        _m.RaiseLog("Trabajo en pausa (el husillo sigue encendido). INICIO continúa; PARADA lo termina.");
    }

    public void Resume()
    {
        var signal = _resumeSignal;
        if (signal != null)
        {
            signal.TrySetResult();
            return;
        }
        if (_holdPaused)
        {
            _holdPaused = false;
            _m.Link?.SendRealtime(GrblLink.CycleStart);
            _elapsed.Start();
            _m.SetStatus(MachineStatus.Ejecutando);
        }
    }

    public void RequestStop()
    {
        if (!IsRunning || _stopRequested) return;
        _stopRequested = true;
        var signal = _resumeSignal;
        if (signal != null)
        {
            // esperando el cambio de herramienta: la máquina ya está quieta y con el husillo apagado
            signal.TrySetCanceled();
            return;
        }
        _ = _m.HoldAndResetAsync();
    }

    internal void Discard()
    {
        _discarded = true;
        _resumeSignal?.TrySetCanceled();
    }

    private Task SendAsync(string line, CancellationToken ct)
    {
        if (_stopRequested || _discarded) throw new OperationCanceledException();
        SentLines++;
        return _m.SendAsync(line, ct);
    }

    private static string N(double v) => v.ToString("0.000", Inv);
    private static string F(double v) => v.ToString("0.###", Inv);

    private async Task RunAsync(CancellationToken estop)
    {
        _m.SetStatus(MachineStatus.Ejecutando);
        _elapsed.Start();
        try
        {
            await SendAsync("G21 G90 G94 G17", estop).ConfigureAwait(false);
            await _m.SyncAsync(estop).ConfigureAwait(false);
            var st = await _m.FreshStatusAsync(estop).ConfigureAwait(false);
            _x = st.Wx; _y = st.Wy; _z = st.Wz;

            if (_map != null)
                _m.RaiseLog($"Calibración de altura aplicada al trabajo ({_map.OffsetCount} puntos, tramos de {_segMm:0.#} mm).");
            if (_m.ExtraDepthMm != 0)
                _m.RaiseLog($"Ajuste de profundidad aplicado al trabajo: {ExtraDepth.Describe(_m.ExtraDepthMm)}.");
            if (_m.Settings.AutoSpindle)
                await SpindleOnAsync(_m.DefaultSpindleRpm, spinUp: true, estop).ConfigureAwait(false);

            while (true)
            {
                estop.ThrowIfCancellationRequested();
                if (_discarded || _stopRequested) throw new OperationCanceledException();

                var line = _stream.Next();
                if (line == null)
                    break;

                CurrentSourceLine = line.SourceIndex + 1;
                if (line.Raw.Length > 0) CurrentLineText = line.Raw;

                if (!await ExecuteLineAsync(line, estop).ConfigureAwait(false))
                    break;
            }

            await _m.SyncAsync(estop).ConfigureAwait(false);
            await SendAsync("M5", estop).ConfigureAwait(false);
            _m.SetSpindleFlag(false);
            await _m.FreshStatusAsync(estop).ConfigureAwait(false);
            _elapsed.Stop();
            IsFinished = true;
            _m.SetStatus(MachineStatus.Terminado);
            _m.RaiseLog("Trabajo terminado.");
        }
        catch (OperationCanceledException)
        {
            if (!_discarded)
            {
                _m.SetStatus(MachineStatus.Detenido);
                _m.RaiseLog("Trabajo detenido. INICIO lo empieza desde el principio.");
            }
        }
        catch (GrblResetException)
        {
            _m.SetStatus(MachineStatus.Detenido);
            if (_stopRequested)
                _m.RaiseLog("Trabajo detenido (cola de GRBL vaciada, husillo apagado). INICIO lo empieza desde el principio.");
            else
                _m.RaiseWarning("GRBL se reinició a medio trabajo; el trabajo se detuvo. Revisa los ceros antes de repetirlo.");
        }
        catch (GrblErrorException ex)
        {
            _m.RaiseWarning($"Línea {CurrentSourceLine}: {ex.Message} El trabajo se detuvo.");
            _stopRequested = true;
            await _m.HoldAndResetAsync().ConfigureAwait(false);
            _m.SetStatus(MachineStatus.Detenido);
        }
        catch (GrblAlarmException)
        {
            // el aviso con la causa ya lo dio el controlador
            _m.SetSpindleFlag(false);
            _m.SetStatus(MachineStatus.Alarma);
        }
        catch (MachineTimeoutException)
        {
            _m.SetStatus(MachineStatus.Detenido);
            _m.RaiseWarning("GRBL dejó de responder a medio trabajo. La máquina termina lo poco que tenía en cola y se detiene; " +
                            "revisa el cable USB. Si hace falta, usa el paro de la propia máquina.");
        }
        catch (Exception ex)
        {
            _m.SetStatus(MachineStatus.Detenido);
            _m.RaiseWarning("Error en el trabajo: " + ex.Message);
            _stopRequested = true;
            await _m.HoldAndResetAsync().ConfigureAwait(false);
        }
        finally
        {
            _elapsed.Stop();
            _holdPaused = false;
            IsDead = !IsFinished;
            if (_holdsActivity)
            {
                _holdsActivity = false;
                _m.ReleaseActivity();
            }
            _m.RaiseChanged();
        }
    }

    private async Task SpindleOnAsync(double rpm, bool spinUp, CancellationToken ct)
    {
        _programSpindle = true;
        _programRpm = rpm;
        await SendAsync($"M3 S{F(rpm)}", ct).ConfigureAwait(false);
        _m.SetSpindleFlag(true);
        if (spinUp && _m.Settings.GrblSpindleSpinUpS > 0)
            await SendAsync($"G4 P{F(_m.Settings.GrblSpindleSpinUpS)}", ct).ConfigureAwait(false);
    }

    /// <summary>Devuelve false cuando el programa termina (M2/M30).</summary>
    private async Task<bool> ExecuteLineAsync(GCodeLine line, CancellationToken ct)
    {
        if (line.F is double f && f > 0)
            _feed = f;

        switch (line.Command)
        {
            case "G00":
            case "G01":
            {
                bool rapid = line.Command == "G00";
                if (line.X == null && line.Y == null && line.Z == null)
                    break; // solo F: ya quedó anotado
                double tx = line.X ?? _x, ty = line.Y ?? _y, tz = line.Z ?? _z;
                if (_map != null)
                {
                    await LeveledLinearAsync(rapid, tx, ty, tz, ct).ConfigureAwait(false);
                }
                else
                {
                    // la profundidad extra baja toda la Z; si cambió desde la última Z mandada,
                    // este movimiento lleva Z aunque la línea no la traiga
                    double trim = _m.ExtraDepthMm;
                    var sb = new StringBuilder(rapid ? "G0" : "G1");
                    if (line.X is double x) sb.Append(" X").Append(N(x));
                    if (line.Y is double y) sb.Append(" Y").Append(N(y));
                    if (line.Z != null || trim != _trimSent)
                    {
                        sb.Append(" Z").Append(N(tz - trim));
                        _trimSent = trim;
                    }
                    if (!rapid) AppendFeed(sb);
                    await SendAsync(sb.ToString(), ct).ConfigureAwait(false);
                }
                _x = tx; _y = ty; _z = tz;
                break;
            }
            case "G02":
            case "G03":
            {
                double tx = line.X ?? _x, ty = line.Y ?? _y, tz = line.Z ?? _z;
                bool cw = line.Command == "G02";
                if (_map != null)
                {
                    // con compensación de altura el arco se manda como tramos rectos
                    var points = ArcTessellator.Tessellate(_x, _y, tx, ty, line.I!.Value, line.J!.Value, cw).ToList();
                    double z0 = _z;
                    for (int k = 0; k < points.Count; k++)
                    {
                        double zk = z0 + (tz - z0) * (k + 1) / points.Count;
                        await LeveledLinearAsync(false, points[k].X, points[k].Y, zk, ct).ConfigureAwait(false);
                        _x = points[k].X; _y = points[k].Y; _z = zk;
                    }
                }
                else
                {
                    double trim = _m.ExtraDepthMm;
                    var sb = new StringBuilder(cw ? "G2" : "G3");
                    sb.Append(" X").Append(N(tx)).Append(" Y").Append(N(ty));
                    if (Math.Abs(tz - _z) > 1e-9 || trim != _trimSent)
                    {
                        sb.Append(" Z").Append(N(tz - trim));
                        _trimSent = trim;
                    }
                    sb.Append(" I").Append(N(line.I!.Value)).Append(" J").Append(N(line.J!.Value));
                    AppendFeed(sb);
                    await SendAsync(sb.ToString(), ct).ConfigureAwait(false);
                }
                _x = tx; _y = ty; _z = tz;
                break;
            }
            case "G04":
            {
                double seconds = line.P ?? 0;
                if (seconds > 0)
                {
                    _m.RaiseLog($"Pausa G4 de {seconds:F1} s.");
                    await SendAsync($"G4 P{F(seconds)}", ct).ConfigureAwait(false);
                }
                break;
            }
            case "M03":
            case "M04":
                await SpindleOnAsync(line.S is double s && s > 0 ? s : _m.DefaultSpindleRpm, spinUp: false, ct).ConfigureAwait(false);
                break;
            case "M05":
                _programSpindle = false;
                await SendAsync("M5", ct).ConfigureAwait(false);
                await _m.SyncAsync(ct).ConfigureAwait(false);
                _m.SetSpindleFlag(false);
                break;
            case "M00":
            {
                if (_lastCommand == "M06" && _toolChangeHandled)
                {
                    // "M6 / M0" de otros CAM: el M6 ya hizo el cambio; no pausar dos veces
                    _m.RaiseLog("M0 tras el M6: el cambio de herramienta ya se hizo; se continúa.");
                    break;
                }
                string msg = _lastCommand == "M06"
                    ? ToolPrefix(line) + "Cambia la herramienta y presiona INICIO para continuar."
                    : "Paro del programa (M0). Presiona INICIO para continuar.";
                await ToolWaitAsync(msg, ct).ConfigureAwait(false);
                break;
            }
            case "M06":
                _toolChangeHandled = false;
                if (_m.Settings.AutoToolChange)
                {
                    await AutoToolChangeAsync(line, ct).ConfigureAwait(false);
                    _toolChangeHandled = true;
                }
                else if (_stream.Peek()?.Command != "M00")
                {
                    // M6 sin M0 detrás (archivo único del generador de PCB): pausa como un M0 de
                    // cambio de herramienta; Z0 se fija a mano. Con M0 detrás, avisa el M0.
                    await ToolWaitAsync(ToolPrefix(line) + "Cambia la herramienta, fija Z0 a mano y presiona INICIO para continuar.", ct)
                        .ConfigureAwait(false);
                    _toolChangeHandled = true;
                }
                break;
            case "M47":
                await _m.SyncAsync(ct).ConfigureAwait(false);
                _stream.Rewind();
                _m.RaiseLog("M47: el programa vuelve a empezar.");
                break;
            case "M02":
            case "M30":
                return false;
            default:
                if (line.Command.Length > 0)
                    _m.RaiseLog($"Código no soportado, se ignora: {line.Command} (línea {line.SourceIndex + 1}).");
                break;
        }

        if (line.Command.Length > 0)
            _lastCommand = line.Command;
        return true;
    }

    private void AppendFeed(StringBuilder sb)
    {
        if (_feed == _sentFeed) return;
        sb.Append(" F").Append(F(_feed));
        _sentFeed = _feed;
    }

    /// <summary>Desnivel de la placa en (x, y), en mm; fuera del área sondeada se conserva el último.</summary>
    private double Offset(double x, double y)
    {
        var s = _m.Settings;
        if (_map!.TryInterpolate(s.StepsFromMm(Axis.X, x), s.StepsFromMm(Axis.Y, y), out int steps))
            _lastOff = steps * _map.MmPerStepZ;
        return _lastOff;
    }

    /// <summary>
    /// Movimiento recto con compensación de altura desde la posición nominal actual: los cortes
    /// se parten en tramos de <see cref="_segMm"/> y cada uno termina en su Z nominal más el
    /// desnivel local; los rápidos solo se compensan en su punto final.
    /// </summary>
    private async Task LeveledLinearAsync(bool rapid, double tx, double ty, double tz, CancellationToken ct)
    {
        double dx = tx - _x, dy = ty - _y, dz = tz - _z;
        double len = Math.Sqrt(dx * dx + dy * dy);
        int n = rapid ? 1 : Math.Max(1, (int)Math.Ceiling(len / _segMm));
        for (int k = 1; k <= n; k++)
        {
            double t = (double)k / n;
            double x = _x + dx * t, y = _y + dy * t, z = _z + dz * t;
            double trim = _m.ExtraDepthMm;
            _trimSent = trim;
            var sb = new StringBuilder(rapid ? "G0" : "G1");
            sb.Append(" X").Append(N(x)).Append(" Y").Append(N(y)).Append(" Z").Append(N(z + Offset(x, y) - trim));
            if (!rapid) AppendFeed(sb);
            await SendAsync(sb.ToString(), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Paro del programa (M0, cambio de herramienta): espera a que la máquina termine, apaga el
    /// husillo y suelta la actividad para permitir jog, IR A POSICIÓN y fijar ceros. Con INICIO
    /// regresa a la posición de trabajo donde se quedó, enciende el husillo y continúa.
    /// </summary>
    private async Task ToolWaitAsync(string message, CancellationToken ct)
    {
        await _m.SyncAsync(ct).ConfigureAwait(false);
        await SendAsync("M5", ct).ConfigureAwait(false);
        await _m.SyncAsync(ct).ConfigureAwait(false);
        _m.SetSpindleFlag(false);
        var at = await _m.FreshStatusAsync(ct).ConfigureAwait(false);

        await WaitForUserAsync(message, ct).ConfigureAwait(false);

        await SendAsync("G90", ct).ConfigureAwait(false);
        var now = await _m.FreshStatusAsync(ct).ConfigureAwait(false);
        bool moved = Math.Abs(now.Wx - at.Wx) > 0.002 || Math.Abs(now.Wy - at.Wy) > 0.002 || Math.Abs(now.Wz - at.Wz) > 0.002;
        if (moved)
        {
            _m.SetStatus(MachineStatus.Regresando);
            if (now.Wz < at.Wz)
            {
                // está más abajo: primero subir, luego trasladarse
                await SendAsync($"G0 Z{N(at.Wz)}", ct).ConfigureAwait(false);
                await SendAsync($"G0 X{N(at.Wx)} Y{N(at.Wy)}", ct).ConfigureAwait(false);
            }
            else
            {
                await SendAsync($"G0 X{N(at.Wx)} Y{N(at.Wy)}", ct).ConfigureAwait(false);
                await SendAsync($"G0 Z{N(at.Wz)}", ct).ConfigureAwait(false);
            }
            await _m.SyncAsync(ct).ConfigureAwait(false);
        }

        _m.SetStatus(MachineStatus.Ejecutando);
        if (_programSpindle)
            await SpindleOnAsync(_programRpm, spinUp: true, ct).ConfigureAwait(false);
        _elapsed.Start();
    }

    /// <summary>
    /// Espera a que el usuario pulse INICIO con la máquina quieta: estado EsperandoHerramienta,
    /// aviso visible y la actividad suelta (jog, IR A POSICIÓN, ceros y DESBLOQUEAR funcionan).
    /// PARADA o paro de emergencia la cancelan (el trabajo termina).
    /// </summary>
    private async Task WaitForUserAsync(string message, CancellationToken ct)
    {
        _elapsed.Stop();
        WaitMessage = message;
        _m.SetStatus(MachineStatus.EsperandoHerramienta);
        _m.RaiseWarning(message);

        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _resumeSignal = signal;
        _holdsActivity = false;
        _m.ReleaseActivity();
        try
        {
            await signal.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _resumeSignal = null;
            WaitMessage = null;
        }
        await _m.AcquireActivityAsync(ct).ConfigureAwait(false);
        _holdsActivity = true;
        if (_discarded || _stopRequested) throw new OperationCanceledException();
    }

    // ---- cambio de herramienta automático (M6 con AutoToolChange) ----

    /// <summary>"CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos. " si el G-code trae ese comentario.</summary>
    private string ToolPrefix(GCodeLine line) =>
        ToolChangeText.Describe(_program, line.SourceIndex) is string t ? t + ". " : "";

    /// <summary>
    /// M6 con cambio automático: (1) espera a que GRBL vacíe la cola, apaga el husillo (M5) y
    /// espera a que pare (G4); (2) sube SOLO Z a la altura de cambio en coordenadas de trabajo
    /// (si ya está más arriba no baja); (3) queda en EsperandoHerramienta con la máquina libre;
    /// (4) con INICIO, husillo apagado: si Z quedó más abajo sube primero, va a X0 Y0 a esa
    /// altura, sondea con G38.3 (rápido y luego lento, como la calibración) como máximo la altura
    /// actual + <see cref="Config.MachineSettings.ToolChangeProbeExtraMm"/>, deja Z0 de trabajo en el
    /// contacto (G53 G0 al contacto + G10 L20 P0 Z0), sube a la Z segura, enciende el husillo con
    /// su espera y sigue con la línea siguiente (no regresa a donde se pausó). (5) Sin contacto o
    /// con la sonda ya cerrada (alarma 4): no sigue el programa, vuelve a esperar para reintentar.
    /// PARADA o paro de emergencia terminan el trabajo, como en el resto de GRBL.
    /// </summary>
    private async Task AutoToolChangeAsync(GCodeLine line, CancellationToken ct)
    {
        var s = _m.Settings;
        string what = ToolChangeText.Describe(_program, line.SourceIndex) ?? "Cambio de herramienta (M6)";
        string message = what + ". Cambia la herramienta, conecta la pinza de la sonda y pulsa INICIO: " +
                         "la máquina irá a X0 Y0 y tocará el cobre para fijar Z0.";
        double changeZ = Math.Max(0, s.ToolChangeZMm);
        double spin = Math.Clamp(s.GrblSpindleSpinUpS, 0, 30);

        // 1) cola vacía y husillo parado
        await _m.SyncAsync(ct).ConfigureAwait(false);
        await SendAsync("M5", ct).ConfigureAwait(false);
        _m.SetSpindleFlag(false);
        if (spin > 0)
            await SendAsync($"G4 P{F(spin)}", ct).ConfigureAwait(false);
        await _m.SyncAsync(ct).ConfigureAwait(false);
        _m.RaiseLog($"{what}: husillo apagado; Z sube a {changeZ:0.###} mm.");

        // 2) solo Z, a la altura de cambio (nunca bajar)
        await SendAsync("G90", ct).ConfigureAwait(false);
        var st = await _m.FreshStatusAsync(ct).ConfigureAwait(false);
        if (st.Wz < changeZ)
        {
            await SendAsync($"G0 Z{N(changeZ)}", ct).ConfigureAwait(false);
            await _m.SyncAsync(ct).ConfigureAwait(false);
        }

        while (true)
        {
            // 3) esperar el cambio
            await WaitForUserAsync(message, ct).ConfigureAwait(false);
            try
            {
                // 4) X0 Y0, toque y Z0
                await ProbeNewToolAsync(changeZ, ct).ConfigureAwait(false);
                break;
            }
            catch (ProbeAbortException ex)
            {
                if (_m.GrblState == GrblState.Alarm)
                {
                    message = ex.Message + " Después pulsa INICIO para repetir el toque en X0 Y0.";
                    continue;
                }
                message = "La sonda no tocó el cobre en X0 Y0: revisa la pinza y pulsa INICIO para reintentar " +
                          "(PARADA para terminar el trabajo).";
                // sin contacto la herramienta está libre: se sube de nuevo a la altura de cambio
                await SendAsync("G90", ct).ConfigureAwait(false);
                await SendAsync($"G0 Z{N(changeZ)}", ct).ConfigureAwait(false);
                await _m.SyncAsync(ct).ConfigureAwait(false);
                await _m.FreshStatusAsync(ct).ConfigureAwait(false);
            }
        }

        // la posición nominal sigue desde aquí: X0 Y0 y la Z segura sobre el Z0 nuevo
        double retract = Math.Max(0.5, s.ToolChangeRetractMm);
        _x = 0; _y = 0; _z = retract;
        _trimSent = 0;          // está en la Z segura sin profundidad extra: la siguiente Z la vuelve a llevar
        _sentFeed = double.NaN; // el G38.3 dejó en GRBL el F de la sonda: el siguiente corte manda su F
        _m.SetStatus(MachineStatus.Ejecutando);
        await SpindleOnAsync(_programRpm > 0 ? _programRpm : _m.DefaultSpindleRpm, spinUp: true, ct).ConfigureAwait(false);
        _elapsed.Start();
    }

    /// <summary>Paso 4 del cambio automático. Lanza <see cref="ProbeAbortException"/> si no tocó.</summary>
    private async Task ProbeNewToolAsync(double changeZ, CancellationToken ct)
    {
        var s = _m.Settings;
        _m.SetStatus(MachineStatus.Regresando);
        if (_m.GrblState == GrblState.Alarm)
            throw new ProbeAbortException("GRBL está en alarma: pulsa DESBLOQUEAR.");

        double feed = Math.Clamp(s.GrblProbeFeedMmMin, 5, 500);
        double fast = Math.Min(feed * 4, 250);
        double retract = Math.Max(0.5, s.ToolChangeRetractMm);

        await SendAsync("M5", ct).ConfigureAwait(false);
        _m.SetSpindleFlag(false);
        await SendAsync("G90", ct).ConfigureAwait(false);
        var st = await _m.FreshStatusAsync(ct).ConfigureAwait(false);
        // si durante la espera se bajó Z, primero subir (solo Z) a la altura de cambio
        if (st.Wz < changeZ)
            await SendAsync($"G0 Z{N(changeZ)}", ct).ConfigureAwait(false);
        await SendAsync("G0 X0 Y0", ct).ConfigureAwait(false);
        await _m.SyncAsync(ct).ConfigureAwait(false);
        st = await _m.FreshStatusAsync(ct).ConfigureAwait(false);

        // bajar con la sonda: como máximo hasta ToolChangeProbeExtraMm por debajo del Z0 anterior
        double maxDown = st.Wz + Math.Max(0, s.ToolChangeProbeExtraMm);
        _m.RaiseLog($"Buscando el cobre en X0 Y0 con la sonda (baja hasta {maxDown:0.###} mm).");
        double rough = await _m.ProbeDownAsync(maxDown, fast, "X0 Y0", ct).ConfigureAwait(false);
        await SendAsync($"G53 G0 Z{N(rough + 1.0)}", ct).ConfigureAwait(false);
        double z0 = await _m.ProbeDownAsync(3.0, feed, "X0 Y0", ct).ConfigureAwait(false);
        // Z0 de trabajo exactamente en el contacto, igual que la referencia de la calibración
        await SendAsync($"G53 G0 Z{N(z0)}", ct).ConfigureAwait(false);
        await SendAsync("G10 L20 P0 Z0", ct).ConfigureAwait(false);
        _m.RaiseLog("Herramienta nueva: Z0 fijado al tocar el cobre en X0 Y0.");
        await SendAsync($"G0 Z{N(retract)}", ct).ConfigureAwait(false);
        await _m.SyncAsync(ct).ConfigureAwait(false);
        await _m.FreshStatusAsync(ct).ConfigureAwait(false);
    }
}
