using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Services;
using AiLocalShare.App.Themes;
using AiLocalShare.App.ViewModels;
using AiLocalShare.Core;
using WpfApp = System.Windows.Application;

namespace AiLocalShare.App;

public partial class App : WpfApp
{
    private static readonly string InstanceScopeHash = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}"))).Substring(0, 16);

    private static readonly string MutexName = $"Local\\AiLocalShare_SingleInstance_{InstanceScopeHash}";
    private static readonly string PipeName = $"AiLocalShare_ActivatePipe_{InstanceScopeHash}";

    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _pipeCts;
    private LanMessengerEngine? _engine;
    private TrayAndToastService? _tray;
    private MainViewModel? _mainVm;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => string.Equals(a, "--media-self-test", StringComparison.OrdinalIgnoreCase)))
        {
            RunHeadlessMediaSelfTest();
            Shutdown(0);
            return;
        }

        base.OnStartup(e);

        if (!TryAcquireSingleInstance())
        {
            SignalExistingInstanceToActivate();
            Shutdown(0);
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _engine = new LanMessengerEngine();
        AttachGlobalExceptionHandlers(_engine);
        LocalizationService.Instance.SetLanguage(_engine.Settings.Language);
        ThemeManager.ApplyTheme(_engine.Settings.ThemeName, _engine.Settings.AccentColor);

        _tray = new TrayAndToastService();
        _mainVm = new MainViewModel(_engine, _tray);
        _mainWindow = new MainWindow(_mainVm, _engine.Settings);

        _tray.OpenWindowRequested += () => Dispatcher.BeginInvoke(ShowAndActivateMainWindow);
        _tray.RescanRequested += () => _ = _engine.RescanAsync();
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(ExitApplication);
        _tray.ToastPeerClicked += peerId => Dispatcher.BeginInvoke(() =>
        {
            ShowAndActivateMainWindow();
            _mainVm.SelectPeerById(peerId);
        });

        StartActivationPipeServer();
        _engine.Start();
        _mainWindow.Show();
    }

    private bool TryAcquireSingleInstance()
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: false, MutexName);
        try
        {
            return _singleInstanceMutex.WaitOne(0, false);
        }
        catch (AbandonedMutexException)
        {
            // Previous instance terminated unexpectedly; we now own the mutex
            return true;
        }
    }

    private static void SignalExistingInstanceToActivate()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1200);
            using var writer = new StreamWriter(client, Encoding.UTF8);
            writer.WriteLine("ACTIVATE");
            writer.Flush();
        }
        catch
        {
            // Existing instance busy or shutting down
        }
    }

    private void StartActivationPipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.Equals(line, "ACTIVATE", StringComparison.Ordinal))
                        _ = Dispatcher.BeginInvoke(ShowAndActivateMainWindow);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }, ct);
    }

    private void ShowAndActivateMainWindow()
    {
        if (_mainWindow is null) return;
        if (!_mainWindow.IsVisible)
            _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    private int _isExiting;

    public void ExitApplication()
    {
        if (Interlocked.Exchange(ref _isExiting, 1) != 0)
            return;

        // Immediately stop pipe listener and remove tray icon + windows for instant visual response
        try { _pipeCts?.Cancel(); } catch { }
        try { _pipeCts?.Dispose(); } catch { }
        _pipeCts = null;

        try { _tray?.Dispose(); } catch { }
        _tray = null;

        try { _mainVm?.CloseAllPoppedWindows(); } catch { }
        try { _mainWindow?.ForceClose(); } catch { }

        bool timedOut = false;
        try
        {
            _mainVm?.Dispose();
            if (_mainVm?.CallManager.LastDisposeTimedOut == true)
                timedOut = true;
        }
        catch { }

        if (_engine is not null)
        {
            var eng = _engine;
            _engine = null;
            var engDispose = Task.Run(() =>
            {
                try { eng.Dispose(); } catch { }
            });
            try
            {
                if (!engDispose.Wait(1800))
                    timedOut = true;
            }
            catch
            {
                timedOut = true;
            }
        }

        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        try { _singleInstanceMutex?.Dispose(); } catch { }
        _singleInstanceMutex = null;

        if (timedOut)
        {
            // A native media/camera/audio driver thread did not finish within shutdown timeout;
            // force process termination so the app never hangs or lingers holding device locks.
            Environment.Exit(0);
            return;
        }

        Shutdown(0);
    }

    private static void AttachGlobalExceptionHandlers(LanMessengerEngine engine)
    {
        engine.FileLogger.InstallNativeCrashHandler();
        WpfApp.Current.DispatcherUnhandledException += (_, args) =>
        {
            engine.FileLogger.WriteException("DispatcherUnhandledException", args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            engine.FileLogger.WriteException("AppDomain.UnhandledException", args.ExceptionObject as Exception);
            engine.FileLogger.Write("CRASH", $"IsTerminating={args.IsTerminating}, Obj={args.ExceptionObject}");
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            engine.FileLogger.WriteException("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    private static void RunHeadlessMediaSelfTest()
    {
        string outPath = Path.Combine(Path.GetTempPath(), "ails_media_selftest.txt");
        using var testLogger = new Core.Storage.AppDebugLogger(Path.Combine(AppContext.BaseDirectory, "logs"), true);
        testLogger.InstallNativeCrashHandler();
        var sb = new StringBuilder();
        var sbLock = new object();
        void FlushLine(string line)
        {
            lock (sbLock)
            {
                sb.AppendLine(line);
                try { File.WriteAllText(outPath, sb.ToString()); } catch { }
            }
            testLogger.Write("SELFTEST", line);
        }
        Action<string, string> log = (cat, msg) => FlushLine($"[{cat}] {msg}");

        try
        {
            var cams = Media.WindowsMediaProbe.EnumerateCameras();
            sb.AppendLine($"Cameras ({cams.Count}): " + string.Join(", ", cams.Select(c => $"{c.Name} (BuiltIn={c.IsBuiltIn})")));
            sb.AppendLine(Media.VideoCaptureSource.DiagnoseCameraFormat(cams.FirstOrDefault()?.Id ?? ""));

            var mics = Media.WindowsMediaProbe.EnumerateAudioDevices(Core.Models.MediaDeviceKind.Microphone);
            sb.AppendLine($"Mics ({mics.Count}): " + string.Join(", ", mics.Select(m => m.Name)));

            var spks = Media.WindowsMediaProbe.EnumerateAudioDevices(Core.Models.MediaDeviceKind.Speaker);
            sb.AppendLine($"Speakers ({spks.Count}): " + string.Join(", ", spks.Select(s => s.Name)));

            var caps = Media.WindowsMediaProbe.ProbeNativeCodecs();
            foreach (var cap in caps)
                sb.AppendLine($"Codec {cap.CodecName}: HW_Enc={cap.HasHardwareEncoder}, SW_Enc={cap.HasSoftwareEncoder}, HW_Dec={cap.HasHardwareDecoder}, SW_Dec={cap.HasSoftwareDecoder} | Enc={cap.PreferredEncoderName} | Dec={cap.PreferredDecoderName}");

            // Test H.264 1280x720 encode/decode roundtrip + ForceKeyframe
            using var enc = new Media.VideoEncoderSession(log);
            bool encOk = enc.Initialize(Core.Models.VideoCodecType.H264, 1280, 720, 30, 2500, preferHardware: true);
            FlushLine($"H264 720p Encoder Init: {encOk} (HW={enc.IsHardware}, Backend={enc.BackendName})");
            if (encOk)
            {
                var bgra = new byte[1280 * 720 * 4];
                Array.Fill<byte>(bgra, 128);
                var pkts = new List<Media.EncodedVideoPacket>();
                for (int i = 0; i < 8; i++)
                {
                    if (i == 5) enc.RequestKeyframe();
                    pkts.AddRange(enc.EncodeFrame(bgra));
                    Thread.Sleep(15);
                }
                FlushLine($"H264 720p Encoded Packets: {pkts.Count}, Keyframes={pkts.Count(p => p.IsKeyframe)}");

                if (pkts.Count > 0)
                {
                    using var dec = new Media.VideoDecoderSession(log);
                    bool decOk = dec.Initialize(enc.ActualCodec, 1280, 720, preferHardware: true);
                    FlushLine($"H264 720p Decoder Init: {decOk} (HW={dec.IsHardware}, Backend={dec.BackendName})");
                    if (decOk)
                    {
                        var frames = new List<Media.DecodedVideoFrame>();
                        foreach (var p in pkts)
                            frames.AddRange(dec.DecodeFrame(p.Data));
                        FlushLine($"H264 720p Decoded Frames (HW={dec.IsHardware}): {frames.Count} (size={(frames.Count > 0 ? $"{frames[0].Width}x{frames[0].Height}" : "n/a")})");
                    }
                }
            }

            // Test AAC audio encoder + decoder roundtrip
            using var aenc = new Media.AudioMftEncoder(log);
            var aCodec = aenc.Initialize(Core.Models.AudioCodecType.Aac, 96);
            FlushLine($"AAC Audio Encoder Init: {aCodec}");
            using var adec = new Media.AudioMftDecoder(log);
            var silentPcm = new byte[Media.AudioEnginePipeline.PcmFrameBytes];
            int aOutCount = 0;
            for (int i = 0; i < 16; i++)
            {
                var pktsA = aenc.Encode(silentPcm);
                foreach (var pa in pktsA)
                {
                    var decPcm = adec.Decode(aCodec, pa);
                    if (decPcm is { Length: > 0 }) aOutCount++;
                }
            }
            FlushLine($"AAC Audio Roundtrip Decoded Chunks: {aOutCount}");

            // Verify PCM16 dual-source mixer (Mic + System Audio + clamp)
            byte[] mPcm = new byte[4];
            byte[] sPcm = new byte[4];
            BitConverter.TryWriteBytes(mPcm, (short)20000);
            BitConverter.TryWriteBytes(sPcm, (short)20000);
            var mixedClamp = Media.AudioEnginePipeline.MixPcm16(mPcm, sPcm, 1.0f);
            short mixedSample = BitConverter.ToInt16(mixedClamp, 0);
            FlushLine($"PCM16 Mixer (20000+20000 clamp): {mixedSample} (expected 32767)");

            // Verify ColorEmojiRenderer produces full-color BGRA pixels via Direct2D/DirectWrite
            var emojiBmp = Views.ColorEmojiRenderer.Render("😂", 32);
            int nonZeroPx = 0, coloredPx = 0;
            if (emojiBmp != null)
            {
                int w = emojiBmp.PixelWidth;
                int h = emojiBmp.PixelHeight;
                int stride = w * 4;
                byte[] px = new byte[h * stride];
                emojiBmp.CopyPixels(px, stride, 0);
                for (int idx = 0; idx < px.Length; idx += 4)
                {
                    byte b = px[idx], g = px[idx + 1], r = px[idx + 2], a = px[idx + 3];
                    if (a > 0)
                    {
                        nonZeroPx++;
                        if (Math.Abs(r - b) > 20 || Math.Abs(r - g) > 20 || Math.Abs(g - b) > 20)
                            coloredPx++;
                    }
                }
            }
            FlushLine($"ColorEmoji (\"😂\" 32x32): bmp={(emojiBmp != null ? $"{emojiBmp.PixelWidth}x{emojiBmp.PixelHeight}" : "null")}, nonZeroPx={nonZeroPx}, coloredPx={coloredPx}");
            if (nonZeroPx == 0 || coloredPx == 0)
                throw new InvalidOperationException($"ColorEmojiRenderer failed color pixel verification (nonZeroPx={nonZeroPx}, coloredPx={coloredPx})");

            // Verify DirectWrite+Direct2D mixed text + color emoji block (used by Whiteboard)
            var wbRich = Views.ColorEmojiRenderer.RenderTextBlockWithColorEmoji(
                "白板測試 ❤️ ❌ 😂", "Microsoft JhengHei UI", 20, false, false, System.Windows.Media.Colors.White, 220, 2.0);
            int wbColored = 0, wbNonZero = 0;
            if (wbRich.HasValue)
            {
                var wbBmp = wbRich.Value.Bitmap;
                int s = wbBmp.PixelWidth * 4;
                byte[] wbPx = new byte[wbBmp.PixelHeight * s];
                wbBmp.CopyPixels(wbPx, s, 0);
                for (int idx = 0; idx < wbPx.Length; idx += 4)
                {
                    byte b = wbPx[idx], g = wbPx[idx + 1], r = wbPx[idx + 2], a = wbPx[idx + 3];
                    if (a > 0)
                    {
                        wbNonZero++;
                        if (Math.Abs(r - b) > 20 || Math.Abs(r - g) > 20 || Math.Abs(g - b) > 20)
                            wbColored++;
                    }
                }
            }
            FlushLine($"WhiteboardRichEmoji: valid={wbRich.HasValue}, nonZeroPx={wbNonZero}, coloredPx={wbColored}");
            if (wbNonZero == 0 || wbColored == 0)
                throw new InvalidOperationException($"WhiteboardRichEmoji failed (nonZeroPx={wbNonZero}, coloredPx={wbColored})");

            // Verify EmojiRichTextBox roundtrip + InsertEmoji on STA thread
            string rtExtracted = string.Empty;
            int rtImageCount = 0;
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var rtb = new Views.EmojiRichTextBox { BoundText = "你好 " };
                rtb.CaretPosition = rtb.Document.ContentEnd;
                rtb.InsertEmoji("❤️");
                rtb.InsertEmoji("❌");
                rtExtracted = rtb.ExtractPlainText();
                foreach (var block in rtb.Document.Blocks)
                {
                    if (block is System.Windows.Documents.Paragraph p)
                    {
                        foreach (var inline in p.Inlines)
                            if (inline is System.Windows.Documents.InlineUIContainer)
                                rtImageCount++;
                    }
                }

                // Instantiate every XAML view (same BAML binding path as MainWindow startup)
                var pickerCheck = new Views.EmojiPickerControl();
                var wbCheck = new Views.WhiteboardControl();
                var chatCheck = new Views.ChatRoomControl();
                FlushLine($"XAML BAML Instantiation OK: {pickerCheck.GetType().Name}, {wbCheck.GetType().Name}, {chatCheck.GetType().Name}");

                // Verify Win32 global screen color sampler & modal eyedropper window lifecycle
                var screenBuf = new byte[9 * 9 * 4];
                bool screenSampleOk = Views.ScreenColorPickerWindow.SampleScreenRegion(100, 100, screenBuf, out var sampledCol);
                bool eyedropperLifecycleOk = Views.ScreenColorPickerWindow.VerifyLifecycle();
                FlushLine($"Win32 ScreenSampler (100,100): ok={screenSampleOk}, lifecycle={eyedropperLifecycleOk}, color=#{sampledCol.R:X2}{sampledCol.G:X2}{sampledCol.B:X2}");
                if (!screenSampleOk || !eyedropperLifecycleOk)
                    throw new InvalidOperationException($"ScreenColorPickerWindow failed (sample={screenSampleOk}, lifecycle={eyedropperLifecycleOk})");

                // Verify ClipboardImageHelper fixes Alpha=0 32bpp DIBs from third-party capture apps
                byte[] zeroAlphaBgra = [40, 120, 240, 0, 10, 200, 50, 0]; // 2x1 Bgra32 with Alpha=0
                var brokenBmp = System.Windows.Media.Imaging.BitmapSource.Create(
                    2, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, zeroAlphaBgra, 8);
                var fixedPng = Services.ClipboardImageHelper.EncodeBitmapSourceToOpaqueSafePng(brokenBmp);
                bool alphaFixed = false;
                if (fixedPng is { } fp)
                {
                    using var pngMs = new MemoryStream(fp.PngBytes);
                    var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(
                        pngMs, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    byte[] outPx = new byte[8];
                    dec.Frames[0].CopyPixels(outPx, 8, 0);
                    alphaFixed = outPx[3] == 255 && outPx[7] == 255 && outPx[2] == 240 && outPx[6] == 50;
                }
                FlushLine($"ClipboardZeroAlphaFix: fixed={alphaFixed}");
                if (!alphaFixed)
                    throw new InvalidOperationException("ClipboardImageHelper zero-alpha fix verification failed");
            });
            FlushLine($"EmojiRichTextBox Roundtrip: extracted='{rtExtracted}', inlineImages={rtImageCount}");
            if (rtExtracted != "你好 ❤️❌" || rtImageCount != 2)
                throw new InvalidOperationException($"EmojiRichTextBox failed (extracted='{rtExtracted}', images={rtImageCount})");

            // Test full AudioEnginePipeline (WASAPI Mic + System Audio Loopback + Speaker) for 450ms
            using (var audioPipe = new Media.AudioEnginePipeline(log))
            {
                int encAudioCount = 0;
                audioPipe.AudioPacketEncoded += p => { encAudioCount++; audioPipe.PushRemoteAudioPacket(p.Codec, p.Data); };
                audioPipe.Start("", "", Core.Models.AudioCodecType.Opus, 96, enableAec: true, systemAudioEnabled: true);
                Media.AudioEnginePipeline.PlayTestTone();
                Thread.Sleep(450);
                audioPipe.SetSystemAudioEnabled(false);
                audioPipe.Stop();
                FlushLine($"WASAPI AudioPipeline Live (Mic + SysLoopback) Encoded Packets: {encAudioCount}");
            }

            // Test 2 consecutive calls (reusing singleton encoder/decoder after Dispose) over encrypted UDP transport
            using (var mt = new Core.Network.MediaTransportService(45981, 45982, log))
            using (var cam = new Media.VideoCaptureSource(log))
            using (var camEnc = new Media.VideoEncoderSession(log))
            using (var camDec = new Media.VideoDecoderSession(log))
            {
                mt.Start();
                var encLock = new object();
                var decLock = new object();
                string curCallId = "";
                int capFrames = 0, encFrames = 0, rxVideo = 0, decFrames = 0;
                bool seenKey = false;

                cam.FrameCaptured += f =>
                {
                    capFrames++;
                    List<Media.EncodedVideoPacket> pktsV;
                    lock (encLock) pktsV = camEnc.EncodeFrame(f.BgraData);
                    encFrames += pktsV.Count;
                    foreach (var pv in pktsV)
                        _ = mt.SendMediaFrameAsync(curCallId, Core.Network.MediaStreamKind.Video, (byte)pv.Codec, pv.IsKeyframe, (uint)f.TimestampMs, pv.Data);
                };
                mt.FrameReceived += rf =>
                {
                    if (rf.StreamKind != Core.Network.MediaStreamKind.Video || rf.CallId != curCallId) return;
                    rxVideo++;
                    if (!seenKey) { if (!rf.IsKeyframe) return; seenKey = true; }
                    lock (decLock) decFrames += camDec.DecodeFrame(rf.Payload).Count;
                };

                for (int round = 1; round <= 2; round++)
                {
                    curCallId = $"selftest-call-{round}";
                    capFrames = encFrames = rxVideo = decFrames = 0;
                    seenKey = false;
                    mt.RegisterCall(curCallId, System.Net.IPAddress.Loopback, mt.BoundUdpPort, mt.BoundTcpPort, Core.Models.MediaTransportProtocol.Udp, null, false);
                    camEnc.Initialize(Core.Models.VideoCodecType.H264, 1280, 720, 30, 2500, preferHardware: true);
                    camDec.Initialize(camEnc.ActualCodec, 1280, 720, preferHardware: true);
                    cam.Start(Core.Models.VideoSourceMode.Camera, "", 1280, 720, 30);
                    Thread.Sleep(1500);
                    cam.Stop();
                    lock (encLock) camEnc.Dispose();
                    lock (decLock) camDec.Dispose();
                    var st = mt.GetStats(curCallId);
                    mt.UnregisterCall(curCallId);
                    FlushLine($"UDP Call#{round} Camera->H264(HW)->Decode(HW): cap={capFrames}, enc={encFrames}, rxVideo={rxVideo}, dec={decFrames}, lost={st.VideoFramesLost}");
                }
                mt.Stop();
            }
        }
        catch (Exception ex)
        {
            FlushLine($"ERROR: {ex}");
        }

        File.WriteAllText(outPath, sb.ToString());
        Console.WriteLine(sb.ToString());
    }
}
