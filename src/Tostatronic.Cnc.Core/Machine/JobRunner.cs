using System.Diagnostics;
using Tostatronic.Cnc.Core.GCode;
using Tostatronic.Cnc.Core.Leveling;
using Tostatronic.Cnc.Core.Motion;
using Tostatronic.Cnc.Core.Protocol;

namespace Tostatronic.Cnc.Core.Machine;

internal sealed class JobInterruptedException : Exception
{
    public JobInterruptedException(string message) : base(message) { }
}

/// <summary>
/// Ejecuta un programa de G-code contra la máquina: convierte cada línea en micro-comandos,
/// los agrupa en paquetes de 3 con cabecera 0xFF, respeta pausa/paro/reanudar (con regreso a
/// la posición pausada si la máquina se movió), M0/M6 (cambio de herramienta), M47, G4,
/// husillo M3/M5 y reporta progreso. Un timeout o una interrupción de la máquina dejan el
/// trabajo en pausa/detenido pero reanudable.
/// </summary>
public sealed class JobRunner : IJobInfo
{
    private readonly MachineController _m;
    private readonly GCodeProgram _program;
    private readonly GCodeStream _stream;
    private readonly StepPlanner _planner = new();
    private readonly List<StepCommand> _buffer = new(3);
    private readonly Stopwatch _elapsed = new();

    private StepPosition _gen;           // posición NOMINAL generada (sin compensación de altura)
    private double _feed = 170.0;        // F modal, como Wegstr
    private string _lastCommand = "";
    private bool _programSpindle;        // lo que el G-code quiere del husillo (M3/M5)
    private bool _toolChangeHandled;     // el último M6 ya pausó/cambió: un M0 inmediato no vuelve a pausar

    // compensación de altura: extras de Z por comando en el buffer y total ya confirmado,
    // para poder convertir entre posición nominal y posición de máquina (contadores)
    private LevelingCompensator? _lev;
    private readonly List<int> _bufferExtras = new(3);
    private long _ackedExtraZ;

    // profundidad extra (ajuste del usuario, puede cambiar a medio trabajo): pasos ya decididos
    // y la parte de cada extra del buffer que es de este ajuste (va incluida en _bufferExtras)
    private long _trimApplied;
    private readonly List<int> _bufferTrim = new(3);

    private volatile bool _pauseRequested;
    private volatile bool _stopRequested;
    private volatile bool _discarded;
    private TaskCompletionSource? _resumeSignal;
    private Task? _task;
    private bool _holdsActivity;

    public JobRunner(MachineController m, GCodeProgram program)
    {
        _m = m;
        _program = program;
        _stream = new GCodeStream(program);
    }

    public GCodeProgram Program => _program;
    public bool IsStarted => _task != null;
    public bool IsRunning => _task is { IsCompleted: false };
    public bool IsFinished { get; private set; }

    public int CurrentSourceLine { get; private set; }
    public string CurrentLineText { get; private set; } = "";
    public double ProgressPercent =>
        _stream.ParsedCount == 0 ? 0 : Math.Min(100.0, 100.0 * _stream.ParsedPosition / _stream.ParsedCount);
    public TimeSpan Elapsed => _elapsed.Elapsed;
    public string? WaitMessage { get; private set; }

    internal void Start()
    {
        // el que llama ya adquirió la actividad del controlador
        _holdsActivity = true;
        _gen = _m.Position;
        _lev = _m.CreateCompensatorForJob();
        _task = Task.Run(() => RunAsync(_m.EstopToken));
    }

    public void RequestPause()
    {
        if (IsRunning) _pauseRequested = true;
    }

    public void RequestStop()
    {
        if (!IsStarted || IsFinished) return;
        if (_m.Status is MachineStatus.Pausado or MachineStatus.EsperandoHerramienta)
        {
            // ya está quieto: solo escalar a detenido y apagar el husillo
            _stopRequested = true;
            _m.SetSpindleFlag(false);
            _ = _m.SetSpindleAsync(false);
            _m.SetStatus(MachineStatus.Detenido);
            return;
        }
        _stopRequested = true;
    }

    public void Resume() => _resumeSignal?.TrySetResult();

    internal void Discard()
    {
        _discarded = true;
        _resumeSignal?.TrySetCanceled();
    }

    private bool SpindleFlag() => _m.SpindleOn;

    private async Task RunAsync(CancellationToken estop)
    {
        _m.SetStatus(MachineStatus.Ejecutando);
        _elapsed.Start();
        try
        {
            if (_lev != null)
                _m.RaiseLog($"Calibración de altura aplicada al trabajo ({_lev.PointCount} puntos).");
            if (_m.ExtraDepthMm != 0)
                _m.RaiseLog($"Ajuste de profundidad aplicado al trabajo: {ExtraDepth.Describe(_m.ExtraDepthMm)}.");
            if (_m.Settings.AutoSpindle)
            {
                _m.SetSpindleFlag(true);
                _programSpindle = true;
                await SendSpindlePacketAsync(estop).ConfigureAwait(false);
            }

            while (true)
            {
                estop.ThrowIfCancellationRequested();
                if (_discarded) throw new OperationCanceledException();
                if (_pauseRequested || _stopRequested)
                    await PausePointAsync(estop).ConfigureAwait(false);

                var line = _stream.Next();
                if (line == null)
                    break;

                CurrentSourceLine = line.SourceIndex + 1;
                if (line.Raw.Length > 0) CurrentLineText = line.Raw;
                _m.RaiseChanged();

                bool keepGoing = await ExecuteLineAsync(line, estop).ConfigureAwait(false);
                if (!keepGoing)
                    break;
            }

            await FlushAsync(estop).ConfigureAwait(false);
            _elapsed.Stop();
            _m.SetSpindleFlag(false);
            await SendSpindlePacketAsync(estop).ConfigureAwait(false);
            IsFinished = true;
            _m.SetStatus(MachineStatus.Terminado);
            _m.RaiseLog("Trabajo terminado.");
        }
        catch (OperationCanceledException)
        {
            _elapsed.Stop();
            if (!_discarded)
                _m.SetStatus(MachineStatus.Detenido);
        }
        catch (Exception ex)
        {
            _elapsed.Stop();
            _m.SetStatus(MachineStatus.Detenido);
            _m.RaiseWarning("Error en el trabajo: " + ex.Message);
        }
        finally
        {
            if (_holdsActivity)
            {
                _holdsActivity = false;
                _m.ReleaseActivity();
            }
        }
    }

    /// <summary>Devuelve false cuando el programa termina (M2/M30).</summary>
    private async Task<bool> ExecuteLineAsync(GCodeLine line, CancellationToken estop)
    {
        if (line.F is double f)
            _feed = Math.Min(f, SpeedModel.MaxFeedMmMin);

        switch (line.Command)
        {
            case "G00":
            case "G01":
            {
                var target = TargetOf(line);
                Func<double> advance;
                if (line.Command == "G00")
                {
                    long dx = target.X - _gen.X, dy = target.Y - _gen.Y, dz = target.Z - _gen.Z;
                    double dist = Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);
                    advance = () => SpeedModel.RapidAdvance(dist, dx, dy, dz, _m.SpeedPercent);
                }
                else
                {
                    advance = () => SpeedModel.CuttingAdvance(_feed, _m.SpeedPercent);
                }
                await MoveToAsync(target, advance, estop).ConfigureAwait(false);
                break;
            }
            case "G02":
            case "G03":
            {
                double x0 = _m.Settings.MmFromSteps(Axis.X, _gen.X);
                double y0 = _m.Settings.MmFromSteps(Axis.Y, _gen.Y);
                double z0 = _m.Settings.MmFromSteps(Axis.Z, _gen.Z);
                double x1 = line.X ?? x0, y1 = line.Y ?? y0, z1 = line.Z ?? z0;
                var points = ArcTessellator
                    .Tessellate(x0, y0, x1, y1, line.I!.Value, line.J!.Value, line.Command == "G02")
                    .ToList();
                Func<double> advance = () => SpeedModel.CuttingAdvance(_feed, _m.SpeedPercent);
                for (int k = 0; k < points.Count; k++)
                {
                    double zk = z0 + (z1 - z0) * (k + 1) / points.Count;
                    var target = new StepPosition(
                        _m.Settings.StepsFromMm(Axis.X, points[k].X),
                        _m.Settings.StepsFromMm(Axis.Y, points[k].Y),
                        _m.Settings.StepsFromMm(Axis.Z, zk));
                    await MoveToAsync(target, advance, estop).ConfigureAwait(false);
                }
                break;
            }
            case "G04":
            {
                // Wegstr ignora G4 (confirmado en hardware); nosotros sí esperamos: sirve para
                // que el husillo tome velocidad antes del primer corte.
                await FlushAsync(estop).ConfigureAwait(false);
                double seconds = line.P ?? 0;
                if (seconds > 0)
                {
                    _m.RaiseLog($"Pausa G4 de {seconds:F1} s.");
                    await Task.Delay(TimeSpan.FromSeconds(seconds), estop).ConfigureAwait(false);
                }
                break;
            }
            case "M03":
            case "M04":
                await FlushAsync(estop).ConfigureAwait(false);
                _m.SetSpindleFlag(true);
                _programSpindle = true;
                await SendSpindlePacketAsync(estop).ConfigureAwait(false);
                break;
            case "M05":
                await FlushAsync(estop).ConfigureAwait(false);
                _m.SetSpindleFlag(false);
                _programSpindle = false;
                await SendSpindlePacketAsync(estop).ConfigureAwait(false);
                break;
            case "M00":
            {
                if (_lastCommand == "M06" && _toolChangeHandled)
                {
                    // "M6 / M0" de otros CAM: el M6 ya hizo el cambio (con su pausa); no pausar dos veces
                    _m.RaiseLog("M0 tras el M6: el cambio de herramienta ya se hizo; se continúa.");
                    break;
                }
                await FlushAsync(estop).ConfigureAwait(false);
                bool toolChange = _lastCommand == "M06";
                string msg = toolChange
                    ? ToolPrefix(line) + "Cambia la herramienta y presiona INICIO para continuar."
                    : "Paro del programa (M0). Presiona INICIO para continuar.";
                await PausePointAsync(estop, toolMessage: msg, toolChange: toolChange).ConfigureAwait(false);
                break;
            }
            case "M06":
                _toolChangeHandled = false;
                if (_m.Settings.AutoToolChange)
                {
                    await AutoToolChangeAsync(line, estop).ConfigureAwait(false);
                    _toolChangeHandled = true;
                }
                else if (_stream.Peek()?.Command != "M00")
                {
                    // M6 sin M0 detrás (como el archivo único del generador de PCB): pausa igual que
                    // un M0 de cambio de herramienta; Z0 se fija a mano. Con M0 detrás, avisa el M0.
                    await FlushAsync(estop).ConfigureAwait(false);
                    await PausePointAsync(estop,
                        toolMessage: ToolPrefix(line) + "Cambia la herramienta, fija Z0 a mano y presiona INICIO para continuar.",
                        toolChange: true).ConfigureAwait(false);
                    _toolChangeHandled = true;
                }
                break;
            case "M47":
                await FlushAsync(estop).ConfigureAwait(false);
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

    private StepPosition TargetOf(GCodeLine line) => new(
        line.X is double x ? _m.Settings.StepsFromMm(Axis.X, x) : _gen.X,
        line.Y is double y ? _m.Settings.StepsFromMm(Axis.Y, y) : _gen.Y,
        line.Z is double z ? _m.Settings.StepsFromMm(Axis.Z, z) : _gen.Z);

    /// <summary>
    /// Mueve hasta el objetivo con pausa entre paquetes; si la máquina no responde o se
    /// interrumpe (botón/sobrecarga), queda en pausa/detenido y al reanudar replanifica
    /// desde la posición real. Aplica la compensación de altura a todos los movimientos,
    /// como Wegstr (confirmado en hardware el 2026-10-21): ±1 paso por comando en
    /// movimientos XY (G00 o G01), completa en movimientos puros de Z (plunge).
    /// </summary>
    private async Task MoveToAsync(StepPosition target, Func<double> advance, CancellationToken estop)
    {
        while (true)
        {
            try
            {
                bool plunge = target.X == _gen.X && target.Y == _gen.Y;
                foreach (var cmd in _planner.Linear(_gen, target, advance, SpindleFlag))
                {
                    if (_pauseRequested || _stopRequested)
                    {
                        await PausePointAsync(estop).ConfigureAwait(false);
                        // tras regresar a la posición pausada se sigue con el mismo tramo
                    }
                    _gen = new StepPosition(_gen.X + cmd.Dx, _gen.Y + cmd.Dy, _gen.Z + cmd.Dz);
                    var send = cmd;
                    int extra = 0;
                    if (_lev != null)
                    {
                        extra = _lev.Extra(_gen.X, _gen.Y, cmd.Dz, rampStep: !plunge);
                    }
                    int trim = TrimStep(cmd.Dz + extra);
                    extra += trim;
                    if (extra != 0)
                        send = cmd with { Dz = cmd.Dz + extra };
                    await AddCommandAsync(send, extra, trim, estop).ConfigureAwait(false);
                }
                return;
            }
            catch (MachineTimeoutException)
            {
                DropBuffer();
                _m.RaiseWarning("La máquina no envió la señal; el trabajo queda en pausa. Revisa la conexión y reanuda.");
                _gen = NominalFromMachine(_m.Position);
                await PausePointAsync(estop, flush: false).ConfigureAwait(false);
            }
            catch (JobInterruptedException ex)
            {
                DropBuffer();
                _m.RaiseWarning(ex.Message);
                _gen = NominalFromMachine(_m.Position);
                _stopRequested = true;
                await PausePointAsync(estop, flush: false).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Pasos de Z que le tocan a este comando para alcanzar la profundidad extra pedida
    /// (<see cref="MachineController.ExtraDepthMm"/>): lo que falta, sin pasar de |Dz| ≤ 14 por
    /// comando; el resto sale en los comandos siguientes. Negativo = más abajo.
    /// </summary>
    private int TrimStep(int dz)
    {
        long want = -_m.ExtraDepthSteps - _trimApplied;
        if (want == 0) return 0;
        int give = (int)Math.Clamp(want, Math.Min(0L, -14L - dz), Math.Max(0L, 14L - dz));
        _trimApplied += give;
        return give;
    }

    /// <summary>Posición nominal (del programa) que corresponde a una posición de máquina.</summary>
    private StepPosition NominalFromMachine(StepPosition machine) =>
        machine with { Z = machine.Z - _ackedExtraZ };

    /// <summary>Descarta los comandos no confirmados y regresa sus extras de Z a pendientes.</summary>
    private void DropBuffer()
    {
        long sum = 0, trim = 0;
        foreach (int e in _bufferExtras) sum += e;
        foreach (int t in _bufferTrim) trim += t;
        _trimApplied -= trim;
        _lev?.ReturnUnsent(sum - trim);
        _buffer.Clear();
        _bufferExtras.Clear();
        _bufferTrim.Clear();
    }

    private async Task AddCommandAsync(StepCommand cmd, int extraZ, int trim, CancellationToken estop)
    {
        _buffer.Add(cmd);
        _bufferExtras.Add(extraZ);
        _bufferTrim.Add(trim);
        if (_buffer.Count == 3)
            await SendBufferAsync(estop).ConfigureAwait(false);
    }

    private async Task FlushAsync(CancellationToken estop)
    {
        if (_buffer.Count == 0) return;
        while (_buffer.Count < 3)
        {
            _buffer.Add(new StepCommand(0, 0, 0, SpindleFlag()));
            _bufferExtras.Add(0);
            _bufferTrim.Add(0);
        }
        await SendBufferAsync(estop).ConfigureAwait(false);
    }

    private async Task SendBufferAsync(CancellationToken estop)
    {
        var reply = await _m.SendMoveInternalAsync(PacketEncoder.MoveHeader, _buffer, estop).ConfigureAwait(false);
        _buffer.Clear();
        if (reply.Kind is MachineNotification.Ack or MachineNotification.ProbeTouch)
        {
            foreach (int e in _bufferExtras) _ackedExtraZ += e;
            _bufferExtras.Clear();
            _bufferTrim.Clear();
        }
        else
        {
            // la máquina no ejecutó el paquete: los extras vuelven a pendientes
            DropBuffer();
        }
        if (reply.Kind == MachineNotification.Released)
            throw new JobInterruptedException("Máquina liberada con el botón físico; trabajo detenido.");
        if (reply.Kind == MachineNotification.SpindleOverload)
            throw new JobInterruptedException("Husillo sobrecargado; trabajo detenido.");
    }

    private async Task SendSpindlePacketAsync(CancellationToken estop)
    {
        var cmd = new StepCommand(0, 0, 0, _m.SpindleOn);
        var reply = await _m.SendMoveInternalAsync(PacketEncoder.MoveHeader, new[] { cmd, cmd, cmd }, estop).ConfigureAwait(false);
        if (reply.Kind == MachineNotification.Released)
            throw new JobInterruptedException("Máquina liberada con el botón físico.");
        if (reply.Kind == MachineNotification.SpindleOverload)
            throw new JobInterruptedException("Husillo sobrecargado.");
    }

    /// <summary>
    /// Punto de pausa: vacía el buffer, apaga el husillo si es paro o cambio de herramienta
    /// manual, suelta la actividad para permitir jog/GO ZERO, espera Reanudar y, si la máquina se
    /// movió, regresa a la posición (contadores de la PC: si en la pausa se fijó un Z0 nuevo, la
    /// Z de regreso es la misma altura pero sobre ese Z0 nuevo).
    /// </summary>
    private async Task PausePointAsync(CancellationToken estop, bool flush = true, string? toolMessage = null,
                                       bool toolChange = false)
    {
        if (flush)
            await FlushAsync(estop).ConfigureAwait(false);

        bool asStop = _stopRequested;
        _pauseRequested = false;
        _stopRequested = false;
        var pausedAt = _m.Position;
        _elapsed.Stop();
        WaitMessage = toolMessage;

        if (toolChange && !asStop && _m.SpindleOn)
        {
            // para cambiar la herramienta el husillo tiene que estar parado; _programSpindle se
            // conserva para encenderlo de nuevo al reanudar
            _m.SetSpindleFlag(false);
            try { await SendSpindlePacketAsync(estop).ConfigureAwait(false); }
            catch (MachineTimeoutException) { }
            catch (JobInterruptedException) { }
        }

        if (asStop)
        {
            _m.SetSpindleFlag(false);
            try { await SendSpindlePacketAsync(estop).ConfigureAwait(false); }
            catch (MachineTimeoutException) { }
            catch (JobInterruptedException) { }
            _m.SetStatus(MachineStatus.Detenido);
        }
        else
        {
            _m.SetStatus(toolMessage != null ? MachineStatus.EsperandoHerramienta : MachineStatus.Pausado);
        }
        if (toolMessage != null)
            _m.RaiseWarning(toolMessage);
        _m.RaiseChanged();

        _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // permitir jog y GO ZERO durante la pausa
        _holdsActivity = false;
        _m.ReleaseActivity();
        try
        {
            await _resumeSignal.Task.WaitAsync(estop).ConfigureAwait(false);
        }
        finally
        {
            _resumeSignal = null;
            WaitMessage = null;
        }
        await _m.AcquireActivityAsync(estop).ConfigureAwait(false);
        _holdsActivity = true;

        if (_discarded) throw new OperationCanceledException();

        // si la máquina se movió durante la pausa, regresar: si quedó más abajo que donde se
        // pausó, primero sube Z y luego XY (no arrastrar la herramienta sobre la placa, p. ej.
        // tras fijar Z0 a mano en un cambio de herramienta); si quedó igual o más arriba, XY
        // primero y luego Z
        if (_m.Position != pausedAt)
        {
            _m.SetStatus(MachineStatus.Regresando);
            var first = _m.Position.Z < pausedAt.Z
                ? _m.Position with { Z = pausedAt.Z }
                : pausedAt with { Z = _m.Position.Z };
            var r1 = await _m.PlannedMoveAsync(first, PacketEncoder.MoveHeader, estop).ConfigureAwait(false);
            if (r1 == null)
                await _m.PlannedMoveAsync(pausedAt, PacketEncoder.MoveHeader, estop).ConfigureAwait(false);
            _gen = NominalFromMachine(_m.Position);
            _planner.Reset();
        }

        if (_programSpindle && !_m.SpindleOn)
        {
            _m.SetSpindleFlag(true);
            await SendSpindlePacketAsync(estop).ConfigureAwait(false);
            if (toolChange)
                await SpindleDelayAsync(estop).ConfigureAwait(false);
        }

        _m.SetStatus(MachineStatus.Ejecutando);
        _elapsed.Start();
    }

    // ---- cambio de herramienta automático (M6 con AutoToolChange) ----

    /// <summary>"CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos. " si el G-code trae ese comentario.</summary>
    private string ToolPrefix(GCodeLine line) =>
        ToolChangeText.Describe(_program, line.SourceIndex) is string t ? t + ". " : "";

    /// <summary>Espera de husillo (parar o tomar velocidad): <see cref="Config.MachineSettings.GrblSpindleSpinUpS"/>.</summary>
    private Task SpindleDelayAsync(CancellationToken estop)
    {
        double s = Math.Clamp(_m.Settings.GrblSpindleSpinUpS, 0, 30);
        return s > 0 ? Task.Delay(TimeSpan.FromSeconds(s), estop) : Task.CompletedTask;
    }

    private bool StopFlag() => _stopRequested;

    /// <summary>
    /// M6 con cambio automático: (1) vacía el buffer, apaga el husillo y espera a que pare;
    /// (2) sube SOLO Z a la altura de cambio sobre el Z0 vigente (si ya está más arriba no baja);
    /// (3) queda en EsperandoHerramienta con la actividad suelta (se puede mover a mano);
    /// (4) con INICIO, y el husillo apagado: si Z quedó por debajo de la altura de cambio sube
    /// primero, va a X0 Y0 a esa altura, baja con la sonda (0x3F) como máximo la altura actual +
    /// <see cref="Config.MachineSettings.ToolChangeProbeExtraMm"/>, y al toque fija Z0 en el contacto
    /// (como la referencia de la calibración), sube a la Z segura, enciende el husillo, espera
    /// que tome velocidad y sigue con la línea siguiente desde ahí (no regresa a donde se pausó:
    /// la referencia de Z cambió). (5) Sin contacto, botón físico, sobrecarga, PARADA o falta de
    /// señal: no sigue el programa; vuelve a esperar para reintentar con INICIO.
    /// </summary>
    private async Task AutoToolChangeAsync(GCodeLine line, CancellationToken estop)
    {
        var s = _m.Settings;
        string what = ToolChangeText.Describe(_program, line.SourceIndex) ?? "Cambio de herramienta (M6)";
        string message = what + ". Cambia la herramienta, conecta la pinza de la sonda y pulsa INICIO: " +
                         "la máquina irá a X0 Y0 y tocará el cobre para fijar Z0.";
        long changeZ = s.StepsFromMm(Axis.Z, Math.Max(0, s.ToolChangeZMm));
        bool asStop = false;

        await FlushAsync(estop).ConfigureAwait(false);
        _m.RaiseLog($"{what}: se apaga el husillo y Z sube a {s.ToolChangeZMm:0.###} mm.");
        try
        {
            // 1) husillo apagado y parado
            _programSpindle = false;
            _m.SetSpindleFlag(false);
            await SendSpindlePacketAsync(estop).ConfigureAwait(false);
            await SpindleDelayAsync(estop).ConfigureAwait(false);
            // 2) solo Z, a la altura de cambio (nunca bajar)
            if (_m.Position.Z < changeZ)
                await _m.CalibrationMoveAsync(_m.Position with { Z = changeZ }, estop, StopFlag).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JobInterruptedException or ProbeAbortException or MachineTimeoutException)
        {
            asStop = ex is not MachineTimeoutException;
            message = ToolChangeFailure(ex) + " " + message;
        }

        while (true)
        {
            // 3) esperar el cambio
            await WaitForToolAsync(message, asStop, estop).ConfigureAwait(false);
            try
            {
                // 4) X0 Y0, toque y Z0
                await ProbeNewToolAsync(changeZ, estop).ConfigureAwait(false);
                break;
            }
            catch (ToolProbeMissException)
            {
                asStop = false;
                message = "La sonda no tocó el cobre en X0 Y0: revisa la pinza y pulsa INICIO para reintentar " +
                          "(PARADA o PARO DE EMERGENCIA para no seguir).";
                try
                {
                    // sin contacto la herramienta está libre: se sube de nuevo a la altura de cambio
                    if (_m.Position.Z < changeZ)
                        await _m.CalibrationMoveAsync(_m.Position with { Z = changeZ }, estop, StopFlag).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is JobInterruptedException or ProbeAbortException or MachineTimeoutException)
                {
                    asStop = ex is not MachineTimeoutException;
                    message = ToolChangeFailure(ex) + " " + message;
                }
            }
            catch (Exception ex) when (ex is JobInterruptedException or ProbeAbortException or MachineTimeoutException)
            {
                asStop = ex is not MachineTimeoutException;
                message = ToolChangeFailure(ex) + " El programa no sigue. " + what +
                          ": pulsa INICIO para repetir el toque en X0 Y0.";
            }
        }

        _m.SetStatus(MachineStatus.Ejecutando);
        _elapsed.Start();
    }

    private static string ToolChangeFailure(Exception ex) => ex switch
    {
        MachineTimeoutException => "La máquina no envió la señal durante el cambio de herramienta.",
        _ => ex.Message,
    };

    /// <summary>Sin contacto de la sonda dentro de la bajada máxima.</summary>
    private sealed class ToolProbeMissException : Exception { }

    /// <summary>
    /// Espera a que el usuario cambie la herramienta: husillo apagado, estado EsperandoHerramienta
    /// (o Detenido si fue por PARADA/botón/sobrecarga), aviso visible y actividad suelta para
    /// mover a mano. INICIO la termina (también tras PARADA); paro de emergencia la cancela.
    /// </summary>
    private async Task WaitForToolAsync(string message, bool asStop, CancellationToken estop)
    {
        _pauseRequested = false;
        _stopRequested = false;
        _elapsed.Stop();
        if (_m.SpindleOn)
        {
            _m.SetSpindleFlag(false);
            try { await SendSpindlePacketAsync(estop).ConfigureAwait(false); }
            catch (MachineTimeoutException) { }
            catch (JobInterruptedException) { }
        }
        WaitMessage = message;
        _m.SetStatus(asStop ? MachineStatus.Detenido : MachineStatus.EsperandoHerramienta);
        _m.RaiseWarning(message);
        _m.RaiseChanged();

        _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _holdsActivity = false;
        _m.ReleaseActivity();
        try
        {
            await _resumeSignal.Task.WaitAsync(estop).ConfigureAwait(false);
        }
        finally
        {
            _resumeSignal = null;
            WaitMessage = null;
        }
        await _m.AcquireActivityAsync(estop).ConfigureAwait(false);
        _holdsActivity = true;
        if (_discarded) throw new OperationCanceledException();
        // INICIO después de PARADA = seguir con el cambio
        _pauseRequested = false;
        _stopRequested = false;
    }

    /// <summary>Paso 4 del cambio automático. Lanza <see cref="ToolProbeMissException"/> si no tocó.</summary>
    private async Task ProbeNewToolAsync(long changeZ, CancellationToken estop)
    {
        var s = _m.Settings;
        _m.SetStatus(MachineStatus.Regresando);
        _m.SetSpindleFlag(false);

        // si durante la espera se bajó Z, primero subir (solo Z) a la altura de cambio
        if (_m.Position.Z < changeZ)
            await _m.CalibrationMoveAsync(_m.Position with { Z = changeZ }, estop, StopFlag).ConfigureAwait(false);
        // a X0 Y0 sin bajar
        await _m.CalibrationMoveAsync(_m.Position with { X = 0, Y = 0 }, estop, StopFlag).ConfigureAwait(false);

        // bajar con la sonda: como máximo hasta ToolChangeProbeExtraMm por debajo del Z0 anterior
        long extra = s.StepsFromMm(Axis.Z, Math.Max(0, s.ToolChangeProbeExtraMm));
        long bottom = -extra;
        _m.RaiseLog($"Buscando el cobre en X0 Y0 con la sonda (baja hasta {s.MmFromSteps(Axis.Z, bottom):0.###} mm).");
        var reply = await _m.PlannedMoveAsync(_m.Position with { Z = bottom }, PacketEncoder.ProbeHeader, estop, StopFlag)
            .ConfigureAwait(false);
        if (reply == null)
            throw new ToolProbeMissException();
        if (reply.Value.Kind != MachineNotification.ProbeTouch)
        {
            _m.SetSpindleFlag(false);
            throw new JobInterruptedException(reply.Value.Kind == MachineNotification.Released
                ? "Máquina liberada con el botón físico durante el cambio de herramienta."
                : "Husillo sobrecargado durante el cambio de herramienta.");
        }

        // toque: Z0 en el contacto, igual que la referencia de la calibración
        _m.SetZZeroAtProbeContact();
        _m.RaiseLog("Herramienta nueva: Z0 fijado al tocar el cobre en X0 Y0.");

        long retract = s.StepsFromMm(Axis.Z, Math.Max(0.5, s.ToolChangeRetractMm));
        await _m.CalibrationMoveAsync(_m.Position with { Z = retract }, estop, StopFlag).ConfigureAwait(false);

        // la posición nominal vuelve a empezar aquí: misma XY, Z sobre el Z0 nuevo, y el mapa de
        // alturas (referido al toque en X0 Y0) se aplica de nuevo desde cero
        _buffer.Clear();
        _bufferExtras.Clear();
        _bufferTrim.Clear();
        _ackedExtraZ = 0;
        _trimApplied = 0; // la profundidad extra se vuelve a aplicar sobre el Z0 nuevo
        _lev = _lev?.Fresh();
        _gen = _m.Position;
        _planner.Reset();

        // husillo encendido y a velocidad antes de seguir
        _m.SetStatus(MachineStatus.Ejecutando);
        _programSpindle = true;
        _m.SetSpindleFlag(true);
        await SendSpindlePacketAsync(estop).ConfigureAwait(false);
        await SpindleDelayAsync(estop).ConfigureAwait(false);
        if (_stopRequested)
            throw new JobInterruptedException("Cambio de herramienta detenido con PARADA.");
    }
}
