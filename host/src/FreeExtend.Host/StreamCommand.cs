using System.Globalization;
using FreeExtend.Host.Capture;
using FreeExtend.Host.Display;
using FreeExtend.Host.Encode;
using FreeExtend.Host.Net;
using FreeExtend.Host.Stats;
using FreeExtend.Protocol;

namespace FreeExtend.Host;

/// <summary>
/// Comando <c>stream</c>: il programma che si lancia per usare il tablet come secondo monitor.
/// Attende il tablet; quando si connette sceglie la modalita del monitor virtuale in base alla sua risoluzione, attacca il monitor
/// al desktop, cattura, codifica in H.264 e manda i pacchetti attraverso <c>adb reverse</c>. Alla fine stacca il monitor.
/// Ctrl+C per fermare, oppure <c>--seconds N</c> per una misura di durata fissa (riassunto finale).
/// Opzioni: <c>--fps</c> (tetto di refresh, 60; il tablet offre fino a 90), <c>--kbps</c>, <c>--csv file</c>, <c>--no-adb</c>, <c>--keep-display</c>.
/// </summary>
internal static class StreamCommand
{
    private const int Port = 27183;
    private const int PingIntervalMs = 250;

    /// <summary>Monitor virtuale (cattura) + encoder, per un certo modo. Si ricostruisce a ogni connessione del tablet.</summary>
    private sealed class Pipeline : IDisposable
    {
        public DisplayMode Mode { get; }
        public DesktopDuplicationSource Source { get; }
        public MfH264Encoder Encoder { get; }

        public Pipeline(OutputInfo output, DisplayMode mode, int fps, int kbps, Action<EncodedPacket> onPacket)
        {
            Mode = mode;
            Source = new DesktopDuplicationSource(output.DeviceName);
            int encodeFps = FrameRatePlan.EncodeFps(fps, mode.RefreshHz);
            try { Encoder = new MfH264Encoder(Source.Device, new EncoderConfig(Source.Width, Source.Height, encodeFps, kbps)); }
            catch { Source.Dispose(); throw; }                // se l'encoder non parte la cattura non deve restare aperta
            Encoder.PacketReady += onPacket;
        }

        public void Dispose()
        {
            Encoder.Dispose();
            Source.Dispose();
        }
    }

    public static int Run(string[] args)
    {
        string? csvPath = null;
        int fps = 60, kbps = 40_000, seconds = 0;
        bool skipAdb = false, keepDisplay = false, noCleanup = false;
        bool emitStatus = false, stopOnStdin = false;     // for a controlling program (the GUI): see HostStatusLine / StdinStopWatcher
        int simulateGpuLossAfter = 0;                 // solo per prove: dopo N secondi finge che la GPU sia stata persa
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--fps" && i + 1 < args.Length) fps = int.Parse(args[++i]);
            else if (args[i] == "--kbps" && i + 1 < args.Length) kbps = int.Parse(args[++i]);
            else if (args[i] == "--seconds" && i + 1 < args.Length) seconds = int.Parse(args[++i]);
            else if (args[i] == "--csv" && i + 1 < args.Length) csvPath = args[++i];
            else if (args[i] == "--no-adb") skipAdb = true;
            else if (args[i] == "--keep-display") keepDisplay = true;
            else if (args[i] == "--no-cleanup") noCleanup = true;
            else if (args[i] == "--status") emitStatus = true;
            else if (args[i] == "--stop-on-stdin") stopOnStdin = true;
            else if (args[i] == "--simulate-gpu-loss-after" && i + 1 < args.Length) simulateGpuLossAfter = int.Parse(args[++i]);
        }

        void Status(HostStatus s) { if (emitStatus) Console.WriteLine(HostStatusLine.Format(s)); }

        if (VirtualOutputFinder.Find() == null)
        {
            Console.Error.WriteLine("Virtual Display Driver not installed (see tools\\virtual-display\\README.md).");
            return 2;
        }
        var supported = DriverModes.ReadInstalled();
        string virtualName = VirtualOutputFinder.Find()!;
        string? exePath = Environment.ProcessPath;
        string? virtualGpu = DriverModes.ReadInstalledGpu();
        bool preferenceSet = exePath != null && new GpuPreference().IsHighPerformance(exePath);
        if (preferenceSet && !GpuPreference.IsNeededFor(virtualGpu))
        {
            Console.Error.WriteLine($"ERROR: 'High performance' is set for this program but the virtual monitor is on '{virtualGpu}': " +
                $"no frames would be captured. Run \"{exePath}\" setup-gpu and start again.");
            return 4;
        }
        if (!preferenceSet && virtualGpu != null && GpuPreference.IsNeededFor(virtualGpu))
            Console.Error.WriteLine($"Warning: the graphics preference 'High performance' is not set for this executable ({exePath}). " +
                $"On a laptop with two graphics cards the NVIDIA encoder may not start: if the pipeline does not start, run \"{exePath}\" setup-gpu.");
        if (PendingRestart.Check())
            Console.Error.WriteLine("Warning: Windows is waiting for a restart. If the tablet stays black, restart the PC.");
        // Un monitor rimasto attaccato da una chiusura anomala non deve restare su un desktop dove nessuno lo vede.
        if (!keepDisplay && !noCleanup)
        {
            try { DisplayController.Detach(virtualName); }
            catch (Exception ex) { Console.Error.WriteLine($"Initial monitor cleanup failed: {ex.Message}"); }
        }
        // Stacca il monitor anche se la finestra della console viene chiusa, al logoff o allo spegnimento.
        if (!keepDisplay)
            ConsoleExitGuard.Register(() => { var n = VirtualOutputFinder.Find(); if (n != null) DisplayController.Detach(n); });
        if (supported.Count == 0)
        {
            Console.Error.WriteLine($"No display modes found in {DriverModes.InstalledSettingsPath}.");
            return 2;
        }

        if (!skipAdb)
        {
            var state = AdbTunnel.Current();
            if (state != DeviceState.Ready)
            {
                Console.Error.WriteLine(state == DeviceState.Unauthorized
                    ? "The tablet has not authorized this PC: accept 'Allow USB debugging' on the tablet."
                    : "No tablet connected (USB cable, USB debugging on).");
                return 3;
            }
            AdbTunnel.EnsureReverse(Port);
        }

        var stats = new LatencyStats();
        var display = new VirtualDisplayDriver();
        var gate = new object();
        Pipeline? pipeline = null;
        DisplayMode? pendingMode = null;
        long bytesOut = 0;
        DisplayMode? chosenMode = null;

        StreamServer? serverRef = null;
        void OnPacket(EncodedPacket p)
        {
            stats.OnFrameSent();
            stats.OnEncode((CaptureClock.NowUs() - p.CaptureUs) / 1000.0);          // cattura -> pacchetto pronto
            Interlocked.Add(ref bytesOut, p.Data.Length);
            serverRef?.Publish(p);
        }

        // Chiamato dal server all'handshake: sceglie la modalita per questo tablet e restituisce la Config. Se nessun modo del
        // driver va bene lancia: il server chiude quel client e resta in ascolto (ClientError).
        byte[] OnHello((ushort W, ushort H, ushort Hz) hello)
        {
            var requested = new DisplayMode(hello.W, hello.H, FrameRatePlan.DisplayHz(fps, hello.Hz));
            var mode = ModeSelector.Choose(requested, supported, FrameRatePlan.MaxPixels(requested.RefreshHz, virtualGpu));
            lock (gate) pendingMode = mode;
            chosenMode = mode;                                  // what the controlling program should show (not what the tablet asked for)
            byte[] paramSets;
            lock (gate) paramSets = pipeline?.Encoder.ParameterSets ?? Array.Empty<byte>();
            Console.WriteLine($"Tablet asks for {hello.W}x{hello.H}@{hello.Hz}: chosen mode {mode.Width}x{mode.Height}@{mode.RefreshHz}");
            return ConfigPayload.Encode((ushort)mode.Width, (ushort)mode.Height, (ushort)mode.RefreshHz, paramSets);
        }

        var server = new StreamServer(Port, OnHello);
        serverRef = server;
        server.ClientConnected += c =>
        {
            Console.WriteLine($"Tablet connected: {c.W}x{c.H}@{c.Hz} Hz");
            var m = chosenMode;
            Status(m is { } cm ? new HostStatus(HostStatusKind.Connected, cm.Width, cm.Height, cm.RefreshHz)
                               : new HostStatus(HostStatusKind.Connected, c.W, c.H, c.Hz));
        };
        server.ClientError += e => Console.Error.WriteLine($"Client rejected: {e.Message}");
        server.RenderedAck += ts => stats.OnRendered(ts, CaptureClock.NowUs());
        server.PongReceived += (sent, recv) => stats.OnPong(sent, recv);
        server.Start();
        Console.WriteLine($"Waiting for the tablet (port {Port}). Open the FreeExtend app on the tablet. Press Ctrl+C to stop.");
        Status(new HostStatus(HostStatusKind.Waiting));

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        if (stopOnStdin) StdinStopWatcher.Start(Console.In, cts.Cancel);
        var serverTask = server.RunAsync(cts.Token);

        // Se il cavo viene staccato e riattaccato adb perde la regola reverse: la si ricrea, cosi il tablet si riconnette da solo.
        Thread? adbWatchdog = null;
        if (!skipAdb)
        {
            adbWatchdog = new Thread(() =>
            {
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        if (AdbTunnel.Current() == DeviceState.Ready && AdbTunnel.EnsureReverseIfMissing(Port))
                            Console.WriteLine("adb reverse recreated (cable plugged in again?).");
                    }
                    catch (Exception) { /* adb non risponde ora: si riprova */ }
                    cts.Token.WaitHandle.WaitOne(3000);
                }
            }) { IsBackground = true, Name = "adb-watchdog" };
            adbWatchdog.Start();
        }

        StreamWriter? csv = csvPath != null ? new StreamWriter(csvPath) : null;
        csv?.WriteLine("t_s,fps,rtt_ms,pipeline_p50_ms,pipeline_p95_ms,encode_ms_avg,dropped,mbit_s,queue");

        var sched = new FrameScheduler();
        bool wasConnected = false;
        CapturedFrame? lastFrame = null;
        long startTick = Environment.TickCount64, lastReport = startTick, lastPing = startTick;
        long disconnectedSince = startTick;                       // dall'ultima volta che c'era un tablet (o dall'avvio)
        long prevBytes = 0;
        bool waitingForEncoder = false;
        int exitCode = 0, pipelineFailures = 0;
        const int MaxPipelineFailures = 3;
        bool gpuLossSimulated = false;
        const long DetachGraceMs = 15_000;                        // senza tablet da tanto tempo il monitor non deve restare nel desktop

        // Butta la pipeline: al giro dopo si ricostruisce da capo (nuovo device D3D11, nuovo encoder) con lo stesso modo.
        void DropPipeline(string reason)
        {
            Console.WriteLine($"Pipeline dropped: {reason}");
            var old = pipeline;
            pipeline = null;
            lastFrame = null;
            waitingForEncoder = false;
            sched.Reset();
            try { old?.Dispose(); } catch (Exception ex) { Console.Error.WriteLine($"  closing the pipeline: {ex.Message}"); }
        }

        try
        {
            while (!cts.IsCancellationRequested)
            {
                if (seconds > 0 && Environment.TickCount64 - startTick >= seconds * 1000L) break;

                // Nuovo tablet (o nuovo modo, o pipeline persa): attacca il monitor con il modo giusto e ricostruisce cattura+encoder.
                DisplayMode? toApply;
                lock (gate) { toApply = pendingMode; pendingMode = null; }
                if (toApply is { } mode)
                {
                    if (pipeline == null || pipeline.Mode != mode)
                    {
                        if (pipeline != null) DropPipeline("mode change");
                        try
                        {
                            var output = display.EnsureAsync(mode, cts.Token).GetAwaiter().GetResult();
                            pipeline = new Pipeline(output, mode, fps, kbps, OnPacket);
                            Console.WriteLine($"Pipeline ready: {output.DeviceName} {pipeline.Source.Width}x{pipeline.Source.Height}, encoder {pipeline.Encoder.EncoderName}");
                            sched.Reset();                     // la texture dell'ultima cattura apparteneva alla pipeline vecchia
                        }
                        catch (EncoderUnavailableException ex)
                        {
                            // Problema di configurazione: riprovare non serve. Si spiega cosa fare e si esce.
                            Console.Error.WriteLine($"ERROR: {ex.Message}");
                            exitCode = 4;
                            break;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            if (++pipelineFailures >= MaxPipelineFailures)
                            {
                                Console.Error.WriteLine($"ERROR: the pipeline does not start after {pipelineFailures} attempts: {ex.Message.Trim()}");
                                exitCode = 1;
                                break;
                            }
                            Console.Error.WriteLine($"Pipeline did not start ({pipelineFailures}/{MaxPipelineFailures}): {ex.Message.Trim()}. Retrying in 1 s.");
                            lock (gate) pendingMode = mode;
                            cts.Token.WaitHandle.WaitOne(1000);
                            continue;
                        }
                        pipelineFailures = 0;
                    }
                    sched.RequestKeyframe();                   // un tablet nuovo parte da un keyframe dell'immagine attuale
                }

                var pl = pipeline;
                bool connected = server.IsConnected;
                long nowMs = Environment.TickCount64;
                if (connected != wasConnected)
                {
                    if (!connected)
                    {
                        Console.WriteLine("Tablet disconnected: waiting for a new connection...");
                        Status(new HostStatus(HostStatusKind.Disconnected));
                        disconnectedSince = nowMs;
                    }
                    wasConnected = connected;
                }
                if (connected) disconnectedSince = nowMs;

                if (pl == null) { Thread.Sleep(20); continue; }

                // Senza tablet da DetachGraceMs il monitor torna fuori dal desktop (come scollegare un monitor vero); il prossimo
                // collegamento lo riattacca. Cosi nulla resta su uno schermo invisibile se il cavo resta staccato.
                if (!connected && !keepDisplay && nowMs - disconnectedSince >= DetachGraceMs)
                {
                    DropPipeline($"no tablet for {DetachGraceMs / 1000} s");
                    try { display.RemoveAsync().GetAwaiter().GetResult(); Console.WriteLine("Virtual monitor detached from the desktop (it attaches again at the next connection)."); }
                    catch (Exception ex) { Console.Error.WriteLine($"Could not detach the monitor: {ex.Message}"); }
                    continue;
                }

                // GPU persa (TDR, aggiornamento driver, riattivazione dopo sospensione): il device e morto per sempre.
                if (pl.Source.DeviceLost)
                {
                    lock (gate) pendingMode = pl.Mode;
                    DropPipeline("GPU lost (device removed/reset)");
                    cts.Token.WaitHandle.WaitOne(500);
                    continue;
                }

                if (simulateGpuLossAfter > 0 && !gpuLossSimulated && Environment.TickCount64 - startTick >= simulateGpuLossAfter * 1000L)
                {
                    gpuLossSimulated = true;
                    pl.Source.SimulateDeviceLoss();                 // prova: al giro dopo la pipeline va ricostruita
                }

                if (server.TakeKeyframeRequest()) sched.RequestKeyframe();

                try
                {
                    // Si copia SEMPRE il frame consegnato da Windows (una copia GPU): solo la codifica e limitata. Un frame non copiato
                    // non viene riconsegnato, e se era l'ultimo cambiamento il tablet resterebbe sull'immagine vecchia a desktop fermo.
                    // Con un frame in attesa dell'encoder si torna subito a controllare se si e liberato.
                    if (pl.Source.TryAcquireFrame(connected && waitingForEncoder ? 1 : 20, out var frame))
                    {
                        if (waitingForEncoder) stats.OnDropped();      // il precedente aspettava l'encoder e non e mai partito
                        waitingForEncoder = false;
                        lastFrame = frame;
                        sched.OnCaptured(Environment.TickCount64);
                        long busyBefore = pl.Encoder.DroppedBusy;
                        if (connected && pl.Encoder.Encode(frame, sched.PendingKeyframe)) sched.OnEncoded();
                        else waitingForEncoder = pl.Encoder.DroppedBusy > busyBefore;
                    }
                    else if (waitingForEncoder && lastFrame is { } unsent   // solo se l'encoder era occupato: i frame di troppo restano scartati
                             && sched.ShouldSendUnsent(connected, pl.Encoder.WantsFrame())
                             && pl.Encoder.Encode(unsent, sched.PendingKeyframe))
                    {
                        sched.OnEncoded();
                        waitingForEncoder = false;
                    }
                    else if (lastFrame is { } last
                             && sched.ShouldReencodeLast(Environment.TickCount64, connected, pl.Encoder.WantsFrame())
                             && pl.Encoder.Encode(new CapturedFrame(last.Texture, CaptureClock.NowUs()), sched.PendingKeyframe))
                    {
                        sched.OnEncoded();                     // desktop fermo: l'immagine attuale (o il keyframe in sospeso) parte comunque
                    }
                }
                catch (Exception ex) when (ex is SharpGen.Runtime.SharpGenException or InvalidOperationException)
                {
                    lock (gate) pendingMode = pl.Mode;
                    DropPipeline($"GPU/encoder error: {ex.Message}");
                    cts.Token.WaitHandle.WaitOne(500);
                    continue;
                }

                long now = Environment.TickCount64;
                if (now - lastPing >= PingIntervalMs)
                {
                    server.Send(new Message(MessageType.Ping, 0, CaptureClock.NowUs(), ReadOnlyMemory<byte>.Empty));
                    lastPing = now;
                }
                if (now - lastReport >= 1000)
                {
                    long by = Interlocked.Read(ref bytesOut);
                    var s = stats.Snapshot();
                    double mbit = (by - prevBytes) * 8 / 1e6;
                    prevBytes = by; lastReport = now;
                    Console.WriteLine($"  {s.Fps,5:F1} fps  RTT {s.RttMs,5:F1} ms  pipeline p50 {s.PipelineP50Ms,5:F1} / p95 {s.PipelineP95Ms,5:F1} ms  encode {s.EncodeMsAvg,5:F1} ms  {mbit,5:F1} Mbit/s  dropped {s.DroppedFrames}  queue {server.QueuedVideoPackets}");
                    Status(new HostStatus(HostStatusKind.Fps, Fps: s.Fps));
                    csv?.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"{(now - startTick) / 1000.0:F1},{s.Fps:F1},{s.RttMs:F2},{s.PipelineP50Ms:F2},{s.PipelineP95Ms:F2},{s.EncodeMsAvg:F2},{s.DroppedFrames},{mbit:F2},{server.QueuedVideoPackets}"));
                }
            }
        }
        catch (OperationCanceledException) { /* Ctrl+C durante l'attesa del monitor */ }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            exitCode = 1;
        }
        finally
        {
            var sum = stats.Summary();
            if (sum.Samples > 0)
                Console.WriteLine($"SUMMARY ({sum.Samples} frames drawn): pipeline p50 {sum.PipelineP50Ms:F1} ms, p95 {sum.PipelineP95Ms:F1} ms, max {sum.PipelineMaxMs:F1} ms | median RTT {sum.RttMedianMs:F2} ms | mean encode (capture->packet) {sum.EncodeMsAvg:F1} ms | dropped frames {sum.DroppedFrames}");
            csv?.Dispose();
            pipeline?.Dispose();
            server.DisposeAsync().AsTask().Wait(2000);
            try { serverTask.Wait(2000); } catch { /* arresto */ }
            if (!keepDisplay)
            {
                try { display.RemoveAsync().GetAwaiter().GetResult(); Console.WriteLine("Virtual monitor detached from the desktop."); }
                catch (Exception ex) { Console.Error.WriteLine($"Could not detach the monitor: {ex.Message}"); }
            }
        }
        return exitCode;
    }
}
