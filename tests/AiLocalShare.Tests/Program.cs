using System.Net;
using System.Security.Cryptography;
using System.Text;
using AiLocalShare.Core;
using AiLocalShare.Core.Crypto;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Models;
using AiLocalShare.Core.Network;
using AiLocalShare.Core.Storage;
using AiLocalShare.Core.Transfers;
using AiLocalShare.Core.Whiteboard;

namespace AiLocalShare.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static async Task<int> Main()
    {
        Console.WriteLine("============================================================");
        Console.WriteLine("  AiLocalShare Unit & Integration Test Suite");
        Console.WriteLine("============================================================");
        Console.WriteLine();

        await RunTestAsync("1. [Crypto] ECDH P-256 + AES-256-GCM Bidirectional & Tamper Check", TestSessionCrypto);
        await RunTestAsync("2. [Settings] SettingsService Persistence & Reload", TestSettingsPersistence);
        await RunTestAsync("3. [Safety] PathTraversal Defense & Duplicate AutoRename", TestPathSafetyAndDuplicatePolicy);
        await RunTestAsync("4. [Scan] UDP Discovery Broadcast/Multicast & Offline Bye", TestUdpDiscoveryScanAsync);
        await RunTestAsync("5. [Connect+Text] TCP Direct Connect, Bidirectional Chat & ACK + History", TestTcpConnectAndBidirectionalTextAsync);
        await RunTestAsync("6. [Firewall-TCP] Asymmetric Reverse-TCP & Folder Structure Transfer", TestAsymmetricTcpEngineAsync);
        await RunTestAsync("7. [RUDP] ReliableUDP Large Stream (>256KB, MTU<=1206)", TestReliableUdpLargeStreamAsync);
        await RunTestAsync("8. [Firewall-UDP] Dual-Blocked TCP -> Reliable UDP Fallback (Text + File)", TestDualBlockedUdpFallbackAsync);
        await RunTestAsync("9. [File-Resume] Partial .ailspart Resume & SHA-256 Verification", TestFileTransferResumeAsync);
        await RunTestAsync("10. [SQLite] WAL Persistence, FTS5 Search & Legacy JSON Migration", TestSqliteStoreAndMigrationAsync);
        await RunTestAsync("11. [KeepAlive+SmartUDP] Ping/Pong Live RTT & AIMD Window Growth", TestKeepAliveAndSmartUdpStatsAsync);
        await RunTestAsync("12. [Multi-Room] Concurrent Isolated A<->B, A<->C, A<->D Chats & Files", TestMultiRoomConcurrentIsolationAsync);
        await RunTestAsync("13. [Reconnect] Peer Disconnect & Restart Replaces Stale Session", TestPeerRestartReconnectAsync);
        await RunTestAsync("14. [Settings-UDP] TransportPreference.ForceUdp Sends Text & File via UDP", TestForceUdpPreferenceAsync);
        await RunTestAsync("15. [Firewall-Wake] TargetDeviceId Broadcast & ANNOUNCE-Reply Reverse-TCP Signal", TestDiscoverySignalFilteringAndReplyAsync);
        await RunTestAsync("16. [Transfer-Fail] Peer Disconnect Transitions Active Transfer to Failed (Resend)", TestTransferFailOnPeerDisconnectAsync);
        await RunTestAsync("17. [Disconnect-Sync] Repeated A Disconnects -> B Immediately Disconnected", TestRepeatedDisconnectPropagationToRemoteAsync);
        await RunTestAsync("18. [Half-Open-Fix] Simultaneous Dual-Connect (TCP + RUDP) & RUDP New-Epoch Reconnect", TestSimultaneousConnectAndRudpEpochReconnectAsync);
        await RunTestAsync("19. [Whiteboard-Geo] True Geometric Eraser Cut, Split Transform & Per-Author Undo/Redo", TestWhiteboardGeometryAndCutTransformAsync);
        await RunTestAsync("20. [Whiteboard-Sync] Live Encrypted Whiteboard Op Sync, Asset Transfer & .ailswb Save/Load", TestWhiteboardEncryptedSyncAndPackageAsync);
        await RunTestAsync("21. [Media-Crypto] Independent MediaPacketCrypto Out-of-Order AES-GCM & Tamper Check", TestMediaPacketCrypto);
        await RunTestAsync("22. [Media-Signaling+UDP/TCP] Call Signaling, Encrypted UDP Fragmented Video & Media TCP Fallback", TestCallSignalingAndMediaTransportAsync);
        await RunTestAsync("23. [Media-Settings] Video/Audio Codec, Hardware Accel & Media Transport Settings Persistence", TestMediaSettingsPersistence);
        await RunTestAsync("24. [DebugLog] File Debug Logger Default-On, Flush & Toggle Persistence", TestDebugLoggerPersistence);
        await RunTestAsync("25. [Recall+Resend+Delete] Both-Side Recall (Online+Offline), File Removal, Resend & Local Delete", TestRecallResendAndLocalDeleteAsync);
        await RunTestAsync("26. [Reactions] Add/Modify/Delete Sync, Offline Queue, LWW, SQLite Reload & Recall Cleanup", TestMessageReactionsSyncAndPersistenceAsync);
        await RunTestAsync("27. [BRUDP] Multicast Priority, LimitedBcast Fallback, Echo/DstTag Filter, Loss Recovery & Mandatory Encryption", TestBroadcastUdpProtocolAndForcedEncryptionAsync);
        await RunTestAsync("28. [BRUDP-Settings+Call] BroadcastUdp Persistence, Auto Fallback & Call Guard", TestBroadcastUdpSettingsAndCallGuardAsync);
        await RunTestAsync("29. [SAS+TOFU] Persistent ECDSA Identity, Signature MITM Rejection, SAS Match & Key-Change Alert", TestSasAndTofuIdentityPinningAsync);
        await RunTestAsync("30. [Perf+AsyncLog] Async Logger Drain, UDP/BRUDP/Media Perf Snapshots & Noise Counters", TestAsyncLoggerAndUdpPerfSnapshotsAsync);
        await RunTestAsync("31. [Games-Tetris] 10/16/20 Widths, 7-Bag Seed, Garbage Rise/Holes, AI & SQLite Scores", TestTetrisEngineAiAndScores);
        await RunTestAsync("32. [Games-PvP] Encrypted Game Invite/Accept/Start/Sync/Attack/Event/Leave Roundtrip", TestGamePvpSignalingAndAttackAsync);
        await RunTestAsync("33. [Games-Advanced] Dynamic Drought RNG, Smart Shift Conservation, AI Hint, Debuffs & Wide Rules", TestTetrisAdvancedMechanics);
        await RunTestAsync("34. [Reply+Edit+Pin] Reply Snapshot, Edit Sync, Pin LWW & SQLite Persistence", TestReplyEditPinSyncAndPersistenceAsync);
        await RunTestAsync("35. [CodeBlock+Links] Fenced Code Parser, Long-Message Fold & URL Extraction", TestCodeBlockParserAndUrls);
        await RunTestAsync("36. [Annotate+Pause] CallAnnotateOp & Transfer Pause/Resume Frames", TestAnnotateAndPauseRoundtripAsync);
        await RunTestAsync("37. [Games-Gomoku] Free-Rule 5-in-a-Row, Threats, Undo, 4-Tier AI & SQLite Isolation", TestGomokuEngineAndAi);
        await RunTestAsync("38. [Games-Puyo] Deterministic Pairs, 4-Match Chain Cascade, Offset & AI", TestPuyoEngineAndAi);
        await RunTestAsync("39. [Games-Columns] Cycle Swap, 4-Axis Match, Magic Gem, Stone Rise & AI", TestColumnsEngineAndAi);
        await RunTestAsync("40. [Games-Snake] Mega Arenas (80x45/100x50), Multi-Snake, BumperRam Physics & Tail-Chop, AI & SQLite", TestSnakeEngineAndAi);
        await RunTestAsync("41. [Games-2048] Deterministic Seed, Merge/Ice Attack & Melt, Undo, Expectimax AI & SQLite", TestGame2048EngineAndAi);
        await RunTestAsync("42. [Games-4P-LAN] Host-Relayed 4-Peer Room, Seq Guard, Delta Sync, Coalescing, Attack Authority & KO", TestGamePvp4PlayerLanAsync);
        await RunTestAsync("43. [Games-Regressions] Multi-Slot Coalescing, Keyframe Guard, FIFO Events, Rematch Reset, Snake KO & Perfect Clear", TestGameMultiplayerRegressionsAsync);
        await RunTestAsync("44. [Games-6Game-E2E] Headless 6-Game LAN Multiplayer E2E (4P Tetris/Puyo/Columns/Snake + 1v1 2048/Gomoku)", TestAllSixGamesMultiplayerEndToEndAsync);
        await RunTestAsync("45. [Games-Snake360] FreeAngle360 Respawn Safety, Tail-Chop Sync, Knockback Shift, Invincible Bounce & Interp", TestSnakeFreeAngle360Mechanics);
        await RunTestAsync("46. [Games-Reversi] 6/8/10/12 Rules, Auto-Pass, Undo, 4-Tier Bitboard/TT AI, Endgame Solver & 1v1 LAN Sync", TestReversiEngineAiAndLanAsync);
        await RunTestAsync("47. [Games-DarkChess] 4x8 32-Piece Rules, Pawn-vs-General, Cannon Jump, Zero-Cheat 4-Tier AI & 1v1 LAN Sync", TestDarkChessEngineAiAndLanAsync);
        await RunTestAsync("48. [Games-Pinball] 3 Maps, 4-Substep Physics, Cut/Smash/Shield, 11 Power-Ups (20-Ball Chaos), 4-Tier AI & 1v1 LAN", TestPinballBreakoutEngineAiAndLanAsync);

        Console.WriteLine();
        Console.WriteLine($"Result: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task RunTestAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}");
            Console.WriteLine($"       {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static Task RunTestAsync(string name, Action test) =>
        RunTestAsync(name, () => { test(); return Task.CompletedTask; });

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception($"Assertion failed: {msg}");
    }

    private static void TestSessionCrypto()
    {
        using var alice = new SessionCrypto();
        using var bob = new SessionCrypto();

        string salt = Guid.NewGuid().ToString("N");
        alice.DeriveSessionKeys(bob.LocalPublicKeySpki, "deviceA", "deviceB", salt);
        bob.DeriveSessionKeys(alice.LocalPublicKeySpki, "deviceB", "deviceA", salt);

        byte[] msgA = Encoding.UTF8.GetBytes("Hello from Alice 🔒");
        byte[] aad = [10];
        byte[] encA = alice.Encrypt(msgA, aad);
        byte[] decA = bob.Decrypt(encA, aad);
        Assert(decA.SequenceEqual(msgA), "Bob decrypted Alice's message");

        byte[] msgB = Encoding.UTF8.GetBytes("Reply from Bob 🚀");
        byte[] encB = bob.Encrypt(msgB, aad);
        byte[] decB = alice.Decrypt(encB, aad);
        Assert(decB.SequenceEqual(msgB), "Alice decrypted Bob's message");

        encA[^1] ^= 0xFF;
        bool threw = false;
        try { bob.Decrypt(encA, aad); } catch (CryptographicException) { threw = true; }
        Assert(threw, "Tampered ciphertext must throw CryptographicException");
    }

    private static void TestSettingsPersistence()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ails_test_cfg_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new SettingsService(tempDir);
            var s1 = svc.Load();
            s1.DisplayName = "Laptop-QA";
            s1.ThemeName = "ModernLight";
            s1.EnableEncryption = true;
            s1.AutoAcceptFiles = true;
            s1.DefaultSaveDirectory = Path.Combine(tempDir, "Recv");
            svc.Save(s1);

            var svc2 = new SettingsService(tempDir);
            var s2 = svc2.Load();
            Assert(s2.DisplayName == "Laptop-QA", "DisplayName persisted");
            Assert(s2.ThemeName == "ModernLight", "ThemeName persisted");
            Assert(s2.EnableEncryption, "EnableEncryption persisted");
            Assert(s2.AutoAcceptFiles, "AutoAcceptFiles persisted");
            Assert(s2.DefaultSaveDirectory == s1.DefaultSaveDirectory, "SaveDir persisted");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestPathSafetyAndDuplicatePolicy()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "ails_safe_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDir);
        try
        {
            string resolved = PathSafetyHelper.ResolveSafeSavePath(
                baseDir,
                senderName: "../EvilPeer",
                createSenderSubfolder: true,
                rootFolderName: "..\\..\\Root",
                relativePath: "../../Windows/System32/evil.txt",
                fallbackFileName: "evil.txt");

            Assert(resolved.StartsWith(Path.GetFullPath(baseDir), StringComparison.OrdinalIgnoreCase),
                $"Path escaped base dir: {resolved}");
            Assert(!resolved.Contains(".."), "No traversal segments remain");

            string existing = Path.Combine(baseDir, "report.txt");
            File.WriteAllText(existing, "v1");
            string renamed = PathSafetyHelper.ApplyDuplicatePolicy(existing, DuplicateFilePolicy.AutoRename);
            Assert(Path.GetFileName(renamed) == "report (1).txt", $"Expected report (1).txt, got {renamed}");
        }
        finally
        {
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
        }
    }

    private static async Task TestUdpDiscoveryScanAsync()
    {
        int discPort = 46051;
        var sA = new AppSettings { DeviceId = "scan-node-a", DisplayName = "ScanAlpha", DiscoveryPort = discPort, TcpListenPort = 46052, UdpTransportPort = 46053 };
        var sB = new AppSettings { DeviceId = "scan-node-b", DisplayName = "ScanBeta", DiscoveryPort = discPort, TcpListenPort = 46062, UdpTransportPort = 46063 };

        using var discA = new UdpDiscoveryService(sA, (_, _) => { });
        using var discB = new UdpDiscoveryService(sB, (_, _) => { });

        var aSawB = new TaskCompletionSource<PeerInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bSawA = new TaskCompletionSource<PeerInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var aSawBOffline = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        discA.PeerDiscovered += p => { if (p.DeviceId == sB.DeviceId) aSawB.TrySetResult(p); };
        discB.PeerDiscovered += p => { if (p.DeviceId == sA.DeviceId) bSawA.TrySetResult(p); };
        discA.PeerOfflineSignaled += id => { if (id == sB.DeviceId) aSawBOffline.TrySetResult(id); };

        discA.Start();
        discB.Start();

        await discA.AnnounceNowAsync();
        await discB.AnnounceNowAsync();

        var peerB = await aSawB.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var peerA = await bSawA.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert(peerB.DisplayName == "ScanBeta" && peerB.TcpPort == 46062, "Node A discovered Node B metadata");
        Assert(peerA.DisplayName == "ScanAlpha" && peerA.TcpPort == 46052, "Node B discovered Node A metadata");

        discB.Stop();
        string offlineId = await aSawBOffline.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert(offlineId == sB.DeviceId, "Node A received BYE offline signal when Node B stopped");
    }

    private static async Task TestTcpConnectAndBidirectionalTextAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_chat_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "nodeA"));
            var sA = cfgA.Load();
            sA.DeviceId = "chat-node-a";
            sA.DisplayName = "ChatA";
            sA.DiscoveryPort = 46121;
            sA.TcpListenPort = 46122;
            sA.UdpTransportPort = 46123;
            sA.SaveChatHistory = true;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "nodeB"));
            var sB = cfgB.Load();
            sB.DeviceId = "chat-node-b";
            sB.DisplayName = "ChatB";
            sB.DiscoveryPort = 46131;
            sB.TcpListenPort = 46132;
            sB.UdpTransportPort = 46133;
            sB.SaveChatHistory = true;
            cfgB.Save(sB);

            using var engineA = new LanMessengerEngine(cfgA);
            using var engineB = new LanMessengerEngine(cfgB);
            engineA.Start();
            engineB.Start();

            var bGotMsg = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var aGotReply = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var aGotAck = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            engineB.MessageReceived += m => { if (m.Kind == ChatMessageKind.Text) bGotMsg.TrySetResult(m); };
            engineA.MessageReceived += m => { if (m.Kind == ChatMessageKind.Text) aGotReply.TrySetResult(m); };
            engineA.MessageDelivered += (_, msgId) => aGotAck.TrySetResult(msgId);

            var manualB = engineA.AddManualPeer("127.0.0.1", engineB.BoundTcpPort, engineB.BoundUdpTransportPort);
            var peerB = await engineA.ConnectPeerAsync(manualB.DeviceId);

            Assert(peerB.TransportMode == TransportMode.TcpOutbound, $"Expected TcpOutbound, got {peerB.TransportMode}");
            Assert(peerB.IsEncrypted, "Encrypted TCP session established");

            var sentA = await engineA.SendTextAsync(peerB.DeviceId, "Ping from A!");
            var recvOnB = await bGotMsg.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(recvOnB.Text == "Ping from A!", "B received A's text");

            string ackedId = await aGotAck.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(ackedId == sentA.Id, "A received delivery ACK for message");

            await engineB.SendTextAsync(sA.DeviceId, "Pong from B!");
            var recvOnA = await aGotReply.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(recvOnA.Text == "Pong from B!", "A received B's reply");

            // Verify manual disconnect cleanly transitions peer to Disconnected AND blocks auto/remote reconnect until manual ConnectPeerAsync
            engineA.DisconnectPeer(peerB.DeviceId);
            await Task.Delay(120);
            var afterDisc = engineA.GetPeers().First(p => p.DeviceId == peerB.DeviceId);
            Assert(afterDisc.TransportMode == TransportMode.Disconnected, "DisconnectPeer sets TransportMode to Disconnected");
            Assert(afterDisc.IsManuallyDisconnected, "IsManuallyDisconnected flag is set");

            // Remote side trying to reconnect while A is manually disconnected should stay blocked on A
            try { await engineB.ConnectPeerAsync(sA.DeviceId); } catch { }
            await Task.Delay(150);
            Assert(engineA.GetPeers().First(p => p.DeviceId == peerB.DeviceId).TransportMode == TransportMode.Disconnected,
                "Node A stays Disconnected after manual disconnect even if remote tries to reconnect");

            // Verify chat history persisted in SQLite across engine reload
            var dbA = new SqliteDatabaseStore(cfgA.DataDirectory);
            var loadedA = dbA.LoadMessages(sB.DeviceId);
            Assert(loadedA.Count == 2, $"Expected 2 persisted messages in SQLite on A, got {loadedA.Count}");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static async Task TestReliableUdpLargeStreamAsync()
    {
        using var t1 = new ReliableUdpTransport(46101, (_, _) => { });
        using var t2 = new ReliableUdpTransport(46102, (_, _) => { });

        var acceptedTcs = new TaskCompletionSource<ReliableUdpStream>(TaskCreationOptions.RunContinuationsAsynchronously);
        t2.IncomingSession += (_, s) => acceptedTcs.TrySetResult(s);

        t1.Start();
        t2.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var s1 = await t1.ConnectAsync(new IPEndPoint(IPAddress.Loopback, t2.BoundPort), cts.Token);
        using var s2 = await acceptedTcs.Task.WaitAsync(cts.Token);

        byte[] payload = new byte[280 * 1024];
        Random.Shared.NextBytes(payload);

        var readTask = Task.Run(async () =>
        {
            byte[] received = new byte[payload.Length];
            int total = 0;
            while (total < received.Length)
            {
                int n = await s2.ReadAsync(received.AsMemory(total, received.Length - total), cts.Token);
                if (n == 0) break;
                total += n;
            }
            return (total, received);
        }, cts.Token);

        await s1.WriteAsync(payload, cts.Token);
        var (totalRead, receivedBytes) = await readTask;

        Assert(totalRead == payload.Length, $"Expected {payload.Length} bytes, got {totalRead}");
        Assert(receivedBytes.SequenceEqual(payload), "Reliable UDP payload integrity mismatch");
    }

    private static async Task TestAsymmetricTcpEngineAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_asym_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "nodeA"));
            var sA = cfgA.Load();
            sA.DeviceId = "aaaa-node-a";
            sA.DisplayName = "NodeA";
            sA.DiscoveryPort = 46201;
            sA.TcpListenPort = 46202;
            sA.UdpTransportPort = 46203;
            sA.DefaultSaveDirectory = Path.Combine(root, "saveA");
            sA.CreateSenderSubfolder = false;
            sA.EnableEncryption = true;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "nodeB"));
            var sB = cfgB.Load();
            sB.DeviceId = "bbbb-node-b";
            sB.DisplayName = "NodeB";
            sB.DiscoveryPort = 46201;
            sB.TcpListenPort = 46212;
            sB.UdpTransportPort = 46213;
            sB.DefaultSaveDirectory = Path.Combine(root, "saveB");
            sB.CreateSenderSubfolder = false;
            sB.EnableEncryption = true;
            cfgB.Save(sB);

            using var engineA = new LanMessengerEngine(cfgA);
            using var engineB = new LanMessengerEngine(cfgB);
            engineA.Start();
            engineB.Start();

            var recvMsgTcs = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var recvFileTcs = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            engineB.MessageReceived += m => { if (m.Kind == ChatMessageKind.Text) recvMsgTcs.TrySetResult(m); };
            engineB.TransferUpdated += t => { if (t.State == TransferState.Completed && !t.IsOutgoing) recvFileTcs.TrySetResult(t); };

            var peerAFromB = engineB.AddManualPeer("127.0.0.1", engineA.BoundTcpPort, engineA.BoundUdpTransportPort);
            var connectedA = await engineB.ConnectPeerAsync(peerAFromB.DeviceId);
            Assert(connectedA.IsEncrypted, "Session should be AES-256-GCM encrypted");

            await Task.Delay(150);
            var peersOnA = engineA.GetPeers().ToList();
            Assert(peersOnA.Count >= 1, "Node A registered Node B from incoming session");
            string bIdOnA = peersOnA[0].DeviceId;

            await engineA.SendTextAsync(bIdOnA, "Reverse traffic over B's outbound TCP!");
            var gotMsg = await recvMsgTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(gotMsg.Text == "Reverse traffic over B's outbound TCP!", "Text delivered back to B over B-initiated socket");

            string srcFolder = Path.Combine(root, "MyProject");
            Directory.CreateDirectory(Path.Combine(srcFolder, "sub", "nested"));
            string srcFile = Path.Combine(srcFolder, "sub", "nested", "data.bin");
            byte[] fileBytes = new byte[120_000];
            Random.Shared.NextBytes(fileBytes);
            await File.WriteAllBytesAsync(srcFile, fileBytes);

            await engineA.SendFilesOrFoldersAsync(bIdOnA, [srcFolder]);
            var doneItem = await recvFileTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

            string expectedDest = Path.Combine(sB.DefaultSaveDirectory, "MyProject", "sub", "nested", "data.bin");
            Assert(File.Exists(expectedDest), $"Expected restored folder file at {expectedDest}");
            byte[] destBytes = await File.ReadAllBytesAsync(expectedDest);
            Assert(destBytes.SequenceEqual(fileBytes), "Transferred folder file contents match");
            Assert(doneItem.State == TransferState.Completed, "Transfer state completed");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static async Task TestDualBlockedUdpFallbackAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_rudp_eng_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "nodeA"));
            var sA = cfgA.Load();
            sA.DeviceId = "rudp-node-a";
            sA.DisplayName = "RudpA";
            sA.DiscoveryPort = 46301;
            sA.TcpListenPort = 46302;
            sA.UdpTransportPort = 46303;
            sA.DefaultSaveDirectory = Path.Combine(root, "saveA");
            sA.CreateSenderSubfolder = false;
            sA.EnableEncryption = true;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "nodeB"));
            var sB = cfgB.Load();
            sB.DeviceId = "rudp-node-b";
            sB.DisplayName = "RudpB";
            sB.DiscoveryPort = 46311;
            sB.TcpListenPort = 46312;
            sB.UdpTransportPort = 46313;
            sB.DefaultSaveDirectory = Path.Combine(root, "saveB");
            sB.CreateSenderSubfolder = false;
            sB.EnableEncryption = true;
            cfgB.Save(sB);

            using var engineA = new LanMessengerEngine(cfgA);
            using var engineB = new LanMessengerEngine(cfgB);
            engineA.Start();
            engineB.Start();

            var recvMsgTcs = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var recvFileTcs = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            engineB.MessageReceived += m => { if (m.Kind == ChatMessageKind.Text) recvMsgTcs.TrySetResult(m); };
            engineB.TransferUpdated += t => { if (t.State == TransferState.Completed && !t.IsOutgoing) recvFileTcs.TrySetResult(t); };

            var peerB = engineA.AddManualPeer("127.0.0.1", 46998, engineB.BoundUdpTransportPort);
            var connected = await engineA.ConnectPeerAsync(peerB.DeviceId);

            Assert(connected.DeviceId == "rudp-node-b", $"Expected merged DeviceId rudp-node-b, got {connected.DeviceId}");
            Assert(connected.TransportMode == TransportMode.UdpReliable, $"Expected UdpReliable, got {connected.TransportMode}");
            Assert(connected.IsEncrypted, "Reliable UDP fallback should also be AES-256-GCM encrypted");

            await engineA.SendTextAsync(connected.DeviceId, "Encrypted message over Reliable UDP!");
            var gotMsg = await recvMsgTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(gotMsg.Text == "Encrypted message over Reliable UDP!", "Reliable UDP chat delivered");

            string srcFile = Path.Combine(root, "rudp_sample.dat");
            byte[] fileBytes = new byte[95_000];
            Random.Shared.NextBytes(fileBytes);
            await File.WriteAllBytesAsync(srcFile, fileBytes);

            await engineA.SendFilesOrFoldersAsync(connected.DeviceId, [srcFile]);
            var doneItem = await recvFileTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert(doneItem.State == TransferState.Completed, "Reliable UDP file transfer completed");
            byte[] destBytes = await File.ReadAllBytesAsync(doneItem.LocalPath);
            Assert(destBytes.SequenceEqual(fileBytes), "Reliable UDP file content & SHA-256 verified");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static async Task TestFileTransferResumeAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_resume_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "nodeA"));
            var sA = cfgA.Load();
            sA.DeviceId = "res-node-a";
            sA.DiscoveryPort = 46401;
            sA.TcpListenPort = 46402;
            sA.UdpTransportPort = 46403;
            sA.DefaultSaveDirectory = Path.Combine(root, "saveA");
            sA.CreateSenderSubfolder = false;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "nodeB"));
            var sB = cfgB.Load();
            sB.DeviceId = "res-node-b";
            sB.DiscoveryPort = 46411;
            sB.TcpListenPort = 46412;
            sB.UdpTransportPort = 46413;
            sB.DefaultSaveDirectory = Path.Combine(root, "saveB");
            sB.CreateSenderSubfolder = false;
            cfgB.Save(sB);

            Directory.CreateDirectory(sB.DefaultSaveDirectory);

            string srcFile = Path.Combine(root, "big_resume.bin");
            byte[] fullData = new byte[150_000];
            Random.Shared.NextBytes(fullData);
            await File.WriteAllBytesAsync(srcFile, fullData);

            // Seed a partial .ailspart file on receiver B with first 40,000 bytes
            string partFile = Path.Combine(sB.DefaultSaveDirectory, "big_resume.bin.ailspart");
            await File.WriteAllBytesAsync(partFile, fullData.AsSpan(0, 40_000).ToArray());

            using var engineA = new LanMessengerEngine(cfgA);
            using var engineB = new LanMessengerEngine(cfgB);
            engineA.Start();
            engineB.Start();

            long initialProgressOnB = -1;
            var doneTcs = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            engineB.TransferAdded += t => { if (!t.IsOutgoing) initialProgressOnB = t.TransferredBytes; };
            engineB.TransferUpdated += t => { if (t.State == TransferState.Completed && !t.IsOutgoing) doneTcs.TrySetResult(t); };

            var peerB = engineA.AddManualPeer("127.0.0.1", engineB.BoundTcpPort, engineB.BoundUdpTransportPort);
            var connectedB = await engineA.ConnectPeerAsync(peerB.DeviceId);
            await engineA.SendFilesOrFoldersAsync(connectedB.DeviceId, [srcFile]);

            var done = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert(initialProgressOnB == 40_000, $"Expected receiver to resume from 40000, got {initialProgressOnB}");
            byte[] received = await File.ReadAllBytesAsync(done.LocalPath);
            Assert(received.SequenceEqual(fullData), "Resumed file matches original SHA-256 and bytes");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static Task TestSqliteStoreAndMigrationAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_sqlite_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Seed legacy JSON chat history before opening SqliteDatabaseStore
            var legacyStore = new ChatHistoryStore(root);
            legacyStore.SaveMessages("peer-legacy", [
                new ChatMessage
                {
                    Id = "leg-1",
                    PeerDeviceId = "peer-legacy",
                    IsOutgoing = true,
                    Kind = ChatMessageKind.Text,
                    Text = "Legacy quarterly report ready"
                }
            ]);

            using var db = new SqliteDatabaseStore(root);
            var migrated = db.LoadMessages("peer-legacy");
            Assert(migrated.Count == 1 && migrated[0].Text.Contains("quarterly report"), "Legacy JSON migrated to SQLite");

            db.UpsertMessage(new ChatMessage
            {
                Id = "fts-2",
                PeerDeviceId = "peer-legacy",
                IsOutgoing = false,
                Kind = ChatMessageKind.File,
                Text = "Design spec attachment",
                FileName = "architecture_v2.pdf",
                FileSize = 10240
            });

            var searchSub = db.SearchMessages("peer-legacy", "architecture");
            Assert(searchSub.Count == 1 && searchSub[0].Id == "fts-2", "SQLite LIKE search returned file message");

            var ftsHits = db.SearchAllPeersFts("quarterly");
            Assert(ftsHits.Count == 1 && ftsHits[0].Id == "leg-1", "SQLite FTS5 global search matched legacy record");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
        return Task.CompletedTask;
    }

    private static void SqliteDatabaseStoreCleanup(string root)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static async Task TestKeepAliveAndSmartUdpStatsAsync()
    {
        using var t1 = new ReliableUdpTransport(46501, (_, _) => { });
        using var t2 = new ReliableUdpTransport(46502, (_, _) => { });

        var acceptedTcs = new TaskCompletionSource<ReliableUdpStream>(TaskCreationOptions.RunContinuationsAsynchronously);
        t2.IncomingSession += (_, s) => acceptedTcs.TrySetResult(s);

        t1.Start();
        t2.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var s1 = await t1.ConnectAsync(new IPEndPoint(IPAddress.Loopback, t2.BoundPort), cts.Token);
        using var s2 = await acceptedTcs.Task.WaitAsync(cts.Token);

        int initialCwnd = s1.Cwnd;

        // Send 200 KB through Smart AIMD RUDP stream to observe cwnd growth
        byte[] payload = new byte[200 * 1024];
        Random.Shared.NextBytes(payload);

        var readTask = Task.Run(async () =>
        {
            byte[] buf = new byte[32768];
            int total = 0;
            while (total < payload.Length)
            {
                int n = await s2.ReadAsync(buf, cts.Token);
                if (n == 0) break;
                total += n;
            }
            return total;
        }, cts.Token);

        await s1.WriteAsync(payload, cts.Token);
        int readTotal = await readTask;

        Assert(readTotal == payload.Length, "All Smart RUDP bytes received");
        Assert(s1.Cwnd >= initialCwnd, $"Expected AIMD cwnd >= {initialCwnd}, got {s1.Cwnd}");
        Assert(s1.CurrentRtoMs is >= 40 and <= 1500, $"Expected RFC6298 RTO in [40..1500], got {s1.CurrentRtoMs}");
    }

    private static async Task TestMultiRoomConcurrentIsolationAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_multiroom_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            LanMessengerEngine CreateNode(string name, int basePort)
            {
                var cfg = new SettingsService(Path.Combine(root, name));
                var s = cfg.Load();
                s.DeviceId = $"multi-{name.ToLowerInvariant()}";
                s.DisplayName = $"Node{name}";
                s.DiscoveryPort = basePort;
                s.TcpListenPort = basePort + 1;
                s.UdpTransportPort = basePort + 2;
                s.DefaultSaveDirectory = Path.Combine(root, $"save_{name}");
                s.CreateSenderSubfolder = false;
                s.EnableEncryption = true;
                cfg.Save(s);
                var eng = new LanMessengerEngine(cfg);
                eng.Start();
                return eng;
            }

            using var nodeA = CreateNode("A", 46600);
            using var nodeB = CreateNode("B", 46610);
            using var nodeC = CreateNode("C", 46620);
            using var nodeD = CreateNode("D", 46630);

            var recvB = new List<string>();
            var recvC = new List<string>();
            var recvD = new List<string>();
            var recvAFromB = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var recvAFromC = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var recvAFromD = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            var fileDoneB = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fileDoneC = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fileDoneD = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);

            nodeB.MessageReceived += m => { if (m.Kind == ChatMessageKind.Text) lock (recvB) recvB.Add(m.Text); };
            nodeC.MessageReceived += m => { if (m.Kind == ChatMessageKind.Text) lock (recvC) recvC.Add(m.Text); };
            nodeD.MessageReceived += m => { if (m.Kind == ChatMessageKind.Text) lock (recvD) recvD.Add(m.Text); };

            nodeB.TransferUpdated += t => { if (t.State == TransferState.Completed && !t.IsOutgoing) fileDoneB.TrySetResult(t); };
            nodeC.TransferUpdated += t => { if (t.State == TransferState.Completed && !t.IsOutgoing) fileDoneC.TrySetResult(t); };
            nodeD.TransferUpdated += t => { if (t.State == TransferState.Completed && !t.IsOutgoing) fileDoneD.TrySetResult(t); };

            nodeA.MessageReceived += m =>
            {
                if (m.Kind != ChatMessageKind.Text) return;
                if (m.PeerDeviceId == "multi-b") recvAFromB.TrySetResult(m.Text);
                if (m.PeerDeviceId == "multi-c") recvAFromC.TrySetResult(m.Text);
                if (m.PeerDeviceId == "multi-d") recvAFromD.TrySetResult(m.Text);
            };

            var pB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort).DeviceId);
            var pC = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeC.BoundTcpPort, nodeC.BoundUdpTransportPort).DeviceId);
            var pD = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeD.BoundTcpPort, nodeD.BoundUdpTransportPort).DeviceId);

            // Create distinct files for B, C, D
            string fB = Path.Combine(root, "for_B.txt");
            string fC = Path.Combine(root, "for_C.txt");
            string fD = Path.Combine(root, "for_D.txt");
            await File.WriteAllTextAsync(fB, "Secret-File-B");
            await File.WriteAllTextAsync(fC, "Secret-File-C");
            await File.WriteAllTextAsync(fD, "Secret-File-D");

            // Send concurrently across all 3 rooms
            await Task.WhenAll(
                nodeA.SendTextAsync(pB.DeviceId, "Room-AB-Only"),
                nodeA.SendTextAsync(pC.DeviceId, "Room-AC-Only"),
                nodeA.SendTextAsync(pD.DeviceId, "Room-AD-Only"),
                nodeA.SendFilesOrFoldersAsync(pB.DeviceId, [fB]),
                nodeA.SendFilesOrFoldersAsync(pC.DeviceId, [fC]),
                nodeA.SendFilesOrFoldersAsync(pD.DeviceId, [fD])
            );

            var dB = await fileDoneB.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var dC = await fileDoneC.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var dD = await fileDoneD.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert(File.ReadAllText(dB.LocalPath) == "Secret-File-B", "B received only B's file");
            Assert(File.ReadAllText(dC.LocalPath) == "Secret-File-C", "C received only C's file");
            Assert(File.ReadAllText(dD.LocalPath) == "Secret-File-D", "D received only D's file");

            // Each peer replies back to A simultaneously
            await Task.WhenAll(
                nodeB.SendTextAsync("multi-a", "Reply-From-B"),
                nodeC.SendTextAsync("multi-a", "Reply-From-C"),
                nodeD.SendTextAsync("multi-a", "Reply-From-D")
            );

            Assert(await recvAFromB.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "Reply-From-B", "A received B reply in B room");
            Assert(await recvAFromC.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "Reply-From-C", "A received C reply in C room");
            Assert(await recvAFromD.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "Reply-From-D", "A received D reply in D room");

            Assert(recvB.SequenceEqual(["Room-AB-Only"]), "B saw zero cross-talk from C or D");
            Assert(recvC.SequenceEqual(["Room-AC-Only"]), "C saw zero cross-talk from B or D");
            Assert(recvD.SequenceEqual(["Room-AD-Only"]), "D saw zero cross-talk from B or C");

            // Verify A's SQLite chat history isolates each room independently
            Assert(nodeA.GetChatHistory("multi-b").Any(m => m.Text == "Room-AB-Only") &&
                   !nodeA.GetChatHistory("multi-b").Any(m => m.Text == "Room-AC-Only"), "Room AB isolated in A's DB");
            Assert(nodeA.GetChatHistory("multi-c").Any(m => m.Text == "Room-AC-Only") &&
                   !nodeA.GetChatHistory("multi-c").Any(m => m.Text == "Room-AD-Only"), "Room AC isolated in A's DB");
            Assert(nodeA.GetChatHistory("multi-d").Any(m => m.Text == "Room-AD-Only") &&
                   !nodeA.GetChatHistory("multi-d").Any(m => m.Text == "Room-AB-Only"), "Room AD isolated in A's DB");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestPeerRestartReconnectAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_restart_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "restart-aaaa"; // Smaller ID -> A outbound would normally win tie-breaker!
            sA.DisplayName = "NodeA";
            sA.DiscoveryPort = 46700;
            sA.TcpListenPort = 46701;
            sA.UdpTransportPort = 46702;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "restart-bbbb";
            sB.DisplayName = "NodeB";
            sB.DiscoveryPort = 46710;
            sB.TcpListenPort = 46711;
            sB.UdpTransportPort = 46712;
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            nodeA.Start();

            var firstMsgTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondMsgTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int msgCount = 0;
            nodeA.MessageReceived += m =>
            {
                if (m.Kind != ChatMessageKind.Text) return;
                if (Interlocked.Increment(ref msgCount) == 1)
                    firstMsgTcs.TrySetResult(m.Text);
                else
                    secondMsgTcs.TrySetResult(m.Text);
            };

            // 1. First lifecycle of B
            using (var nodeB1 = new LanMessengerEngine(cfgB))
            {
                nodeB1.Start();
                var peerB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB1.BoundTcpPort, nodeB1.BoundUdpTransportPort).DeviceId);
                await nodeB1.SendTextAsync(sA.DeviceId, "First-Session-Msg");
                Assert(await firstMsgTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "First-Session-Msg", "First session message arrived");
            }

            // Wait >3s so reconnect window triggers replacement cleanly (simulating peer restart)
            await Task.Delay(3200);

            // 2. Second lifecycle of B (restarted with same DeviceId)
            using (var nodeB2 = new LanMessengerEngine(cfgB))
            {
                nodeB2.Start();
                var peerA = nodeB2.AddManualPeer("127.0.0.1", nodeA.BoundTcpPort, nodeA.BoundUdpTransportPort);
                await nodeB2.ConnectPeerAsync(peerA.DeviceId);
                await nodeB2.SendTextAsync(sA.DeviceId, "After-Restart-Msg");
                Assert(await secondMsgTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "After-Restart-Msg", "Post-restart message arrived on Node A");
            }

            Assert(nodeA.GetChatHistory(sB.DeviceId).Count == 2, "Both pre-restart and post-restart messages stored in Node A chat room");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestForceUdpPreferenceAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_forceudp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "fudp-aaaa";
            sA.DiscoveryPort = 46800;
            sA.TcpListenPort = 46801;
            sA.UdpTransportPort = 46802;
            sA.TransportPreference = TransportPreference.ForceUdp;
            sA.DefaultSaveDirectory = Path.Combine(root, "saveA");
            sA.CreateSenderSubfolder = false;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "fudp-bbbb";
            sB.DiscoveryPort = 46810;
            sB.TcpListenPort = 46811;
            sB.UdpTransportPort = 46812;
            sB.DefaultSaveDirectory = Path.Combine(root, "saveB");
            sB.CreateSenderSubfolder = false;
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            using var nodeB = new LanMessengerEngine(cfgB);
            nodeA.Start();
            nodeB.Start();

            var msgTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fileTcs = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageReceived += m => { if (m.Kind == ChatMessageKind.Text) msgTcs.TrySetResult(m.Text); };
            nodeB.TransferUpdated += t => { if (t.State == TransferState.Completed && !t.IsOutgoing) fileTcs.TrySetResult(t); };

            // Even though nodeB's TCP port IS open and reachable, ForceUdp connects via Reliable UDP!
            var peerB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort).DeviceId);
            Assert(peerB.TransportMode == TransportMode.UdpReliable, $"Expected UdpReliable under ForceUdp, got {peerB.TransportMode}");

            await nodeA.SendTextAsync(peerB.DeviceId, "Forced-UDP-Text");
            Assert(await msgTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "Forced-UDP-Text", "Text delivered over forced UDP");

            string src = Path.Combine(root, "udp_only.bin");
            byte[] data = new byte[48_000];
            Random.Shared.NextBytes(data);
            await File.WriteAllBytesAsync(src, data);

            await nodeA.SendFilesOrFoldersAsync(peerB.DeviceId, [src]);
            var done = await fileTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert((await File.ReadAllBytesAsync(done.LocalPath)).SequenceEqual(data), "File delivered & SHA-256 verified over forced UDP");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestDiscoverySignalFilteringAndReplyAsync()
    {
        int discPort = 46910;
        var sA = new AppSettings { DeviceId = "wake-node-a", DisplayName = "WakeA", DiscoveryPort = discPort, TcpListenPort = 46911, UdpTransportPort = 46912 };
        var sB = new AppSettings { DeviceId = "wake-node-b", DisplayName = "WakeB", DiscoveryPort = discPort, TcpListenPort = 46921, UdpTransportPort = 46922 };
        var sC = new AppSettings { DeviceId = "wake-node-c", DisplayName = "WakeC", DiscoveryPort = discPort, TcpListenPort = 46931, UdpTransportPort = 46932 };

        using var discA = new UdpDiscoveryService(sA, (_, _) => { });
        using var discB = new UdpDiscoveryService(sB, (_, _) => { });
        using var discC = new UdpDiscoveryService(sC, (_, _) => { });

        var bGotRev = new TaskCompletionSource<DiscoveryPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cGotRevForB = false;

        discB.ReverseTcpRequested += (pkt, _) => { if (pkt.DeviceId == sA.DeviceId) bGotRev.TrySetResult(pkt); };
        discC.ReverseTcpRequested += (_, _) => { cGotRevForB = true; };

        discA.Start();
        discB.Start();
        discC.Start();

        // A sends REV_TCP_REQ targeted ONLY at B (via unicast + broadcast/multicast + ANNOUNCE-reply cache)
        await discA.SendReverseTcpRequestAsync(sB.DeviceId, "127.0.0.1", discPort);
        await discB.AnnounceNowAsync();

        var pkt = await bGotRev.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert(pkt.TargetDeviceId == sB.DeviceId, "B received targeted REV_TCP_REQ");
        await Task.Delay(150);
        Assert(!cGotRevForB, "Node C ignored REV_TCP_REQ targeted at Node B");
    }

    private static async Task TestTransferFailOnPeerDisconnectAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_xferfail_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "xfail-aaaa";
            sA.DiscoveryPort = 46950;
            sA.TcpListenPort = 46951;
            sA.UdpTransportPort = 46952;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "xfail-bbbb";
            sB.DiscoveryPort = 46960;
            sB.TcpListenPort = 46961;
            sB.UdpTransportPort = 46962;
            sB.AutoAcceptFiles = false; // Hold in Negotiating so we can drop B mid-offer
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            var nodeB = new LanMessengerEngine(cfgB);
            nodeA.Start();
            nodeB.Start();

            var offerSeenByB = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var failedOnA = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.IncomingApprovalRequired += _ => offerSeenByB.TrySetResult(true);
            nodeA.TransferUpdated += t => { if (t.IsOutgoing && t.State == TransferState.Failed) failedOnA.TrySetResult(t); };

            var peerB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort).DeviceId);
            string src = Path.Combine(root, "drop_test.bin");
            await File.WriteAllBytesAsync(src, new byte[4096]);

            await nodeA.SendFilesOrFoldersAsync(peerB.DeviceId, [src]);
            await offerSeenByB.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Peer B disconnects abruptly while transfer is Negotiating
            nodeB.Dispose();

            var failedItem = await failedOnA.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(failedItem.State == TransferState.Failed, "Outgoing transfer transitioned to Failed immediately on peer disconnect");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestRepeatedDisconnectPropagationToRemoteAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_discsync_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "dsync-aaaa";
            sA.DiscoveryPort = 46970;
            sA.TcpListenPort = 46971;
            sA.UdpTransportPort = 46972;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "dsync-bbbb";
            sB.DiscoveryPort = 46970;
            sB.TcpListenPort = 46981;
            sB.UdpTransportPort = 46982;
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            using var nodeB = new LanMessengerEngine(cfgB);
            nodeA.Start();
            nodeB.Start();

            for (int round = 1; round <= 5; round++)
            {
                var bDiscTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnBUpdated(PeerInfo p)
                {
                    if (p.DeviceId == sA.DeviceId && p.TransportMode == TransportMode.Disconnected)
                        bDiscTcs.TrySetResult(true);
                }
                nodeB.PeerUpdated += OnBUpdated;

                var pB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort).DeviceId);
                await Task.Delay(50);

                // A disconnects manually
                nodeA.DisconnectPeer(pB.DeviceId);

                // B MUST transition to Disconnected promptly (<2s) on every single round
                bool bDropped = await bDiscTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
                nodeB.PeerUpdated -= OnBUpdated;
                Assert(bDropped, $"Round {round}: Node B failed to disconnect promptly when Node A disconnected");
            }
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestSimultaneousConnectAndRudpEpochReconnectAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_halfopen_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Part A: Simultaneous dual-connect race over TCP (both click Connect at once across multiple rounds)
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "race-aaaa";
            sA.DisplayName = "NodeA";
            sA.DiscoveryPort = 46990;
            sA.TcpListenPort = 46991;
            sA.UdpTransportPort = 46992;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "race-bbbb";
            sB.DisplayName = "NodeB";
            sB.DiscoveryPort = 46990;
            sB.TcpListenPort = 47001;
            sB.UdpTransportPort = 47002;
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            using var nodeB = new LanMessengerEngine(cfgB);
            var diagTrace = new System.Collections.Concurrent.ConcurrentQueue<string>();
            nodeA.DiagnosticLogged += e => diagTrace.Enqueue($"[A:{e.Category}] {e.Message}");
            nodeB.DiagnosticLogged += e => diagTrace.Enqueue($"[B:{e.Category}] {e.Message}");
            nodeA.Start();
            nodeB.Start();

            try
            {
            for (int round = 1; round <= 4; round++)
            {
                var pBonA = nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort);
                var pAonB = nodeB.AddManualPeer("127.0.0.1", nodeA.BoundTcpPort, nodeA.BoundUdpTransportPort);

                var msgOnB = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var msgOnA = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnMsgB(ChatMessage m) { if (!m.IsOutgoing && m.Text.StartsWith($"tcp-ab-{round}:")) msgOnB.TrySetResult(m.Text); }
                void OnMsgA(ChatMessage m) { if (!m.IsOutgoing && m.Text.StartsWith($"tcp-ba-{round}:")) msgOnA.TrySetResult(m.Text); }
                nodeB.MessageReceived += OnMsgB;
                nodeA.MessageReceived += OnMsgA;

                var connectTasks = await Task.WhenAll(
                    nodeA.ConnectPeerAsync(pBonA.DeviceId),
                    nodeB.ConnectPeerAsync(pAonB.DeviceId));

                await Task.Delay(120);

                var peerB = nodeA.GetPeers().FirstOrDefault(p => p.DeviceId == sB.DeviceId);
                var peerA = nodeB.GetPeers().FirstOrDefault(p => p.DeviceId == sA.DeviceId);
                Assert(peerB is not null && peerB.TransportMode is TransportMode.TcpOutbound or TransportMode.TcpInbound,
                    $"Round {round}: A should see B connected via TCP, got {peerB?.TransportMode}");
                Assert(peerA is not null && peerA.TransportMode is TransportMode.TcpOutbound or TransportMode.TcpInbound,
                    $"Round {round}: B should see A connected via TCP, got {peerA?.TransportMode}");

                await nodeA.SendTextAsync(peerB!.DeviceId, $"tcp-ab-{round}:hello");
                await nodeB.SendTextAsync(peerA!.DeviceId, $"tcp-ba-{round}:world");

                string recvB = await msgOnB.Task.WaitAsync(TimeSpan.FromSeconds(5));
                string recvA = await msgOnA.Task.WaitAsync(TimeSpan.FromSeconds(5));
                nodeB.MessageReceived -= OnMsgB;
                nodeA.MessageReceived -= OnMsgA;

                Assert(recvB == $"tcp-ab-{round}:hello", "A->B text succeeded after simultaneous connect");
                Assert(recvA == $"tcp-ba-{round}:world", "B->A text succeeded after simultaneous connect");

                nodeA.DisconnectPeer(peerB.DeviceId);
                await Task.Delay(120);
            }

            // Part B: Simultaneous ForceUdp connect + RUDP new-epoch reconnect while prior stream is still open on peer
            nodeA.Settings.TransportPreference = TransportPreference.ForceUdp;
            nodeB.Settings.TransportPreference = TransportPreference.ForceUdp;

            var bUdp = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var aUdp = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageReceived += m => { if (!m.IsOutgoing && m.Text == "rudp-simultaneous-ab") bUdp.TrySetResult(m.Text); };
            nodeA.MessageReceived += m => { if (!m.IsOutgoing && m.Text == "rudp-simultaneous-ba") aUdp.TrySetResult(m.Text); };

            var udpManB = nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort);
            var udpManA = nodeB.AddManualPeer("127.0.0.1", nodeA.BoundTcpPort, nodeA.BoundUdpTransportPort);

            await Task.WhenAll(
                nodeA.ConnectPeerAsync(udpManB.DeviceId),
                nodeB.ConnectPeerAsync(udpManA.DeviceId));
            await Task.Delay(150);

            var peerUdpB = nodeA.GetPeers().First(p => p.DeviceId == sB.DeviceId);
            var peerUdpA = nodeB.GetPeers().First(p => p.DeviceId == sA.DeviceId);
            Assert(peerUdpB.TransportMode == TransportMode.UdpReliable, $"A expected UdpReliable, got {peerUdpB.TransportMode}");
            Assert(peerUdpA.TransportMode == TransportMode.UdpReliable, $"B expected UdpReliable, got {peerUdpA.TransportMode}");

            await nodeA.SendTextAsync(peerUdpB.DeviceId, "rudp-simultaneous-ab");
            await nodeB.SendTextAsync(peerUdpA.DeviceId, "rudp-simultaneous-ba");
            Assert(await bUdp.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "rudp-simultaneous-ab", "RUDP A->B delivered");
            Assert(await aUdp.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "rudp-simultaneous-ba", "RUDP B->A delivered");

            // Part C: Simulate abrupt restart on same UDP port without FIN reaching peer (new SYN epoch)
            using var rudpRawA = new ReliableUdpTransport(47021, (_, _) => { });
            using var rudpRawB = new ReliableUdpTransport(47022, (_, _) => { });
            var bFirstStreamTcs = new TaskCompletionSource<ReliableUdpStream>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bSecondStreamTcs = new TaskCompletionSource<ReliableUdpStream>(TaskCreationOptions.RunContinuationsAsynchronously);
            int incomingCount = 0;
            rudpRawB.IncomingSession += (_, st) =>
            {
                if (Interlocked.Increment(ref incomingCount) == 1) bFirstStreamTcs.TrySetResult(st);
                else bSecondStreamTcs.TrySetResult(st);
            };
            rudpRawA.Start();
            rudpRawB.Start();

            using var ctC = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var sFirst = await rudpRawA.ConnectAsync(new IPEndPoint(IPAddress.Loopback, rudpRawB.BoundPort), ctC.Token);
            using var bFirst = await bFirstStreamTcs.Task.WaitAsync(ctC.Token);
            await sFirst.WriteAsync(Encoding.UTF8.GetBytes("pkt1"), ctC.Token);

            // Reconnect from SAME port with new epoch while bFirst was NOT closed yet
            using var sSecond = await rudpRawA.ConnectAsync(new IPEndPoint(IPAddress.Loopback, rudpRawB.BoundPort), ctC.Token);
            using var bSecond = await bSecondStreamTcs.Task.WaitAsync(ctC.Token);
            await sSecond.WriteAsync(Encoding.UTF8.GetBytes("pkt2"), ctC.Token);

            byte[] rx = new byte[16];
            int n = await bSecond.ReadAsync(rx, ctC.Token);
            Assert(Encoding.UTF8.GetString(rx, 0, n) == "pkt2", "New-epoch RUDP SYN created fresh stream and delivered seq=0 data");
            }
            catch (Exception ex)
            {
                throw new Exception($"{ex.Message}\n--- Diag ---\n{string.Join("\n", diagTrace.TakeLast(30))}", ex);
            }
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static Task TestWhiteboardGeometryAndCutTransformAsync()
    {
        var template = new WhiteboardElement
        {
            AuthorDeviceId = "node-a",
            StrokeColorHex = "#EF4444",
            StrokeWidth = 4,
            BrushStyle = WhiteboardBrushStyle.Neon
        };

        // 1. Horizontal stroke from X=0..200 at Y=50 -> erase across middle (X=100, Y=50, R=20)
        var stroke = WhiteboardGeometry.CreateStrokeFromWorldPoints(template, [
            new WhiteboardPoint(0, 50),
            new WhiteboardPoint(100, 50),
            new WhiteboardPoint(200, 50)
        ]);

        var (cut, fragments) = WhiteboardGeometry.CutElementByEraserPath(
            stroke,
            [(100, 35), (100, 65)],
            eraserRadius: 20,
            authorDeviceId: "node-a");

        Assert(cut, "Stroke middle cut must detect intersection");
        Assert(fragments.Count == 2, $"Expected 2 split independent fragments, got {fragments.Count}");
        Assert(fragments[0].Id != stroke.Id && fragments[1].Id != stroke.Id && fragments[0].Id != fragments[1].Id,
            "Cut fragments must receive unique IDs");
        Assert(fragments[0].X < 10 && fragments[0].X + fragments[0].Width <= 82,
            $"Left fragment must terminate near X=80, got [{fragments[0].X:0.#}..{fragments[0].X + fragments[0].Width:0.#}]");
        Assert(fragments[1].X >= 118 && fragments[1].X + fragments[1].Width >= 198,
            $"Right fragment must start near X=120, got [{fragments[1].X:0.#}..{fragments[1].X + fragments[1].Width:0.#}]");
        Assert(fragments[0].BrushStyle == WhiteboardBrushStyle.Neon, "Cut fragments preserve rich brush style");

        // 2. Transform split fragment independently (Move + Resize + Rotate) + test Undo/Redo
        var doc = new WhiteboardDocument("peer-b");
        doc.CommitLocalElements("node-a", [stroke]);

        var beforeCut = stroke.Clone();
        var del = stroke.Clone();
        del.IsDeleted = true;
        doc.CommitLocalElements("node-a", [del, fragments[0], fragments[1]], [beforeCut]);
        Assert(doc.GetLiveElements().Count == 2, "Board should contain 2 live split fragments");

        var movedFrag = fragments[0].Clone();
        movedFrag.X += 40;
        movedFrag.Y += 30;
        movedFrag.Width *= 1.5;
        movedFrag.Height = 25;
        movedFrag.RotationDeg = 45;
        doc.CommitLocalElements("node-a", [movedFrag], [fragments[0]]);

        var liveMoved = doc.GetElement(movedFrag.Id);
        Assert(liveMoved is not null && Math.Abs(liveMoved.RotationDeg - 45) < 0.01 && liveMoved.Width > fragments[0].Width,
            "Split fragment retained independent move/resize/rotate transform");

        // Undo transform, then Undo geometric cut -> original uncut stroke is restored cleanly!
        doc.Undo("node-a");
        doc.Undo("node-a");
        var restored = doc.GetLiveElements();
        Assert(restored.Count == 1 && restored[0].Id == stroke.Id, "Double Undo restored original uncut stroke");

        doc.Redo("node-a");
        Assert(doc.GetLiveElements().Count == 2, "Redo re-applied geometric cut cleanly");

        return Task.CompletedTask;
    }

    private static async Task TestWhiteboardEncryptedSyncAndPackageAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_wb_sync_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "wb-aaaa";
            sA.DisplayName = "WBNodeA";
            sA.DiscoveryPort = 47050;
            sA.TcpListenPort = 47051;
            sA.UdpTransportPort = 47052;
            sA.EnableEncryption = true;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "wb-bbbb";
            sB.DisplayName = "WBNodeB";
            sB.DiscoveryPort = 47050;
            sB.TcpListenPort = 47061;
            sB.UdpTransportPort = 47062;
            sB.EnableEncryption = true;
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            using var nodeB = new LanMessengerEngine(cfgB);
            nodeA.Start();
            nodeB.Start();

            var opOnB = new TaskCompletionSource<WhiteboardOpMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var assetOnB = new TaskCompletionSource<WhiteboardAssetPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.WhiteboardOpReceived += (pid, op) => { if (pid == sA.DeviceId && op.OpType != WhiteboardOpType.StrokePreview) opOnB.TrySetResult(op); };
            nodeB.WhiteboardAssetReceived += (pid, a) => { if (pid == sA.DeviceId) assetOnB.TrySetResult(a); };

            var peerB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort).DeviceId);

            // A sends an image asset + editable text + rotated arrow over AES-256-GCM
            byte[] fakePng = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5, 6];
            string assetId = "img-asset-01";
            var boardA = nodeA.GetWhiteboard(peerB.DeviceId);
            boardA.StoreAsset(assetId, fakePng);
            await nodeA.SendWhiteboardAssetAsync(peerB.DeviceId, new WhiteboardAssetPayload
            {
                AssetId = assetId,
                Base64Data = Convert.ToBase64String(fakePng),
                Width = 320,
                Height = 200
            });

            var textEl = new WhiteboardElement
            {
                AuthorDeviceId = sA.DeviceId,
                Kind = WhiteboardElementKind.Text,
                X = 120,
                Y = 90,
                Width = 220,
                Height = 54,
                RotationDeg = 12,
                Text = "確認此架構圖",
                FontSize = 20,
                HasTextBackground = true
            };
            var imgEl = new WhiteboardElement
            {
                AuthorDeviceId = sA.DeviceId,
                Kind = WhiteboardElementKind.Image,
                X = 50,
                Y = 180,
                Width = 320,
                Height = 200,
                ImageAssetId = assetId
            };
            var commitOp = boardA.CommitLocalElements(sA.DeviceId, [textEl, imgEl]);
            await nodeA.SendWhiteboardOpAsync(peerB.DeviceId, commitOp);

            var recvAsset = await assetOnB.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var recvOp = await opOnB.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(recvAsset.AssetId == assetId, "Encrypted WhiteboardAsset received on B");
            Assert(recvOp.Elements.Count == 2, "Encrypted WhiteboardOp batch received on B");

            var boardB = nodeB.GetWhiteboard(sA.DeviceId);
            var bItems = boardB.GetLiveElements();
            Assert(bItems.Count == 2 && bItems.Any(x => x.Text == "確認此架構圖" && Math.Abs(x.RotationDeg - 12) < 0.01),
                "Node B board holds synced editable text + image");

            // Save as .ailswb ZIP package & reopen cleanly into fresh snapshot + assets
            string pkgPath = Path.Combine(root, "saved_board.ailswb");
            WhiteboardPackageStorage.SavePackage(pkgPath, boardB.CreateSnapshot(), boardB.SnapshotAssets());
            var (loadedSnap, loadedAssets) = WhiteboardPackageStorage.LoadPackage(pkgPath);

            Assert(loadedSnap.Elements.Count == 2, ".ailswb package restored all editable vector objects");
            Assert(loadedAssets.TryGetValue(assetId, out var loadedPng) && loadedPng.SequenceEqual(fakePng),
                ".ailswb package restored binary asset losslessly");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static void TestMediaPacketCrypto()
    {
        using var alice = new SessionCrypto();
        using var bob = new SessionCrypto();
        string salt = Guid.NewGuid().ToString("N");
        alice.DeriveSessionKeys(bob.LocalPublicKeySpki, "devA", "devB", salt);
        bob.DeriveSessionKeys(alice.LocalPublicKeySpki, "devB", "devA", salt);

        using var mAlice = alice.CreateMediaCrypto() ?? throw new Exception("Media crypto null");
        using var mBob = bob.CreateMediaCrypto() ?? throw new Exception("Media crypto null");

        byte[] p1 = Encoding.UTF8.GetBytes("video-frame-1");
        byte[] p2 = Encoding.UTF8.GetBytes("video-frame-2");
        byte[] e1 = mAlice.Encrypt(p1);
        byte[] e2 = mAlice.Encrypt(p2);

        // Out-of-order decryption (UDP reordering)
        Assert(mBob.Decrypt(e2).SequenceEqual(p2), "Bob decrypted out-of-order packet 2");
        Assert(mBob.Decrypt(e1).SequenceEqual(p1), "Bob decrypted packet 1");

        e1[^1] ^= 0x55;
        bool threw = false;
        try { mBob.Decrypt(e1); } catch (CryptographicException) { threw = true; }
        Assert(threw, "Tampered media ciphertext must fail authentication");
    }

    private static async Task TestCallSignalingAndMediaTransportAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_media_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "call-node-A";
            sA.DisplayName = "CallerA";
            sA.EnableEncryption = true;
            sA.DiscoveryPort = 0;
            sA.TcpListenPort = 0;
            sA.UdpTransportPort = 0;
            sA.MediaUdpPort = 0;
            sA.MediaTcpPort = 0;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "call-node-B";
            sB.DisplayName = "CalleeB";
            sB.EnableEncryption = true;
            sB.DiscoveryPort = 0;
            sB.TcpListenPort = 0;
            sB.UdpTransportPort = 0;
            sB.MediaUdpPort = 0;
            sB.MediaTcpPort = 0;
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            using var nodeB = new LanMessengerEngine(cfgB);
            nodeA.Start();
            nodeB.Start();

            var inviteTcs = new TaskCompletionSource<CallInvitePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var acceptTcs = new TaskCompletionSource<CallAcceptPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var udpVideoTcs = new TaskCompletionSource<ReceivedMediaFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tcpAudioTcs = new TaskCompletionSource<ReceivedMediaFrame>(TaskCreationOptions.RunContinuationsAsynchronously);

            nodeB.CallInviteReceived += (pid, inv) => { if (pid == sA.DeviceId) inviteTcs.TrySetResult(inv); };
            nodeA.CallAccepted += (pid, acc) => { if (pid == sB.DeviceId) acceptTcs.TrySetResult(acc); };
            nodeB.MediaTransport.FrameReceived += f =>
            {
                if (f.StreamKind == MediaStreamKind.Video) udpVideoTcs.TrySetResult(f);
                else if (f.StreamKind == MediaStreamKind.Audio) tcpAudioTcs.TrySetResult(f);
            };

            var peerB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort).DeviceId);
            string callId = Guid.NewGuid().ToString("N");

            await nodeA.SendCallInviteAsync(peerB.DeviceId, new CallInvitePayload
            {
                CallId = callId,
                VideoEnabled = true,
                AudioEnabled = true,
                Transport = "Udp",
                VideoCodec = "H264",
                AudioCodec = "Opus"
            });

            var recvInvite = await inviteTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(recvInvite.CallId == callId && recvInvite.MediaUdpPort == nodeA.BoundMediaUdpPort, "CallInvite delivered with Media ports");

            var sessA = nodeA.GetActivePeerSession(peerB.DeviceId)!;
            var sessB = nodeB.GetActivePeerSession(sA.DeviceId)!;

            nodeB.MediaTransport.RegisterCall(callId, IPAddress.Loopback, recvInvite.MediaUdpPort, recvInvite.MediaTcpPort, MediaTransportProtocol.Udp, sessB.CreateMediaCrypto(), connectTcpOutbound: false);
            await nodeB.SendCallAcceptAsync(sA.DeviceId, new CallAcceptPayload
            {
                CallId = callId,
                VideoEnabled = true,
                AudioEnabled = true,
                Transport = "Udp",
                VideoCodec = "H264",
                AudioCodec = "Opus"
            });

            var recvAccept = await acceptTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            nodeA.MediaTransport.RegisterCall(callId, IPAddress.Loopback, recvAccept.MediaUdpPort, recvAccept.MediaTcpPort, MediaTransportProtocol.Udp, sessA.CreateMediaCrypto(), connectTcpOutbound: false);

            // Send large multi-fragment UDP video frame (48 KB > 40 MTU chunks) encrypted with AES-256-GCM
            byte[] fakeKeyframe = new byte[48 * 1024];
            Random.Shared.NextBytes(fakeKeyframe);
            await nodeA.MediaTransport.SendMediaFrameAsync(callId, MediaStreamKind.Video, (byte)VideoCodecType.H264, isKeyframe: true, 1000, fakeKeyframe);

            var rxVideo = await udpVideoTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxVideo.IsKeyframe && rxVideo.Payload.SequenceEqual(fakeKeyframe), "Encrypted fragmented UDP video keyframe reconstructed losslessly");

            // Switch live to TCP and send audio frame over dedicated Media TCP socket
            nodeB.MediaTransport.UpdateCallProtocol(callId, MediaTransportProtocol.Tcp, connectTcpOutbound: false);
            nodeA.MediaTransport.UpdateCallProtocol(callId, MediaTransportProtocol.Tcp, connectTcpOutbound: true);
            await Task.Delay(250);

            byte[] fakeOpus = Encoding.UTF8.GetBytes("opus-audio-packet-20ms");
            await nodeA.MediaTransport.SendMediaFrameAsync(callId, MediaStreamKind.Audio, (byte)AudioCodecType.Opus, isKeyframe: true, 1020, fakeOpus);

            var rxAudio = await tcpAudioTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxAudio.Payload.SequenceEqual(fakeOpus), "Encrypted Media TCP audio packet received cleanly");

            nodeA.MediaTransport.UnregisterCall(callId);
            nodeB.MediaTransport.UnregisterCall(callId);
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static void TestMediaSettingsPersistence()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ails_mcfg_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new SettingsService(tempDir);
            var s = svc.Load();
            Assert(!s.ShareSystemAudioDefault, "ShareSystemAudioDefault defaults to false for privacy");
            Assert(!s.KeepRecalledFilesOnDisk, "KeepRecalledFilesOnDisk defaults to false");
            Assert(!s.ConfirmBeforeRecallOrDelete, "ConfirmBeforeRecallOrDelete defaults to false");
            s.MediaTransport = MediaTransportProtocol.Tcp;
            s.PreferredVideoCodec = VideoCodecType.H265;
            s.PreferredAudioCodec = AudioCodecType.Aac;
            s.VideoBitrateKbps = 4800;
            s.VideoResolution = VideoResolutionPreset.P1080;
            s.VideoFps = 60;
            s.EnableHardwareAccel = false;
            s.EnableAudioAec = true;
            s.ShareSystemAudioDefault = true;
            s.SystemAudioVolume = 0.75;
            s.EmojiStayOpen = true;
            s.RecentEmojis = ["🚀", "👍", "❤️"];
            s.MediaUdpPort = 46001;
            s.MediaTcpPort = 46002;
            svc.Save(s);

            var s2 = new SettingsService(tempDir).Load();
            Assert(s2.MediaTransport == MediaTransportProtocol.Tcp, "MediaTransport persisted");
            Assert(s2.PreferredVideoCodec == VideoCodecType.H265, "PreferredVideoCodec persisted");
            Assert(s2.PreferredAudioCodec == AudioCodecType.Aac, "PreferredAudioCodec persisted");
            Assert(s2.VideoBitrateKbps == 4800, "VideoBitrateKbps persisted");
            Assert(s2.VideoResolution == VideoResolutionPreset.P1080, "VideoResolution persisted");
            Assert(s2.VideoFps == 60, "VideoFps persisted");
            Assert(!s2.EnableHardwareAccel, "EnableHardwareAccel persisted");
            Assert(s2.ShareSystemAudioDefault && Math.Abs(s2.SystemAudioVolume - 0.75) < 0.01, "SystemAudio settings persisted");
            Assert(s2.EmojiStayOpen && s2.RecentEmojis.SequenceEqual(["🚀", "👍", "❤️"]), "Emoji settings persisted");
            Assert(s2.MediaUdpPort == 46001 && s2.MediaTcpPort == 46002, "Media ports persisted");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestDebugLoggerPersistence()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ails_dbglog_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new SettingsService(tempDir);
            var s = svc.Load();
            Assert(s.EnableDebugLog, "EnableDebugLog must default to true");

            using (var logger = new AppDebugLogger(tempDir, s.EnableDebugLog))
            {
                logger.Write("CALL", "Line1-Enabled");
                logger.IsEnabled = false;
                logger.Write("CALL", "Line2-Disabled");
                logger.IsEnabled = true;
                logger.Write("CALL", "Line3-Reenabled");
                logger.Flush();
                using var fs = new FileStream(logger.CurrentLogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                string text = sr.ReadToEnd();
                Assert(text.Contains("Line1-Enabled") && !text.Contains("Line2-Disabled") && text.Contains("Line3-Reenabled"),
                    "AppDebugLogger honors EnableDebugLog toggle and auto-flushes");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static async Task TestRecallResendAndLocalDeleteAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_recall_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "rc-aaaa";
            sA.DisplayName = "NodeA";
            sA.DefaultSaveDirectory = Path.Combine(root, "A_dl");
            sA.DiscoveryPort = 47210;
            sA.TcpListenPort = 47211;
            sA.UdpTransportPort = 47212;
            cfgA.Save(sA);

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "rc-bbbb";
            sB.DisplayName = "NodeB";
            sB.DefaultSaveDirectory = Path.Combine(root, "B_dl");
            sB.DiscoveryPort = 47220;
            sB.TcpListenPort = 47221;
            sB.UdpTransportPort = 47222;
            sB.AutoAcceptFiles = true;
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            var nodeB = new LanMessengerEngine(cfgB);
            nodeA.Start();
            nodeB.Start();

            var peerB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort).DeviceId);

            // 1. Send two text messages
            var rxText1 = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rxText2 = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rxKeep = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageReceived += m =>
            {
                if (m.Text == "secret-msg-1") rxText1.TrySetResult(m);
                else if (m.Text == "offline-recall-2") rxText2.TrySetResult(m);
                else if (m.Text == "keep-on-peer-3") rxKeep.TrySetResult(m);
            };

            var m1 = await nodeA.SendTextAsync(peerB.DeviceId, "secret-msg-1");
            var m2 = await nodeA.SendTextAsync(peerB.DeviceId, "offline-recall-2");
            var mKeep = await nodeA.SendTextAsync(peerB.DeviceId, "keep-on-peer-3");
            await rxText1.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await rxText2.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await rxKeep.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert(nodeB.SearchChatMessages(sA.DeviceId, "secret-msg-1").Count == 1, "B finds m1 before recall");

            // 2. Online both-side recall of text m1
            var bRecalledTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageRecalled += (_, mid) => { if (mid == m1.Id) bRecalledTcs.TrySetResult(mid); };

            bool okRecall1 = await nodeA.RecallMessageAsync(peerB.DeviceId, m1.Id);
            Assert(okRecall1, "RecallMessageAsync returned true");
            await bRecalledTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var aMsg1 = nodeA.GetChatHistory(peerB.DeviceId).First(x => x.Id == m1.Id);
            var bMsg1 = nodeB.GetChatHistory(sA.DeviceId).First(x => x.Id == m1.Id);
            Assert(aMsg1.IsRecalled && string.IsNullOrEmpty(aMsg1.Text), "A cleared text & marked IsRecalled");
            Assert(bMsg1.IsRecalled && string.IsNullOrEmpty(bMsg1.Text), "B cleared text & marked IsRecalled");
            Assert(nodeB.SearchChatMessages(sA.DeviceId, "secret-msg-1").Count == 0, "B FTS/search no longer finds recalled text");

            // 3. Online recall of file (default KeepRecalledFilesOnDisk == false -> file removed on B)
            string srcFile = Path.Combine(root, "recall_doc.txt");
            await File.WriteAllTextAsync(srcFile, "sensitive file data");
            var bFileDone = new TaskCompletionSource<FileTransferItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.TransferUpdated += t => { if (!t.IsOutgoing && t.State == TransferState.Completed) bFileDone.TrySetResult(t); };
            await nodeA.SendFilesOrFoldersAsync(peerB.DeviceId, [srcFile]);
            var doneItem = await bFileDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(File.Exists(doneItem.LocalPath), "B downloaded file exists prior to recall");

            var bFileMsg = nodeB.GetChatHistory(sA.DeviceId).First(x => x.TransferId == doneItem.TransferId);
            var aFileMsg = nodeA.GetChatHistory(peerB.DeviceId).First(x => x.TransferId == doneItem.TransferId);
            var bFileRecalled = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageRecalled += (_, mid) => { if (mid == bFileMsg.Id) bFileRecalled.TrySetResult(mid); };

            await nodeA.RecallMessageAsync(peerB.DeviceId, aFileMsg.Id);
            await bFileRecalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(bFileMsg.IsRecalled && !File.Exists(doneItem.LocalPath), "Default KeepRecalledFilesOnDisk=false removes recalled file on receiver");

            // 4. Local-only delete on A does NOT affect B
            Assert(nodeA.DeleteMessageLocally(peerB.DeviceId, mKeep.Id), "Local delete removed mKeep from A");
            Assert(nodeA.GetChatHistory(peerB.DeviceId).All(x => x.Id != mKeep.Id), "mKeep gone on A");
            Assert(nodeB.GetChatHistory(sA.DeviceId).Any(x => x.Id == mKeep.Id && !x.IsRecalled), "mKeep untouched on B");

            // 5. Offline recall queues & replays upon B reconnect, plus Failed text resend
            nodeB.Dispose();
            await Task.Delay(150);

            bool okOfflineRecall = await nodeA.RecallMessageAsync(peerB.DeviceId, m2.Id);
            Assert(okOfflineRecall, "Offline recall accepted on A while B is offline");

            bool sendFailedAsExpected = false;
            try { await nodeA.SendTextAsync(peerB.DeviceId, "retry-after-reconnect"); }
            catch { sendFailedAsExpected = true; }
            Assert(sendFailedAsExpected, "Text send while peer offline fails and marks Failed");
            var failedMsg = nodeA.GetChatHistory(peerB.DeviceId).Last(x => x.Text == "retry-after-reconnect");
            Assert(failedMsg.DeliveryState == MessageDeliveryState.Failed, "Failed message persisted as Failed");

            using var nodeB2 = new LanMessengerEngine(cfgB);
            var b2RecalledM2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var b2GotResent = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB2.MessageRecalled += (_, mid) => { if (mid == m2.Id) b2RecalledM2.TrySetResult(true); };
            nodeB2.MessageReceived += m => { if (m.Id == failedMsg.Id) b2GotResent.TrySetResult(m); };
            nodeB2.Start();

            await nodeA.ConnectPeerAsync(peerB.DeviceId);
            await b2RecalledM2.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(nodeB2.GetChatHistory(sA.DeviceId).First(x => x.Id == m2.Id).IsRecalled, "Pending offline recall synced automatically after B reconnect");

            var resent = await nodeA.ResendFailedTextMessageAsync(peerB.DeviceId, failedMsg.Id);
            Assert(resent is not null && resent.Id == failedMsg.Id, "ResendFailedTextMessageAsync sent using original message Id");
            var rxResent = await b2GotResent.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxResent.Text == "retry-after-reconnect", "B received resent failed text cleanly");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestMessageReactionsSyncAndPersistenceAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_test_rx_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cfgA = new SettingsService(Path.Combine(root, "A"));
            var sA = cfgA.Load();
            sA.DeviceId = "rx-aaaa";
            sA.DisplayName = "NodeA";
            sA.DiscoveryPort = 47310;
            sA.TcpListenPort = 47311;
            sA.UdpTransportPort = 47312;
            sA.DefaultEmojiSkinTone = "🏼";
            cfgA.Save(sA);
            Assert(cfgA.Load().DefaultEmojiSkinTone == "🏼", "DefaultEmojiSkinTone persisted");

            var cfgB = new SettingsService(Path.Combine(root, "B"));
            var sB = cfgB.Load();
            sB.DeviceId = "rx-bbbb";
            sB.DisplayName = "NodeB";
            sB.DiscoveryPort = 47320;
            sB.TcpListenPort = 47321;
            sB.UdpTransportPort = 47322;
            cfgB.Save(sB);

            using var nodeA = new LanMessengerEngine(cfgA);
            var nodeB = new LanMessengerEngine(cfgB);
            nodeA.Start();
            nodeB.Start();

            var peerB = await nodeA.ConnectPeerAsync(nodeA.AddManualPeer("127.0.0.1", nodeB.BoundTcpPort, nodeB.BoundUdpTransportPort).DeviceId);

            var rxMsgTcs = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageReceived += m => { if (m.Text == "react-target") rxMsgTcs.TrySetResult(m); };
            var msgA = await nodeA.SendTextAsync(peerB.DeviceId, "react-target");
            await rxMsgTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 1. Add reaction 👍 from A -> synced to B
            var bRx1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageReactionUpdated += (_, mid) => { if (mid == msgA.Id) bRx1.TrySetResult(true); };
            Assert(await nodeA.SetMessageReactionAsync(peerB.DeviceId, msgA.Id, "👍"), "A added 👍");
            await bRx1.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(nodeB.GetChatHistory(sA.DeviceId).First(x => x.Id == msgA.Id).Reactions.Any(r => r.ReactorDeviceId == sA.DeviceId && r.Emoji == "👍"),
                "B received A's 👍");

            // 2. B also reacts 👍 -> 2 distinct entries
            var aRxFromB = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeA.MessageReactionUpdated += (_, mid) => { if (mid == msgA.Id) aRxFromB.TrySetResult(true); };
            Assert(await nodeB.SetMessageReactionAsync(sA.DeviceId, msgA.Id, "👍"), "B added 👍");
            await aRxFromB.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(nodeA.GetChatHistory(peerB.DeviceId).First(x => x.Id == msgA.Id).Reactions.Count == 2,
                "Both A and B reactions coexist");

            // 3. A modifies 👍 -> ❤️ (1 reaction per user per message!)
            var bRxMod = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageReactionUpdated += (_, mid) => { if (mid == msgA.Id) bRxMod.TrySetResult(true); };
            await Task.Delay(15);
            Assert(await nodeA.SetMessageReactionAsync(peerB.DeviceId, msgA.Id, "❤️"), "A replaced 👍 with ❤️");
            await bRxMod.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var bReacts = nodeB.GetChatHistory(sA.DeviceId).First(x => x.Id == msgA.Id).Reactions;
            Assert(bReacts.Count == 2 &&
                   bReacts.First(r => r.ReactorDeviceId == sA.DeviceId).Emoji == "❤️" &&
                   bReacts.First(r => r.ReactorDeviceId == sB.DeviceId).Emoji == "👍",
                "Replacing keeps 1 reaction per user and preserves peer's reaction");

            // 4. B deletes own reaction
            var aRxDel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeA.MessageReactionUpdated += (_, mid) => { if (mid == msgA.Id) aRxDel.TrySetResult(true); };
            await Task.Delay(15);
            Assert(await nodeB.SetMessageReactionAsync(sA.DeviceId, msgA.Id, ""), "B removed own reaction");
            await aRxDel.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var aReacts = nodeA.GetChatHistory(peerB.DeviceId).First(x => x.Id == msgA.Id).Reactions;
            Assert(aReacts.Count == 1 && aReacts[0].ReactorDeviceId == sA.DeviceId && aReacts[0].Emoji == "❤️",
                "Only A's ❤️ remains after B removes own reaction");

            // 5. SQLite LWW check + persistence reload
            using (var dbCheck = new SqliteDatabaseStore(Path.Combine(root, "A")))
            {
                var olderTs = DateTime.UtcNow.AddMinutes(-5);
                dbCheck.UpsertReaction(msgA.Id, sA.DeviceId, "😮", olderTs);
                var reloaded = dbCheck.LoadMessages(peerB.DeviceId).First(x => x.Id == msgA.Id);
                Assert(reloaded.Reactions.Count == 1 && reloaded.Reactions[0].Emoji == "❤️",
                    "Older timestamp reaction ignored by SQLite LWW guard");
            }

            // 6. Offline reaction change queued & flushed when B reconnects
            nodeB.Dispose();
            await Task.Delay(150);
            Assert(await nodeA.SetMessageReactionAsync(peerB.DeviceId, msgA.Id, "😆"), "A updated reaction offline to 😆");

            using var nodeB2 = new LanMessengerEngine(cfgB);
            var b2GotRx = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB2.MessageReactionUpdated += (_, mid) => { if (mid == msgA.Id) b2GotRx.TrySetResult(true); };
            nodeB2.Start();

            await nodeA.ConnectPeerAsync(peerB.DeviceId);
            await b2GotRx.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(nodeB2.GetChatHistory(sA.DeviceId).First(x => x.Id == msgA.Id).Reactions.Any(r => r.ReactorDeviceId == sA.DeviceId && r.Emoji == "😆"),
                "Offline reaction change synced automatically after B reconnect");

            // 7. Recalling message clears reactions on both sides and rejects new reactions
            var b2Recalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB2.MessageRecalled += (_, mid) => { if (mid == msgA.Id) b2Recalled.TrySetResult(true); };
            Assert(await nodeA.RecallMessageAsync(peerB.DeviceId, msgA.Id), "Recall succeeded");
            await b2Recalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(nodeA.GetChatHistory(peerB.DeviceId).First(x => x.Id == msgA.Id).Reactions.Count == 0, "A reactions cleared on recall");
            Assert(nodeB2.GetChatHistory(sA.DeviceId).First(x => x.Id == msgA.Id).Reactions.Count == 0, "B reactions cleared on recall");
            Assert(!await nodeA.SetMessageReactionAsync(peerB.DeviceId, msgA.Id, "👍"), "Cannot react to recalled message");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestBroadcastUdpProtocolAndForcedEncryptionAsync()
    {
        // 1. Packet encode/decode + CRC tamper check + Tag computation
        ulong tagA = BroadcastUdpTransport.ComputeDeviceTag("dev-alice");
        ulong tagB = BroadcastUdpTransport.ComputeDeviceTag("dev-bob");
        ulong tagC = BroadcastUdpTransport.ComputeDeviceTag("dev-charlie");
        Assert(tagA != tagB && tagB != tagC, "Device tags must differ");

        byte[] samplePayload = Encoding.UTF8.GetBytes("hello-broadcast-rb");
        byte[] raw = BroadcastUdpTransport.BuildPacket(
            BroadcastRudpPacketType.Data, BroadcastUdpTransport.RouteMulticast, tagA, tagB, 42, 7, 3, 0x5, samplePayload);
        Assert(BroadcastUdpTransport.TryParsePacket(raw, out var pType, out byte pRoute, out ulong pSrc, out ulong pDst,
            out uint pEpoch, out uint pSeq, out uint pAck, out uint pSack, out byte[] pPayload), "Valid RB packet parsed");
        Assert(pType == BroadcastRudpPacketType.Data && pRoute == BroadcastUdpTransport.RouteMulticast &&
               pSrc == tagA && pDst == tagB && pEpoch == 42 && pSeq == 7 && pAck == 3 && pSack == 0x5 &&
               pPayload.SequenceEqual(samplePayload), "RB packet fields match");

        raw[^1] ^= 0xFF;
        Assert(!BroadcastUdpTransport.TryParsePacket(raw, out _, out _, out _, out _, out _, out _, out _, out _, out _),
            "Corrupted CRC32 RB packet must be rejected");

        // 2. Simulated corporate AP bus: echoes back to sender, delivers to bystander C, optionally drops multicast & some data packets
        var mcastIp = IPAddress.Parse("239.255.45.78");
        var bcastIp = IPAddress.Broadcast;
        bool blockMulticast = false;
        int dropEveryNthData = 0;
        int dataCounter = 0;
        var nodes = new List<BroadcastUdpTransport>();

        Task BusSend(byte[] bytes, IPEndPoint ep)
        {
            if (blockMulticast && ep.Address.Equals(mcastIp))
                return Task.CompletedTask;

            if (bytes.Length >= BroadcastUdpTransport.HeaderSize && bytes[2] == (byte)BroadcastRudpPacketType.Data && dropEveryNthData > 0)
            {
                if ((Interlocked.Increment(ref dataCounter) % dropEveryNthData) == 0)
                    return Task.CompletedTask;
            }

            var fakeFrom = new IPEndPoint(IPAddress.Parse("10.96.204.18"), ep.Port);
            var copy = (byte[])bytes.Clone();
            _ = Task.Run(() =>
            {
                foreach (var n in nodes.ToArray())
                    n.ProcessIncomingDatagram(copy, fakeFrom);
            });
            return Task.CompletedTask;
        }

        using var tA = new BroadcastUdpTransport("dev-alice", 45678, BusSend, () => 512, (_, _) => { }, mcastIp, bcastIp);
        using var tB = new BroadcastUdpTransport("dev-bob", 45678, BusSend, () => 512, (_, _) => { }, mcastIp, bcastIp);
        using var tC = new BroadcastUdpTransport("dev-charlie", 45678, BusSend, () => 512, (_, _) => { }, mcastIp, bcastIp);
        nodes.AddRange([tA, tB, tC]);

        bool charlieGotSession = false;
        tC.IncomingSession += (_, _) => charlieGotSession = true;

        var bIncoming = new TaskCompletionSource<BroadcastUdpStream>(TaskCreationOptions.RunContinuationsAsynchronously);
        tB.IncomingSession += (_, s) => bIncoming.TrySetResult(s);

        tA.Start();
        tB.Start();
        tC.Start();

        // 2a. When both MULTICAST & LIMITED_BCAST work, must pick MULTICAST
        using (var sA = await tA.ConnectAsync("dev-bob", CancellationToken.None))
        using (var sB = await bIncoming.Task.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Assert(sA.ActiveRoute == BroadcastUdpTransport.RouteMulticast, $"Expected MULTICAST, got {sA.RouteLabel}");
            Assert(!charlieGotSession, "Bystander C must ignore packets with another DstTag");

            // Mandatory encryption check even when BOTH peers have EnableEncryption = false
            var cfgA = new AppSettings { DeviceId = "dev-alice", DisplayName = "Alice", EnableEncryption = false };
            var cfgB = new AppSettings { DeviceId = "dev-bob", DisplayName = "Bob", EnableEncryption = false };
            using var sessA = new PeerSession(sA, sA, TransportMode.UdpBroadcast, cfgA, (_, _) => { });
            using var sessB = new PeerSession(sB, sB, TransportMode.UdpBroadcast, cfgB, (_, _) => { });

            var hsB = sessB.PerformHandshakeAsync(isInitiator: false, CancellationToken.None);
            var hsA = sessA.PerformHandshakeAsync(isInitiator: true, CancellationToken.None);
            await Task.WhenAll(hsA, hsB).WaitAsync(TimeSpan.FromSeconds(5));

            Assert(sessA.IsEncrypted && sessB.IsEncrypted, "Broadcast/Multicast session MUST force AES-256-GCM even when EnableEncryption=false");

            // Transfer 24 KB with simulated 20% packet loss
            dropEveryNthData = 5;
            var expected = new byte[24 * 1024];
            RandomNumberGenerator.Fill(expected);
            var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            sessB.FrameReceived += (_, fType, payload) =>
            {
                if (fType == FrameType.FileChunk)
                    received.TrySetResult(payload);
                return Task.CompletedTask;
            };

            await sessA.SendFileChunkAsync(expected);
            byte[] actual = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert(actual.SequenceEqual(expected), "24KB encrypted payload must arrive intact over lossy Broadcast RUDP");
            Assert(sA.PacketsRetransmitted > 0, "Expected retransmissions under 20% simulated packet loss");
        }

        // 2b. When MULTICAST is blocked, must fall back cleanly to LIMITED_BCAST
        blockMulticast = true;
        dropEveryNthData = 0;
        bIncoming = new TaskCompletionSource<BroadcastUdpStream>(TaskCreationOptions.RunContinuationsAsynchronously);
        tB.IncomingSession += (_, s) => bIncoming.TrySetResult(s);

        using (var sA2 = await tA.ConnectAsync("dev-bob", CancellationToken.None))
        using (var sB2 = await bIncoming.Task.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Assert(sA2.ActiveRoute == BroadcastUdpTransport.RouteLimitedBroadcast, $"Expected LIMITED_BCAST fallback, got {sA2.RouteLabel}");
            Assert(!charlieGotSession, "Bystander C must still ignore LIMITED_BCAST packets for Bob");
        }
    }

    private static async Task TestBroadcastUdpSettingsAndCallGuardAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_test_brudp_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new SettingsService(root);
            var s = svc.Load();
            s.TransportPreference = TransportPreference.BroadcastUdp;
            s.BroadcastRateLimitKBps = 96;
            svc.Save(s);

            var reloaded = svc.Load();
            Assert(reloaded.TransportPreference == TransportPreference.BroadcastUdp, "BroadcastUdp preference persisted");
            Assert(reloaded.BroadcastRateLimitKBps == 96, "BroadcastRateLimitKBps default 96 persisted");
            Assert(reloaded.BroadcastMinCwnd == 4 && reloaded.BroadcastInitialCwnd == 8 && reloaded.BroadcastMaxCwnd == 24 &&
                   reloaded.BroadcastMinRtoMs == 450 && reloaded.BroadcastMaxRtoMs == 3000 && reloaded.BroadcastRtoMarginMs == 150,
                "BroadcastRudp tuning defaults must match Wi-Fi DTIM-safe values");

            // Verify clamping handles inverted bounds safely
            var badTuning = BroadcastRudpTuning.FromSettings(new AppSettings
            {
                BroadcastMinCwnd = 50,
                BroadcastInitialCwnd = 2,
                BroadcastMaxCwnd = 1,
                BroadcastMinRtoMs = 5000,
                BroadcastMaxRtoMs = 100,
                BroadcastRtoMarginMs = -10
            });
            Assert(badTuning.MinCwnd <= badTuning.InitialCwnd && badTuning.InitialCwnd <= badTuning.MaxCwnd &&
                   badTuning.MinRtoMs <= badTuning.MaxRtoMs && badTuning.RtoMarginMs >= 50,
                "BroadcastRudpTuning.Clamped must maintain safe invariants");

            // EnsurePeerSessionAsync & Auto fallback using localhost Broadcast RUDP on same DiscoveryPort
            // with unreachable TCP/RUDP ports on peer A so Auto must fall back to Broadcast/Multicast RUDP
            string dirA = Path.Combine(root, "A");
            string dirB = Path.Combine(root, "B");
            var cfgA = new SettingsService(dirA);
            var cfgB = new SettingsService(dirB);
            var sa = cfgA.Load();
            var sb = cfgB.Load();
            int discPort = 47890;
            sa.DisplayName = "BR-A";
            sb.DisplayName = "BR-B";
            sa.DiscoveryPort = discPort;
            sb.DiscoveryPort = discPort;
            sa.TcpListenPort = 47891;
            sb.TcpListenPort = 47892;
            sa.UdpTransportPort = 47893;
            sb.UdpTransportPort = 47894;
            sa.EnableEncryption = false; // Verify mandatory encryption overrides this in BroadcastUdp
            sb.EnableEncryption = false;
            sa.TransportPreference = TransportPreference.BroadcastUdp;
            sb.TransportPreference = TransportPreference.BroadcastUdp;
            sa.BroadcastRateLimitKBps = 256;
            sb.BroadcastRateLimitKBps = 256;
            cfgA.Save(sa);
            cfgB.Save(sb);

            using var nodeA = new LanMessengerEngine(cfgA);
            using var nodeB = new LanMessengerEngine(cfgB);
            var peerSeen = new TaskCompletionSource<PeerInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeA.PeerUpdated += p => { if (p.DeviceId == sb.DeviceId && p.IsOnline) peerSeen.TrySetResult(p); };

            nodeA.Start();
            nodeB.Start();

            await peerSeen.Task.WaitAsync(TimeSpan.FromSeconds(6));

            var gotMsg = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeB.MessageReceived += m => { if (m.PeerDeviceId == sa.DeviceId) gotMsg.TrySetResult(m.Text); };

            await nodeA.ConnectPeerAsync(sb.DeviceId);
            var peerView = nodeA.GetPeers().First(p => p.DeviceId == sb.DeviceId);
            Assert(peerView.TransportMode == TransportMode.UdpBroadcast, $"Expected UdpBroadcast, got {peerView.TransportMode}");
            Assert(peerView.IsEncrypted, "Engine BroadcastUdp session must be encrypted even when EnableEncryption=false");

            await nodeA.SendTextAsync(sb.DeviceId, "Hello over Broadcast/Multicast!");
            string rxText = await gotMsg.Task.WaitAsync(TimeSpan.FromSeconds(6));
            Assert(rxText == "Hello over Broadcast/Multicast!", "Chat message arrived over BroadcastUdp");

            // A/V Call invite must be rejected on UdpBroadcast
            bool callBlocked = false;
            try
            {
                await nodeA.SendCallInviteAsync(sb.DeviceId, new CallInvitePayload { CallId = "c1" });
            }
            catch (InvalidOperationException)
            {
                callBlocked = true;
            }
            Assert(callBlocked, "CallInvite must be blocked on Broadcast/Multicast transport");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestSasAndTofuIdentityPinningAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_test_tofu_" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. Persistent ECDSA identity key reloads identically & detects forged signatures
            string idDirA = Path.Combine(root, "idA");
            using (var id1 = DeviceIdentity.LoadOrCreate(idDirA))
            using (var id2 = DeviceIdentity.LoadOrCreate(idDirA))
            {
                Assert(id1.Fingerprint == id2.Fingerprint, "identity.key must reload same fingerprint");
                using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                byte[] ecdhPub = ecdh.PublicKey.ExportSubjectPublicKeyInfo();
                byte[] sig = id1.SignEphemeralKey("devA", ecdhPub);
                Assert(DeviceIdentity.VerifyEphemeralKey(id2.PublicKeySpki, "devA", ecdhPub, sig), "Valid ECDSA signature verified");
                Assert(!DeviceIdentity.VerifyEphemeralKey(id2.PublicKeySpki, "devB", ecdhPub, sig), "Signature bound to wrong deviceId must fail");
                sig[^1] ^= 0xAA;
                Assert(!DeviceIdentity.VerifyEphemeralKey(id2.PublicKeySpki, "devA", ecdhPub, sig), "Tampered signature must fail");
            }

            // 2. SAS matches on both peers and changes if public key is substituted (MITM)
            using (var alice = new SessionCrypto())
            using (var bob = new SessionCrypto())
            using (var mallory = new SessionCrypto())
            using (var idA = DeviceIdentity.CreateEphemeral())
            using (var idB = DeviceIdentity.CreateEphemeral())
            using (var idM = DeviceIdentity.CreateEphemeral())
            {
                string salt = Guid.NewGuid().ToString("N");
                alice.DeriveSessionKeys(bob.LocalPublicKeySpki, "alice", "bob", salt, idA.PublicKeySpki, idB.PublicKeySpki);
                bob.DeriveSessionKeys(alice.LocalPublicKeySpki, "bob", "alice", salt, idB.PublicKeySpki, idA.PublicKeySpki);
                Assert(!string.IsNullOrWhiteSpace(alice.SafetyCode) && alice.SafetyCode == bob.SafetyCode,
                    $"Both peers must compute identical 6-digit SAS ({alice.SafetyCode} vs {bob.SafetyCode})");

                // Simulate MITM substituting Bob's key for Mallory's key
                using var aliceMitm = new SessionCrypto();
                aliceMitm.DeriveSessionKeys(mallory.LocalPublicKeySpki, "alice", "bob", salt, idA.PublicKeySpki, idM.PublicKeySpki);
                Assert(aliceMitm.SafetyCode != bob.SafetyCode, "MITM key substitution must yield a different SAS code");
            }

            // 3. Full engine TOFU lifecycle: UnverifiedNew -> Verified -> reconnect stays Verified -> identity.key replaced -> IdentityChanged -> Reset
            string dirA = Path.Combine(root, "nodeA");
            string dirB = Path.Combine(root, "nodeB");
            var cfgA = new SettingsService(dirA);
            var cfgB = new SettingsService(dirB);
            var sa = cfgA.Load();
            var sb = cfgB.Load();
            sa.DisplayName = "TOFU-A";
            sb.DisplayName = "TOFU-B";
            sa.DiscoveryPort = 47910;
            sb.DiscoveryPort = 47910;
            sa.TcpListenPort = 47911;
            sb.TcpListenPort = 47912;
            sa.UdpTransportPort = 47913;
            sb.UdpTransportPort = 47914;
            sa.RequireFirstTimeTrust = true;
            sb.RequireFirstTimeTrust = false; // B uses automatic TOFU pinning
            cfgA.Save(sa);
            cfgB.Save(sb);

            string sasA;
            string sasB;
            using (var nodeA = new LanMessengerEngine(cfgA))
            using (var nodeB = new LanMessengerEngine(cfgB))
            {
                var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                nodeA.PeerUpdated += p => { if (p.DeviceId == sb.DeviceId && p.IsOnline) seen.TrySetResult(true); };
                nodeA.Start();
                nodeB.Start();

                await seen.Task.WaitAsync(TimeSpan.FromSeconds(6));
                await nodeA.ConnectPeerAsync(sb.DeviceId);
                await Task.Delay(150);

                var peerBOnA = nodeA.GetPeers().First(p => p.DeviceId == sb.DeviceId);
                var peerAOnB = nodeB.GetPeers().First(p => p.DeviceId == sa.DeviceId);
                sasA = peerBOnA.SafetyCode ?? string.Empty;
                sasB = peerAOnB.SafetyCode ?? string.Empty;

                Assert(!string.IsNullOrWhiteSpace(sasA) && sasA == sasB, $"Engine SAS mismatch: A={sasA}, B={sasB}");
                Assert(peerBOnA.TrustState == IdentityTrustState.UnverifiedNew, $"Expected UnverifiedNew when RequireFirstTimeTrust=true, got {peerBOnA.TrustState}");
                Assert(peerAOnB.TrustState == IdentityTrustState.TrustedTofu, $"Expected TrustedTofu when RequireFirstTimeTrust=false, got {peerAOnB.TrustState}");

                // User verifies SAS & trusts B
                nodeA.TrustPeerIdentity(sb.DeviceId);
                Assert(nodeA.GetPeers().First(p => p.DeviceId == sb.DeviceId).TrustState == IdentityTrustState.Verified, "TrustPeerIdentity must transition to Verified");
            }

            // Reconnect with SAME identity key -> stays Verified
            using (var nodeA = new LanMessengerEngine(cfgA))
            using (var nodeB = new LanMessengerEngine(cfgB))
            {
                var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                nodeA.PeerUpdated += p => { if (p.DeviceId == sb.DeviceId && p.IsOnline) seen.TrySetResult(true); };
                nodeA.Start();
                nodeB.Start();

                await seen.Task.WaitAsync(TimeSpan.FromSeconds(6));
                await nodeA.ConnectPeerAsync(sb.DeviceId);
                var peerBOnA = nodeA.GetPeers().First(p => p.DeviceId == sb.DeviceId);
                Assert(peerBOnA.TrustState == IdentityTrustState.Verified, $"Same identity key must remain Verified on reconnect, got {peerBOnA.TrustState}");
            }

            // Simulate identity key change (reinstall or spoofing) on B -> A MUST detect IdentityChanged!
            File.Delete(Path.Combine(dirB, "identity.key"));
            using (var nodeA = new LanMessengerEngine(cfgA))
            using (var nodeB = new LanMessengerEngine(cfgB))
            {
                var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                nodeA.PeerUpdated += p => { if (p.DeviceId == sb.DeviceId && p.IsOnline) seen.TrySetResult(true); };
                nodeA.Start();
                nodeB.Start();

                await seen.Task.WaitAsync(TimeSpan.FromSeconds(6));
                await nodeA.ConnectPeerAsync(sb.DeviceId);
                var peerBOnA = nodeA.GetPeers().First(p => p.DeviceId == sb.DeviceId);
                Assert(peerBOnA.TrustState == IdentityTrustState.IdentityChanged, $"Changed identity key must trigger IdentityChanged alert, got {peerBOnA.TrustState}");
                Assert(!peerBOnA.IsTrusted, "Changed identity key must clear IsTrusted");

                nodeA.ResetPeerTrust(sb.DeviceId);
                Assert(nodeA.GetPeers().First(p => p.DeviceId == sb.DeviceId).TrustState == IdentityTrustState.UnverifiedNew,
                    "ResetPeerTrust on active authenticated session should return to UnverifiedNew");
            }
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static async Task TestAsyncLoggerAndUdpPerfSnapshotsAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ails_test_perf_" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. Async batched AppDebugLogger: rapid burst + Dispose drains every line, CRASH flushes immediately
            string logDir = Path.Combine(root, "logs");
            string logPath;
            using (var logger = new AppDebugLogger(logDir, enabled: true))
            {
                logPath = logger.CurrentLogFilePath;
                for (int i = 0; i < 400; i++)
                    logger.Write("PERF", $"burst-line-{i}");
                logger.Write("CRASH", "sync-crash-marker");
                using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs))
                    Assert(sr.ReadToEnd().Contains("sync-crash-marker"), "CRASH line must flush synchronously");
                Assert(logger.DroppedLines == 0, $"Expected 0 dropped lines, got {logger.DroppedLines}");
            }
            string allLog = File.ReadAllText(logPath);
            Assert(allLog.Contains("burst-line-0") && allLog.Contains("burst-line-399"), "All async queued lines must drain cleanly on Dispose");

            // 2. BroadcastUdpTransport noise counters & stream perf snapshot
            var mcastIp = IPAddress.Parse("239.255.45.78");
            var bcastIp = IPAddress.Broadcast;
            var nodes = new List<BroadcastUdpTransport>();
            int dropEveryNth = 0;
            int dataIdx = 0;

            Task BusSend(byte[] bytes, IPEndPoint ep)
            {
                if (bytes.Length >= BroadcastUdpTransport.HeaderSize && bytes[2] == (byte)BroadcastRudpPacketType.Data && dropEveryNth > 0)
                {
                    if ((Interlocked.Increment(ref dataIdx) % dropEveryNth) == 0)
                        return Task.CompletedTask;
                }
                var from = new IPEndPoint(IPAddress.Parse("10.0.0.1"), ep.Port);
                var copy = (byte[])bytes.Clone();
                _ = Task.Run(() => { foreach (var n in nodes.ToArray()) n.ProcessIncomingDatagram(copy, from); });
                return Task.CompletedTask;
            }

            using var tA = new BroadcastUdpTransport("perf-a", 45678, BusSend, () => 512, (_, _) => { }, mcastIp, bcastIp);
            using var tB = new BroadcastUdpTransport("perf-b", 45678, BusSend, () => 512, (_, _) => { }, mcastIp, bcastIp);
            nodes.AddRange([tA, tB]);
            var bStreamTcs = new TaskCompletionSource<BroadcastUdpStream>(TaskCreationOptions.RunContinuationsAsynchronously);
            tB.IncomingSession += (_, s) => bStreamTcs.TrySetResult(s);
            tA.Start();
            tB.Start();

            // Inject bad CRC packet & other-dst packet to verify noise counters
            byte[] bad = [ (byte)'R', (byte)'B', 1, 2, 3 ];
            tA.ProcessIncomingDatagram(bad, new IPEndPoint(IPAddress.Loopback, 45678));
            ulong tagX = BroadcastUdpTransport.ComputeDeviceTag("other-src");
            ulong tagY = BroadcastUdpTransport.ComputeDeviceTag("other-dst");
            byte[] otherPkt = BroadcastUdpTransport.BuildPacket(BroadcastRudpPacketType.Probe, 0, tagX, tagY, 0, 0, 0, 0, ReadOnlySpan<byte>.Empty);
            tA.ProcessIncomingDatagram(otherPkt, new IPEndPoint(IPAddress.Loopback, 45678));

            using (var sA = await tA.ConnectAsync("perf-b", CancellationToken.None))
            using (var sB = await bStreamTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)))
            {
                dropEveryNth = 4;
                byte[] payload = new byte[12 * 1024];
                RandomNumberGenerator.Fill(payload);
                var writeTask = sA.WriteAsync(payload).AsTask();
                var readBuf = new byte[payload.Length];
                int got = 0;
                while (got < readBuf.Length)
                    got += await sB.ReadAsync(readBuf.AsMemory(got));
                await writeTask;
                Assert(readBuf.SequenceEqual(payload), "Payload intact for perf test");

                var snapActive = sA.GetPerfSnapshotAndResetInterval();
                Assert(snapActive.HasTraffic, "Active BRUDP snapshot must report HasTraffic=true");
                Assert(snapActive.DeltaPacketsSent > 0 && snapActive.DeltaPacketsReceived > 0, "Expected non-zero TX/RX packets");
                Assert(snapActive.DeltaRetransmits > 0, $"Expected retransmits under 25% loss, got {snapActive.DeltaRetransmits}");
                Assert(snapActive.MinRttMs <= snapActive.AvgRttMs && snapActive.AvgRttMs <= snapActive.MaxRttMs,
                    $"RTT ordering invariant violated: {snapActive.MinRttMs}/{snapActive.AvgRttMs}/{snapActive.MaxRttMs}");

                var (dEcho, dOtherDst, dBadCrc) = tA.TakeNoiseSnapshot();
                Assert(dEcho > 0 && dOtherDst >= 1 && dBadCrc >= 1,
                    $"Expected noise counters > 0 (echo={dEcho}, otherDst={dOtherDst}, badCrc={dBadCrc})");

                var snapIdle = sA.GetPerfSnapshotAndResetInterval();
                Assert(!snapIdle.HasTraffic, "Subsequent idle snapshot must report HasTraffic=false");
            }

            // 3. MediaTransportService perf snapshot
            using var media = new MediaTransportService(0, 0, (_, _) => { });
            media.Start();
            media.RegisterCall("call-perf-1", IPAddress.Loopback, media.BoundUdpPort, media.BoundTcpPort,
                MediaTransportProtocol.Udp, null, connectTcpOutbound: false);
            await media.SendMediaFrameAsync("call-perf-1", MediaStreamKind.Audio, 1, false, 10, new byte[120]);
            await Task.Delay(50); // Allow loopback UDP receive loop to consume the sent packet
            var mSnaps = media.TakePerfSnapshotsAndResetInterval();
            Assert(mSnaps.Count == 1 && mSnaps[0].HasTraffic && mSnaps[0].TxKBps >= 0 && mSnaps[0].TxPps > 0 && mSnaps[0].RxPps > 0,
                "MediaTransportService snapshot must report active TX/RX traffic");
            var mIdle = media.TakePerfSnapshotsAndResetInterval();
            Assert(mIdle.Count == 1 && !mIdle[0].HasTraffic, "MediaTransportService idle snapshot must report HasTraffic=false");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(root);
        }
    }

    private static void TestTetrisEngineAiAndScores()
    {
        // 1. Verify 10 / 16 / 20 width presets and deterministic 7-bag seed parity
        foreach (int w in new[] { 10, 16, 20 })
        {
            var e1 = new TetrisEngine(new TetrisConfig(Width: w, Height: 20, StartLevel: 1, Seed: 424242));
            var e2 = new TetrisEngine(new TetrisConfig(Width: w, Height: 20, StartLevel: 1, Seed: 424242));
            Assert(e1.Width == w && e1.Height == 20, $"Width preset {w} preserved");
            Assert(e1.ActiveKind == e2.ActiveKind, $"Same seed must spawn identical first piece for width {w}");
            Assert(e1.GetNextQueue().SequenceEqual(e2.GetNextQueue()), $"Same seed must share next queue for width {w}");

            // Hold swap & SRS rotate
            var initial = e1.ActiveKind;
            Assert(e1.TryHold(), "First hold must succeed");
            Assert(e1.HoldKind == initial, "Hold slot stores previous active piece");
            Assert(!e1.TryHold(), "Second hold in same turn must be rejected");
            e1.TryRotate(+1);
            e1.TryRotate(-1);

            // Garbage rise pushes rows upward with exact hole count (1 for 10 cols, 2 for 16/20 cols)
            int expectedHoles = w <= 10 ? 1 : 2;
            e1.ReceiveGarbage(2);
            Assert(e1.PendingGarbage == 2, "Pending garbage should accumulate");
            e1.HardDrop();
            var snap = e1.CreateSnapshot();
            int bottomRowStart = (snap.Height - 1) * snap.Width;
            int holes = 0;
            for (int x = 0; x < snap.Width; x++)
                if (snap.VisibleCells[bottomRowStart + x] == 0) holes++;
            Assert(holes == expectedHoles, $"Expected {expectedHoles} garbage holes on width {w}, got {holes}");

            // AI evaluates valid placements and visibly soft-drops row-by-row (never instant teleporting >1 row per tick)
            var aiEngine = new TetrisEngine(new TetrisConfig(Width: w, Height: 20, StartLevel: 1, Seed: 777));
            var ai = new TetrisAiPlayer(aiEngine, TetrisAiDifficulty.Hard, seed: 7);
            int maxSingleTickDrop = 0;
            int prevY = aiEngine.ActiveY;
            var prevKind = aiEngine.ActiveKind;
            int lockedCount = 0;
            aiEngine.PieceLocked += _ => lockedCount++;
            for (int step = 0; step < 120; step++)
            {
                ai.Tick(25);
                if (aiEngine.ActiveKind == prevKind && aiEngine.ActiveY > prevY)
                    maxSingleTickDrop = Math.Max(maxSingleTickDrop, aiEngine.ActiveY - prevY);
                prevY = aiEngine.ActiveY;
                prevKind = aiEngine.ActiveKind;
            }
            Assert(lockedCount >= 1, $"AI must complete and lock pieces via soft drop on width {w}");
            Assert(maxSingleTickDrop <= 2, $"AI must visibly soft-drop row-by-row instead of teleporting (max jump={maxSingleTickDrop}) on width {w}");
        }

        // 1b. Verify distinct human-like mistake rates between Easy and Master AI
        var easyEng = new TetrisEngine(new TetrisConfig(Width: 10, Height: 20, StartLevel: 1, Seed: 12345));
        var masterEng = new TetrisEngine(new TetrisConfig(Width: 10, Height: 20, StartLevel: 1, Seed: 12345));
        var easyAi = new TetrisAiPlayer(easyEng, TetrisAiDifficulty.Easy, seed: 99);
        var masterAi = new TetrisAiPlayer(masterEng, TetrisAiDifficulty.Master, seed: 99);
        for (int i = 0; i < 600; i++)
        {
            easyAi.Tick(40);
            masterAi.Tick(40);
        }
        Assert(easyAi.MistakesMade > masterAi.MistakesMade,
            $"Easy AI should make more human-like mistakes ({easyAi.MistakesMade}) than Master AI ({masterAi.MistakesMade})");

        // 2. Verify SQLite game_scores table persistence & per-width stats
        string dir = Path.Combine(Path.GetTempPath(), "ails_test_game_db_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new SqliteDatabaseStore(dir);
            store.RecordGameScore("Tetris", 10, "Solo", 3200, 14, 2, false, null);
            store.RecordGameScore("Tetris", 10, "Solo", 5800, 22, 3, false, null);
            store.RecordGameScore("Tetris", 10, "AiMedium", 4100, 18, 2, true, "AI-Medium");
            store.RecordGameScore("Tetris", 10, "Pvp", 6400, 25, 3, true, "Bob");
            store.RecordGameScore("Tetris", 20, "Solo", 9100, 31, 4, false, null);

            var stats10 = store.GetGameStats("Tetris", 10);
            Assert(stats10.BestSoloScore == 5800 && stats10.BestSoloLines == 22, "Best solo stats for width 10");
            Assert(stats10.AiWins == 1 && stats10.AiLosses == 0, "AI record for width 10");
            Assert(stats10.PvpWins == 1 && stats10.PvpLosses == 0, "PvP record for width 10");

            var stats20 = store.GetGameStats("Tetris", 20);
            Assert(stats20.BestSoloScore == 9100 && stats20.PvpWins == 0, "Width-isolated stats for width 20");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(dir);
        }
    }

    private static async Task TestGamePvpSignalingAndAttackAsync()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "ails_test_gameA_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "ails_test_gameB_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svcA = new SettingsService(dirA);
            var sA = svcA.Load();
            sA.DisplayName = "PlayerA";
            sA.DiscoveryPort = 0;
            sA.TcpListenPort = 0;
            sA.UdpTransportPort = 0;
            sA.MediaUdpPort = 0;
            sA.MediaTcpPort = 0;
            sA.EnableEncryption = true;
            sA.EnableDebugLog = false;
            svcA.Save(sA);

            var svcB = new SettingsService(dirB);
            var sB = svcB.Load();
            sB.DisplayName = "PlayerB";
            sB.DiscoveryPort = 0;
            sB.TcpListenPort = 0;
            sB.UdpTransportPort = 0;
            sB.MediaUdpPort = 0;
            sB.MediaTcpPort = 0;
            sB.EnableEncryption = true;
            sB.EnableDebugLog = false;
            svcB.Save(sB);

            using var engineA = new LanMessengerEngine(svcA);
            using var engineB = new LanMessengerEngine(svcB);
            engineA.Start();
            engineB.Start();

            var inviteTcs = new TaskCompletionSource<GameInvitePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var acceptTcs = new TaskCompletionSource<GameAcceptPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var startTcs = new TaskCompletionSource<GameStartPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var syncTcs = new TaskCompletionSource<GameStateSyncPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var attackTcs = new TaskCompletionSource<GameAttackPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var eventTcs = new TaskCompletionSource<GameEventPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var leaveTcs = new TaskCompletionSource<GameLeavePayload>(TaskCreationOptions.RunContinuationsAsynchronously);

            engineB.GameInviteReceived += (_, p) => inviteTcs.TrySetResult(p);
            engineA.GameAccepted += (_, p) => acceptTcs.TrySetResult(p);
            engineB.GameStarted += (_, p) => startTcs.TrySetResult(p);
            engineB.GameStateSyncReceived += (_, p) => syncTcs.TrySetResult(p);
            engineB.GameAttackReceived += (_, p) => attackTcs.TrySetResult(p);
            engineA.GameEventReceived += (_, p) => eventTcs.TrySetResult(p);
            engineA.GameLeaveReceived += (_, p) => leaveTcs.TrySetResult(p);

            var manualB = engineA.AddManualPeer("127.0.0.1", engineB.BoundTcpPort, engineB.BoundUdpTransportPort);
            var connectedB = await engineA.ConnectPeerAsync(manualB.DeviceId);
            Assert(connectedB.IsEncrypted, "Game PvP session must be encrypted");

            string matchId = Guid.NewGuid().ToString("N");
            await engineA.SendGameInviteAsync(connectedB.DeviceId, new GameInvitePayload
            {
                MatchId = matchId, GameKind = "Tetris", BoardWidth = 20, BoardHeight = 20, StartLevel = 2, Seed = 999
            });
            var rxInvite = await inviteTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxInvite.MatchId == matchId && rxInvite.BoardWidth == 20 && rxInvite.Seed == 999, "Invite payload mismatch");

            await engineB.SendGameAcceptAsync(engineA.Settings.DeviceId, new GameAcceptPayload
            {
                MatchId = matchId, GameKind = "Tetris", BoardWidth = 20, BoardHeight = 20, StartLevel = 2, Seed = 999
            });
            var rxAccept = await acceptTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxAccept.MatchId == matchId, "Accept payload mismatch");

            await engineA.SendGameStartAsync(connectedB.DeviceId, new GameStartPayload
            {
                MatchId = matchId, GameKind = "Tetris", BoardWidth = 20, BoardHeight = 20, StartLevel = 2, Seed = 999,
                StartUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2500
            });
            var rxStart = await startTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxStart.Seed == 999, "Start seed mismatch");

            var sampleBoard = new byte[20 * 20];
            sampleBoard[399] = (byte)TetrominoKind.T;
            engineA.SendGameStateSync(connectedB.DeviceId, new GameStateSyncPayload
            {
                MatchId = matchId, Width = 20, Height = 20, CellsBase64 = Convert.ToBase64String(sampleBoard),
                Score = 1200, Lines = 4, Level = 2
            });
            var rxSync = await syncTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxSync.Width == 20 && rxSync.Score == 1200 && Convert.FromBase64String(rxSync.CellsBase64!)[399] == (byte)TetrominoKind.T,
                "StateSync payload mismatch");

            engineA.SendGameAttack(connectedB.DeviceId, new GameAttackPayload
            {
                MatchId = matchId, Lines = 4, AccentColorId = (int)TetrominoKind.I, Combo = 2
            });
            var rxAttack = await attackTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxAttack.Lines == 4 && rxAttack.Combo == 2, "Attack payload mismatch");

            engineB.SendGameEvent(engineA.Settings.DeviceId, new GameEventPayload
            {
                MatchId = matchId, EventType = "GameOver", FinalScore = 800, FinalLines = 3
            });
            var rxEvent = await eventTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxEvent.EventType == "GameOver" && rxEvent.FinalScore == 800, "GameEvent payload mismatch");

            engineB.SendGameLeave(engineA.Settings.DeviceId, new GameLeavePayload { MatchId = matchId, Reason = "Done" });
            var rxLeave = await leaveTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxLeave.Reason == "Done", "GameLeave payload mismatch");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(dirA);
            SqliteDatabaseStoreCleanup(dirB);
        }
    }

    private static async Task TestGamePvp4PlayerLanAsync()
    {
        var dirs = new[]
        {
            Path.Combine(Path.GetTempPath(), "ails_4p_A_" + Guid.NewGuid().ToString("N")),
            Path.Combine(Path.GetTempPath(), "ails_4p_B_" + Guid.NewGuid().ToString("N")),
            Path.Combine(Path.GetTempPath(), "ails_4p_C_" + Guid.NewGuid().ToString("N")),
            Path.Combine(Path.GetTempPath(), "ails_4p_D_" + Guid.NewGuid().ToString("N"))
        };
        var engines = new List<LanMessengerEngine>(4);
        try
        {
            for (int i = 0; i < 4; i++)
            {
                var svc = new SettingsService(dirs[i]);
                var s = svc.Load();
                s.DisplayName = $"Player{(char)('A' + i)}";
                s.DiscoveryPort = 0;
                s.TcpListenPort = 0;
                s.UdpTransportPort = 0;
                s.MediaUdpPort = 0;
                s.MediaTcpPort = 0;
                s.EnableEncryption = true;
                s.EnableDebugLog = false;
                svc.Save(s);
                var eng = new LanMessengerEngine(svc);
                eng.Start();
                engines.Add(eng);
            }

            var engA = engines[0]; // Host
            var engB = engines[1];
            var engC = engines[2];
            var engD = engines[3];

            // Host-Relayed Star: B, C, D each connect to Host A (encrypted)
            var peerB = engA.AddManualPeer("127.0.0.1", engB.BoundTcpPort, engB.BoundUdpTransportPort);
            var cB = await engA.ConnectPeerAsync(peerB.DeviceId);
            var peerC = engA.AddManualPeer("127.0.0.1", engC.BoundTcpPort, engC.BoundUdpTransportPort);
            var cC = await engA.ConnectPeerAsync(peerC.DeviceId);
            var peerD = engA.AddManualPeer("127.0.0.1", engD.BoundTcpPort, engD.BoundUdpTransportPort);
            var cD = await engA.ConnectPeerAsync(peerD.DeviceId);
            Assert(cB.IsEncrypted && cC.IsEncrypted && cD.IsEncrypted, "All 3 star connections must be encrypted");

            string roomId = Guid.NewGuid().ToString("N");
            string matchId = Guid.NewGuid().ToString("N");
            var hostCoord = new GameRoomCoordinator(rngSeed: 42);
            hostCoord.EnableAttacks = true;
            hostCoord.AttackTargetMode = GameAttackTargetMode.All;
            hostCoord.GarbageMode = GameGarbageMode.Colored;
            hostCoord.ResetAsHost(roomId, matchId, engA.Settings.DeviceId, "PlayerA");
            hostCoord.SetSlot(1, engB.Settings.DeviceId, "PlayerB", false, 0, "Invited");
            hostCoord.SetSlot(2, engC.Settings.DeviceId, "PlayerC", false, 0, "Invited");
            hostCoord.SetSlot(3, engD.Settings.DeviceId, "PlayerD", false, 0, "Invited");

            // 1. Invite roundtrip: B & C accept, D declines -> Host fills slot 3 with AI -> broadcast GameRoomUpdate
            var roomUpdB = new TaskCompletionSource<GameRoomUpdatePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var roomUpdC = new TaskCompletionSource<GameRoomUpdatePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            engB.GameRoomUpdateReceived += (_, p) => roomUpdB.TrySetResult(p);
            engC.GameRoomUpdateReceived += (_, p) => roomUpdC.TrySetResult(p);

            var accB = new TaskCompletionSource<GameAcceptPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var accC = new TaskCompletionSource<GameAcceptPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rejD = new TaskCompletionSource<GameRejectPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            engA.GameAccepted += (pid, p) => { if (pid == engB.Settings.DeviceId) accB.TrySetResult(p); else if (pid == engC.Settings.DeviceId) accC.TrySetResult(p); };
            engA.GameRejected += (pid, p) => { if (pid == engD.Settings.DeviceId) rejD.TrySetResult(p); };

            await engA.SendGameInviteAsync(cB.DeviceId, new GameInvitePayload { MatchId = matchId, RoomId = roomId, HostDeviceId = engA.Settings.DeviceId, GlobalSlot = 1, GameKind = "Puyo", EnableAttacks = true, GarbageMode = (int)GameGarbageMode.Colored, Slots = hostCoord.GetSlotsSnapshot().ToList() });
            await engA.SendGameInviteAsync(cC.DeviceId, new GameInvitePayload { MatchId = matchId, RoomId = roomId, HostDeviceId = engA.Settings.DeviceId, GlobalSlot = 2, GameKind = "Puyo", EnableAttacks = true, GarbageMode = (int)GameGarbageMode.Colored, Slots = hostCoord.GetSlotsSnapshot().ToList() });
            await engA.SendGameInviteAsync(cD.DeviceId, new GameInvitePayload { MatchId = matchId, RoomId = roomId, HostDeviceId = engA.Settings.DeviceId, GlobalSlot = 3, GameKind = "Puyo", EnableAttacks = true, GarbageMode = (int)GameGarbageMode.Colored, Slots = hostCoord.GetSlotsSnapshot().ToList() });

            await engB.SendGameAcceptAsync(engA.Settings.DeviceId, new GameAcceptPayload { MatchId = matchId, RoomId = roomId, GlobalSlot = 1, GameKind = "Puyo" });
            await engC.SendGameAcceptAsync(engA.Settings.DeviceId, new GameAcceptPayload { MatchId = matchId, RoomId = roomId, GlobalSlot = 2, GameKind = "Puyo" });
            await engD.SendGameRejectAsync(engA.Settings.DeviceId, new GameRejectPayload { MatchId = matchId, RoomId = roomId, GlobalSlot = 3, Reason = "Declined" });

            await Task.WhenAll(accB.Task, accC.Task, rejD.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert(hostCoord.TryUpdateSlotStateByDevice(engB.Settings.DeviceId, "Ready", out int sB) && sB == 1, "B should be Ready at slot 1");
            Assert(hostCoord.TryUpdateSlotStateByDevice(engC.Settings.DeviceId, "Ready", out int sC) && sC == 2, "C should be Ready at slot 2");
            Assert(hostCoord.TryUpdateSlotStateByDevice(engD.Settings.DeviceId, "Declined", out int sD) && sD == 3, "D should be Declined at slot 3");

            // Host replaces declined D with AI-3
            hostCoord.SetSlot(3, null, "AI-3 (Hard)", isAi: true, (int)TetrisAiDifficulty.Hard, "Ready");
            Assert(hostCoord.ReadyParticipantCount() == 4, "Room should have 4 ready participants (3H + 1AI)");

            var roomUpdate = new GameRoomUpdatePayload
            {
                RoomId = roomId, MatchId = matchId, GameKind = "Puyo", HostDeviceId = engA.Settings.DeviceId,
                EnableAttacks = true, AttackTargetMode = (int)GameAttackTargetMode.TopScore, GarbageMode = (int)GameGarbageMode.Colored,
                Slots = hostCoord.GetSlotsSnapshot().ToList()
            };
            await engA.SendGameRoomUpdateAsync(cB.DeviceId, roomUpdate);
            await engA.SendGameRoomUpdateAsync(cC.DeviceId, roomUpdate);
            var rxUpdB = await roomUpdB.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var rxUpdC = await roomUpdC.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxUpdB.Slots[3].IsAi && rxUpdC.Slots[3].IsAi && rxUpdB.GarbageMode == (int)GameGarbageMode.Colored, "All clients must see identical AI-3 slot and rules");

            // 2. Local-first visual slot mapping check
            var mapB = hostCoord.BuildGlobalToLocalMap(engB.Settings.DeviceId);
            var mapC = hostCoord.BuildGlobalToLocalMap(engC.Settings.DeviceId);
            Assert(mapB[1] == 0 && mapB[0] != 0 && mapC[2] == 0 && mapC[0] != 0, "Each client must map itself to LocalSlot 0");

            // 3. Monotonic Seq guard & BoardChanged=false delta reconstruction
            var fullBoard = new byte[10 * 20];
            fullBoard[199] = (byte)TetrominoKind.I;
            var fullSync = new GameStateSyncPayload
            {
                MatchId = matchId, Seq = 20, SlotIndex = 0, BoardChanged = true,
                Width = 10, Height = 20, CellsBase64 = Convert.ToBase64String(fullBoard),
                ActiveKind = (int)TetrominoKind.T, ActiveX = 4, ActiveY = 3, Score = 500
            };
            var staleSync = new GameStateSyncPayload
            {
                MatchId = matchId, Seq = 10, SlotIndex = 0, BoardChanged = true,
                Width = 10, Height = 20, CellsBase64 = Convert.ToBase64String(new byte[200]),
                ActiveX = 0, ActiveY = 0, Score = 10
            };
            var deltaSync = new GameStateSyncPayload
            {
                MatchId = matchId, Seq = 21, SlotIndex = 0, BoardChanged = false,
                FallProgress = 0.65f, GravityIntervalMs = 600f,
                Width = 10, Height = 20, CellsBase64 = null,
                ActiveKind = (int)TetrominoKind.T, ActiveX = 4, ActiveY = 4, Score = 520
            };
            Assert(hostCoord.TryApplyStateSync(fullSync, out var outFull, out _) && outFull![199] == (byte)TetrominoKind.I, "Full sync Seq=20 must apply");
            Assert(!hostCoord.TryApplyStateSync(staleSync, out _, out _), "Stale sync Seq=10 must be rejected");
            Assert(hostCoord.TryApplyStateSync(deltaSync, out var outDelta, out _) && outDelta![199] == (byte)TetrominoKind.I, "Delta sync Seq=21 must preserve previous board bytes");

            var fullBytes = FrameCodec.SerializeJson(fullSync).Length;
            var deltaBytes = FrameCodec.SerializeJson(deltaSync).Length;
            Assert(deltaBytes < fullBytes * 0.72, $"Delta wire payload should be noticeably smaller than full board (full={fullBytes}, delta={deltaBytes})");

            // 4. Coalescing burst + reliable interleaved attack (100 rapid updates -> Seq=100 arrives, attack never lost)
            var latestSeq = 0u;
            var rxAttackTcs = new TaskCompletionSource<GameAttackPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reached100 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            engB.GameStateSyncReceived += (_, p) =>
            {
                if (p.Seq > latestSeq) latestSeq = p.Seq;
                if (p.Seq == 100) reached100.TrySetResult(true);
            };
            engB.GameAttackReceived += (_, p) =>
            {
                if (p.AttackId == "atk-burst-1") rxAttackTcs.TrySetResult(p);
            };
            for (uint seq = 1; seq <= 100; seq++)
            {
                engA.SendGameStateSync(cB.DeviceId, new GameStateSyncPayload { MatchId = matchId, Seq = seq, SlotIndex = 0, BoardChanged = false, Width = 10, Height = 20, Score = (int)seq * 10 });
                if (seq == 50)
                    engA.SendGameAttack(cB.DeviceId, new GameAttackPayload { MatchId = matchId, AttackId = "atk-burst-1", FromSlot = 0, TargetSlot = 1, Lines = 4 });
            }
            await Task.WhenAll(reached100.Task, rxAttackTcs.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert(latestSeq == 100, $"Expected latest coalesced Seq=100, got {latestSeq}");

            // 5. Authoritative attack routing, dedupe & EnableAttacks=false
            Assert(hostCoord.TryRecordAttackId("atk-burst-1") && !hostCoord.TryRecordAttackId("atk-burst-1"), "Duplicate AttackId must be rejected");
            hostCoord.AttackTargetMode = GameAttackTargetMode.All;
            var allTargets = hostCoord.ResolveAuthoritativeAttackTargets(0);
            Assert(allTargets.Count == 3 && allTargets.Contains(1) && allTargets.Contains(2) && allTargets.Contains(3), "All mode should hit slots 1, 2, 3");

            hostCoord.AttackTargetMode = GameAttackTargetMode.RandomAlive;
            for (int r = 0; r < 12; r++)
            {
                var rt = hostCoord.ResolveAuthoritativeAttackTargets(0);
                Assert(rt.Count == 1 && rt[0] is >= 1 and <= 3, "RandomAlive must target exactly 1 alive non-self slot");
            }

            hostCoord.TryApplyStateSync(new GameStateSyncPayload { MatchId = matchId, Seq = 1, SlotIndex = 2, BoardChanged = false, Score = 9999 }, out _, out _);
            hostCoord.AttackTargetMode = GameAttackTargetMode.TopScore;
            var topTargets = hostCoord.ResolveAuthoritativeAttackTargets(0);
            Assert(topTargets.Count == 1 && topTargets[0] == 2, "TopScore mode must target slot 2 (score 9999)");

            // 5b. Real Host-to-Client network relay: B sends Sync + Attack + GameOver -> Host A relays to C
            var relaySyncC = new TaskCompletionSource<GameStateSyncPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var relayAtkC = new TaskCompletionSource<GameAttackPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var relayKoC = new TaskCompletionSource<GameEventPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            engC.GameStateSyncReceived += (_, p) => { if (p.SlotIndex == 1 && p.Seq == 7) relaySyncC.TrySetResult(p); };
            engC.GameAttackReceived += (_, p) => { if (p.AttackId == "relay-atk-2") relayAtkC.TrySetResult(p); };
            engC.GameEventReceived += (_, p) => { if (p.EventType == "KO" && p.SlotIndex == 1) relayKoC.TrySetResult(p); };

            engA.GameStateSyncReceived += (senderId, p) =>
            {
                if (senderId == engB.Settings.DeviceId && p.SlotIndex == 1 && p.Seq == 7)
                    engA.SendGameStateSync(cC.DeviceId, p);
            };
            engA.GameAttackReceived += (senderId, p) =>
            {
                if (senderId == engB.Settings.DeviceId && p.AttackId == "relay-atk-2")
                    engA.SendGameAttack(cC.DeviceId, new GameAttackPayload { MatchId = p.MatchId, AttackId = p.AttackId, FromSlot = 1, TargetSlot = 2, Lines = p.Lines });
            };
            engA.GameEventReceived += (senderId, p) =>
            {
                if (senderId == engB.Settings.DeviceId && p.EventType == "GameOver")
                    engA.SendGameEvent(cC.DeviceId, new GameEventPayload { MatchId = p.MatchId, SlotIndex = 1, EventType = "KO", Rank = 4 });
            };

            engB.SendGameStateSync(engA.Settings.DeviceId, new GameStateSyncPayload { MatchId = matchId, Seq = 7, SlotIndex = 1, BoardChanged = false, Width = 6, Height = 12, Score = 777, FallProgress = 0.5f, GravityIntervalMs = 680f });
            engB.SendGameAttack(engA.Settings.DeviceId, new GameAttackPayload { MatchId = matchId, AttackId = "relay-atk-2", FromSlot = 1, Lines = 3 });
            engB.SendGameEvent(engA.Settings.DeviceId, new GameEventPayload { MatchId = matchId, SlotIndex = 1, EventType = "GameOver" });

            var rSync = await relaySyncC.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var rAtk = await relayAtkC.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var rKo = await relayKoC.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rSync.Score == 777 && rSync.FallProgress == 0.5f, "Host must relay B's state sync and FallProgress to C");
            Assert(rAtk.FromSlot == 1 && rAtk.TargetSlot == 2 && rAtk.Lines == 3, "Host must relay authoritative Attack to C");
            Assert(rKo.Rank == 4 && rKo.SlotIndex == 1, "Host must relay KO rank to C");

            // 5c. Puyo/Columns BoardChanged=false delta sync roundtrip on slot 3
            var puyoBoard = new byte[6 * 12];
            puyoBoard[71] = (byte)PuyoColor.Red;
            Assert(hostCoord.TryApplyStateSync(new GameStateSyncPayload { MatchId = matchId, Seq = 1, SlotIndex = 3, BoardChanged = true, Width = 6, Height = 12, CellsBase64 = Convert.ToBase64String(puyoBoard) }, out var pFull, out _) && pFull![71] == (byte)PuyoColor.Red, "Puyo full sync must cache board");
            Assert(hostCoord.TryApplyStateSync(new GameStateSyncPayload { MatchId = matchId, Seq = 2, SlotIndex = 3, BoardChanged = false, Width = 6, Height = 12, FallProgress = 0.4f }, out var pDelta, out _) && pDelta![71] == (byte)PuyoColor.Red, "Puyo delta sync must preserve cached board");

            hostCoord.EnableAttacks = false;
            Assert(hostCoord.ResolveAuthoritativeAttackTargets(0).Count == 0, "EnableAttacks=false must produce zero targets");

            // 6. KO / Disconnect authoritative ranking: C KO (#4) -> B Left (#3) -> AI-3 KO (#2) -> A wins (#1)
            Assert(!hostCoord.MarkEliminated(2, "KO", out int rankC, out int win1) && rankC == 4 && win1 == -1, "First eliminated gets #4");
            Assert(!hostCoord.MarkEliminated(1, "Left", out int rankB, out int win2) && rankB == 3 && win2 == -1, "Second eliminated (disconnect) gets #3");
            Assert(hostCoord.MarkEliminated(3, "KO", out int rankAi, out int win3) && rankAi == 2 && win3 == 0, "Third eliminated gets #2 and slot 0 wins #1");
            Assert(hostCoord.GetSlotRank(0) == 1, "Winner slot 0 must hold rank #1");
        }
        finally
        {
            foreach (var eng in engines) eng.Dispose();
            foreach (var d in dirs) SqliteDatabaseStoreCleanup(d);
        }
    }

    private static async Task TestReplyEditPinSyncAndPersistenceAsync()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "ails_test_repA_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "ails_test_repB_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svcA = new SettingsService(dirA);
            var sA = svcA.Load();
            sA.DisplayName = "Alice";
            sA.DiscoveryPort = 0; sA.TcpListenPort = 0; sA.UdpTransportPort = 0; sA.MediaUdpPort = 0; sA.MediaTcpPort = 0;
            sA.EnableEncryption = true; sA.EnableDebugLog = false; sA.SaveChatHistory = true;
            svcA.Save(sA);

            var svcB = new SettingsService(dirB);
            var sB = svcB.Load();
            sB.DisplayName = "Bob";
            sB.DiscoveryPort = 0; sB.TcpListenPort = 0; sB.UdpTransportPort = 0; sB.MediaUdpPort = 0; sB.MediaTcpPort = 0;
            sB.EnableEncryption = true; sB.EnableDebugLog = false; sB.SaveChatHistory = true;
            svcB.Save(sB);

            using var engineA = new LanMessengerEngine(svcA);
            using var engineB = new LanMessengerEngine(svcB);
            engineA.Start();
            engineB.Start();

            var msgReceivedTcs = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var replyReceivedTcs = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var editedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pinnedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int rxCount = 0;
            engineB.MessageReceived += m =>
            {
                if (Interlocked.Increment(ref rxCount) == 1) msgReceivedTcs.TrySetResult(m);
                else replyReceivedTcs.TrySetResult(m);
            };
            engineB.MessageEdited += (_, id) => editedTcs.TrySetResult(id);
            engineB.MessagePinUpdated += (_, id) => pinnedTcs.TrySetResult(id);

            var manualB = engineA.AddManualPeer("127.0.0.1", engineB.BoundTcpPort, engineB.BoundUdpTransportPort);
            var connectedB = await engineA.ConnectPeerAsync(manualB.DeviceId);

            var orig = await engineA.SendTextAsync(connectedB.DeviceId, "Original message text");
            var rxOrig = await msgReceivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxOrig.Id == orig.Id, "Original message delivered");

            // Reply with snapshot
            var reply = await engineA.SendTextAsync(connectedB.DeviceId, "This is my reply", orig);
            var rxReply = await replyReceivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxReply.ReplyToMessageId == orig.Id, "ReplyToMessageId synced");
            Assert(rxReply.ReplyToSenderName == "Alice", "ReplyToSenderName synced");
            Assert(rxReply.ReplyToPreview == "Original message text", "ReplyToPreview synced");

            // Edit original message
            Assert(await engineA.EditMessageAsync(connectedB.DeviceId, orig.Id, "Edited message text"), "Edit succeeded");
            var editedId = await editedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(editedId == orig.Id, "Edit synced to B");
            var bOrigAfterEdit = engineB.GetChatHistory(engineA.Settings.DeviceId).First(m => m.Id == orig.Id);
            Assert(bOrigAfterEdit.Text == "Edited message text" && bOrigAfterEdit.EditedUtc.HasValue, "B updated text and EditedUtc");

            // Pin message
            Assert(await engineA.SetMessagePinnedAsync(connectedB.DeviceId, orig.Id, true), "Pin succeeded");
            var pinnedId = await pinnedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(pinnedId == orig.Id, "Pin synced to B");
            Assert(engineB.GetChatHistory(engineA.Settings.DeviceId).First(m => m.Id == orig.Id).IsPinned, "B marked message pinned");

            // Verify SQLite persistence reload
            using var reloadStore = new SqliteDatabaseStore(dirB);
            var loaded = reloadStore.LoadMessages(engineA.Settings.DeviceId);
            var reloadedOrig = loaded.First(m => m.Id == orig.Id);
            var reloadedReply = loaded.First(m => m.Id == reply.Id);
            Assert(reloadedOrig.Text == "Edited message text" && reloadedOrig.IsPinned && reloadedOrig.EditedUtc.HasValue, "SQLite preserved edit and pin");
            Assert(reloadedReply.ReplyToMessageId == orig.Id && reloadedReply.ReplyToPreview == "Original message text", "SQLite preserved reply snapshot");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(dirA);
            SqliteDatabaseStoreCleanup(dirB);
        }
    }

    private static void TestCodeBlockParserAndUrls()
    {
        string md = "Intro text\n```csharp\nvar x = 42;\nConsole.WriteLine(x);\n```\nCheck https://example.com/docs.";
        Assert(AiLocalShare.Core.Helpers.CodeBlockParser.ContainsCodeBlock(md), "Detects fenced code block");
        var segments = AiLocalShare.Core.Helpers.CodeBlockParser.Parse(md);
        Assert(segments.Count == 3, $"Expected 3 segments, got {segments.Count}");
        Assert(!segments[0].IsCodeBlock && segments[0].Text == "Intro text", "Leading text segment");
        Assert(segments[1].IsCodeBlock && segments[1].Language == "csharp" && segments[1].Text.Contains("var x = 42;"), "Code block segment");
        Assert(!segments[2].IsCodeBlock && segments[2].Text.Contains("https://example.com/docs"), "Trailing text segment");

        var urls = AiLocalShare.Core.Helpers.CodeBlockParser.ExtractUrls(md);
        Assert(urls.Count == 1 && urls[0] == "https://example.com/docs", "Extracted URL cleanly without trailing period");

        string longText = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"Line {i}"));
        Assert(AiLocalShare.Core.Helpers.CodeBlockParser.IsLongMessage(longText), "Detects long message (>18 lines)");
        string preview = AiLocalShare.Core.Helpers.CodeBlockParser.BuildCollapsedPreview(longText, maxLines: 5);
        Assert(preview.EndsWith("…") && preview.Length < longText.Length, "Collapsed preview truncates with ellipsis");
    }

    private static async Task TestAnnotateAndPauseRoundtripAsync()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "ails_test_capA_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "ails_test_capB_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svcA = new SettingsService(dirA);
            var sA = svcA.Load();
            sA.DisplayName = "PeerA";
            sA.DiscoveryPort = 0; sA.TcpListenPort = 0; sA.UdpTransportPort = 0; sA.MediaUdpPort = 0; sA.MediaTcpPort = 0;
            sA.EnableEncryption = true; sA.EnableDebugLog = false;
            svcA.Save(sA);

            var svcB = new SettingsService(dirB);
            var sB = svcB.Load();
            sB.DisplayName = "PeerB";
            sB.DiscoveryPort = 0; sB.TcpListenPort = 0; sB.UdpTransportPort = 0; sB.MediaUdpPort = 0; sB.MediaTcpPort = 0;
            sB.EnableEncryption = true; sB.EnableDebugLog = false;
            svcB.Save(sB);

            using var engineA = new LanMessengerEngine(svcA);
            using var engineB = new LanMessengerEngine(svcB);
            engineA.Start();
            engineB.Start();

            var annotTcs = new TaskCompletionSource<CallAnnotateOpPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var clrTcs = new TaskCompletionSource<CallAnnotateClearPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            engineB.CallAnnotateOpReceived += (_, p) => annotTcs.TrySetResult(p);
            engineB.CallAnnotateClearReceived += (_, p) => clrTcs.TrySetResult(p);

            var manualB = engineA.AddManualPeer("127.0.0.1", engineB.BoundTcpPort, engineB.BoundUdpTransportPort);
            var connectedB = await engineA.ConnectPeerAsync(manualB.DeviceId);

            // CallAnnotateOp & Clear roundtrip
            engineA.SendCallAnnotateOp(connectedB.DeviceId, new CallAnnotateOpPayload
            {
                CallId = "call-99",
                OpType = "Stroke",
                Kind = "Arrow",
                ColorHex = "#EF4444",
                PointsXy = [0.1, 0.2, 0.8, 0.9]
            });
            var rxAnnot = await annotTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxAnnot.CallId == "call-99" && rxAnnot.Kind == "Arrow" && rxAnnot.PointsXy?.Count == 4, "CallAnnotateOp mismatch");

            engineA.SendCallAnnotateClear(connectedB.DeviceId, "call-99");
            var rxClr = await clrTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(rxClr.CallId == "call-99", "CallAnnotateClear mismatch");

            // Frame codec roundtrip for FilePause / FileResume
            var pauseBytes = FrameCodec.SerializeFrame(FrameType.FilePause, FrameFlags.None,
                FrameCodec.SerializeJson(new FilePausePayload { TransferId = "tid-1", Reason = "Paused" }));
            using var ms = new MemoryStream(pauseBytes);
            var f = await FrameCodec.ReadFrameAsync(ms, CancellationToken.None);
            Assert(f is { Type: FrameType.FilePause }, "FilePause frame roundtrip ok");

            var resumeBytes = FrameCodec.SerializeFrame(FrameType.FileResume, FrameFlags.None,
                FrameCodec.SerializeJson(new FileResumePayload { TransferId = "tid-1", ResumeOffset = 1024 }));
            using var ms2 = new MemoryStream(resumeBytes);
            var f2 = await FrameCodec.ReadFrameAsync(ms2, CancellationToken.None);
            var rp = FrameCodec.DeserializeJson<FileResumePayload>(f2!.Payload);
            Assert(f2.Type == FrameType.FileResume && rp?.ResumeOffset == 1024, "FileResume frame roundtrip ok");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(dirA);
            SqliteDatabaseStoreCleanup(dirB);
        }
    }

    private static void TestTetrisAdvancedMechanics()
    {
        // 1. Dynamic drought-boost RNG: fair identical seed & hard pity gap <= 11
        var r1 = new TetrisEngine(new TetrisConfig(Width: 10, Height: 20, Seed: 778899, RngMode: PieceRngMode.DynamicDroughtBoost));
        var r2 = new TetrisEngine(new TetrisConfig(Width: 10, Height: 20, Seed: 778899, RngMode: PieceRngMode.DynamicDroughtBoost));
        var lastSeen = new int[8];
        int maxGap = 0;
        for (int i = 1; i <= 250; i++)
        {
            Assert(r1.ActiveKind == r2.ActiveKind, $"Dynamic RNG must stay deterministic for shared seed at piece {i}");
            int k = (int)r1.ActiveKind;
            if (lastSeen[k] > 0)
                maxGap = Math.Max(maxGap, i - lastSeen[k]);
            lastSeen[k] = i;
            r1.HardDrop();
            r2.HardDrop();
            if (r1.IsGameOver) { r1.Reset(778899 + i); r2.Reset(778899 + i); Array.Clear(lastSeen); }
        }
        Assert(maxGap <= TetrisEngine.HardDroughtPity + 2, $"Dynamic drought pity violated (maxGap={maxGap})");

        // 2. Configurable SHIFT charges (default 3, custom up to 99): exact block conservation + rigid group + charge depletion
        var shiftEng = new TetrisEngine(new TetrisConfig(Width: 16, Height: 20, Seed: 31415, EnableSpecialBlocks: true));
        Assert(shiftEng.MaxShiftCharges == 3 && shiftEng.ShiftsRemaining == 3, "Default Shift charges must be 3");
        shiftEng.ReceiveGarbage(4);
        shiftEng.HardDrop();
        int countBefore = shiftEng.CreateSnapshot().VisibleCells.Count(c => c != 0);
        Assert(countBefore >= 20, $"Expected enough settled blocks before Shift, got {countBefore}");

        var shiftEv = shiftEng.TryShiftBoard();
        Assert(shiftEv is not null, "1st Shift must succeed");
        Assert(shiftEng.ShiftsRemaining == 2 && shiftEng.ShiftAvailable, "2 Shift charges should remain after 1st use");
        Assert(shiftEv!.Moves.Length == countBefore, $"Shift move count ({shiftEv.Moves.Length}) must equal block count ({countBefore})");
        int countAfter = shiftEng.CreateSnapshot().VisibleCells.Count(c => c != 0);
        Assert(countAfter == countBefore, $"Shift must conserve total block count (before={countBefore}, after={countAfter})");
        Assert(shiftEv.OpportunityRows.Length >= 1, "Smart Shift should create at least 1 near-clear opportunity row");
        // Verify rigid-shape preservation: intact 4-cell group keeps identical cell count & outside-frame float coords
        var intactGroup = shiftEv.Moves.GroupBy(m => m.GroupId).FirstOrDefault(g => g.Count() == 4);
        Assert(intactGroup is not null, "Shift must preserve intact 4-cell tetromino as one rigid group");
        var firstMove = intactGroup!.First();
        Assert(intactGroup!.All(m => m.FloatXNorm == firstMove.FloatXNorm && m.FloatYNorm == firstMove.FloatYNorm),
            "All cells of an intact shifted piece must share the same outside-frame float anchor");
        Assert(shiftEng.TryShiftBoard() is not null && shiftEng.ShiftsRemaining == 1, "2nd Shift must succeed");
        Assert(shiftEng.TryShiftBoard() is not null && shiftEng.ShiftsRemaining == 0 && !shiftEng.ShiftAvailable, "3rd Shift must exhaust charges");
        Assert(shiftEng.TryShiftBoard() is null, "4th Shift must be rejected after exhausting 3 charges");

        // Custom 99 Shift charges check
        var shift99 = new TetrisEngine(new TetrisConfig(Width: 10, Height: 20, Seed: 123, MaxShiftCharges: 99));
        Assert(shift99.MaxShiftCharges == 99 && shift99.ShiftsRemaining == 99, "Custom 99 Shift charges must be preserved");

        // 3. Debuffs (SpeedSpike & LockHold) and decay
        double baseGrav = shiftEng.GetGravityIntervalMs();
        shiftEng.ApplyDebuff(GameSkillKind.SpeedSpike, 3.0);
        Assert(shiftEng.GetGravityIntervalMs() < baseGrav * 0.6, "SpeedSpike must accelerate gravity");
        shiftEng.ApplyDebuff(GameSkillKind.LockHold, 2.0);
        Assert(!shiftEng.TryHold(), "LockHold must block Hold");
        for (int t = 0; t < 40; t++) shiftEng.Tick(100);
        Assert(shiftEng.HoldLockedSec == 0 && shiftEng.SpeedSpikeSec == 0, "Debuffs must decay cleanly to 0");

        // 4. Pure Master AI Hint (allowErrors: false) works across 10/16/20 cols
        var rng = new Random(1);
        foreach (int w in new[] { 10, 16, 20 })
        {
            var hintEng = new TetrisEngine(new TetrisConfig(
                Width: w, Height: 20, Seed: 555 + w,
                RngMode: PieceRngMode.DynamicDroughtBoost,
                EnableSkillsAndZone: true, EnableSpecialBlocks: true,
                EnableCascadeGravity: true, EnablePartialClear: w >= 16));
            var hint = TetrisAiPlayer.ChooseBestMove(hintEng, TetrisAiDifficulty.Master, rng, allowHold: hintEng.CanHoldNow, allowErrors: false);
            Assert(!hint.IsBlunder && hint.Score > double.NegativeInfinity, $"Valid optimal AI hint required for width {w}");
            // After pressing Hold, hint must NEVER keep suggesting Hold again for the previous piece
            Assert(hintEng.TryHold(), $"Hold should succeed on width {w}");
            Assert(!hintEng.CanHoldNow, $"CanHoldNow must be false right after Hold on width {w}");
            var postHoldHint = TetrisAiPlayer.ChooseBestMove(hintEng, TetrisAiDifficulty.Master, rng, allowHold: hintEng.CanHoldNow, allowErrors: false);
            Assert(!postHoldHint.UseHold, $"Post-Hold hint must NOT suggest holding previous piece again on width {w}");
            for (int step = 0; step < 12; step++) hintEng.HardDrop();
        }
    }

    private static void TestGomokuEngineAndAi()
    {
        var eng = new GomokuEngine(new GomokuConfig(BoardSize: 15));
        // Build diagonal 5-in-a-row win for Black (free rule)
        for (int i = 0; i < 4; i++)
        {
            Assert(eng.TryPlace(4 + i, 4 + i, GomokuStone.Black), "Black diagonal move");
            Assert(eng.TryPlace(1 + i, 10, GomokuStone.White), "White distraction move");
        }
        Assert(eng.Threats.Length > 0, "Should detect open-4 / live-3 threats before win");
        Assert(eng.Threats.Any(t => t.Severity == 4 && t.CriticalCells is not null && t.CriticalCells.Any(c => c.X == 8 && c.Y == 8))
            && eng.Threats.Any(t => t.Severity == 4 && t.CriticalCells is not null && t.CriticalCells.Any(c => c.X == 3 && c.Y == 3)),
            "Open-4 threat must expose exact CriticalCells (3,3) and (8,8)!");
        Assert(eng.TryPlace(8, 8, GomokuStone.Black), "Winning 5th stone");
        Assert(eng.IsGameOver && eng.Winner == GomokuStone.Black && eng.WinLine.Length >= 5, "Black should win with 5-line");

        // Undo reverts cleanly
        Assert(eng.UndoLast(1) && !eng.IsGameOver && eng.CurrentTurn == GomokuStone.Black, "Undo restores playability");

        // AI must immediately take winning move (either end of the open-4 diagonal)!
        var winMove = GomokuAiPlayer.ChooseBestMove(eng.CloneRawBoard(), 15, GomokuStone.Black, TetrisAiDifficulty.Medium, new Random(1));
        Assert((winMove.X == 8 && winMove.Y == 8) || (winMove.X == 3 && winMove.Y == 3), $"AI should take instant win (got {winMove.X},{winMove.Y})");

        // AI must block opponent's immediate win!
        var blockEng = new GomokuEngine(new GomokuConfig(BoardSize: 15));
        for (int i = 0; i < 4; i++)
        {
            blockEng.TryPlace(3 + i, 7, GomokuStone.Black);
            blockEng.TryPlace(3 + i, 9, GomokuStone.White);
        }
        // Black threatens (7,7) and (2,7); White plays (7,7) or (2,7) — wait White has open-4 too, test pure block:
        var pureBlock = new GomokuEngine(new GomokuConfig(BoardSize: 15));
        pureBlock.TryPlace(5, 5, GomokuStone.Black); pureBlock.TryPlace(0, 0, GomokuStone.White);
        pureBlock.TryPlace(6, 5, GomokuStone.Black); pureBlock.TryPlace(0, 1, GomokuStone.White);
        pureBlock.TryPlace(7, 5, GomokuStone.Black); pureBlock.TryPlace(0, 2, GomokuStone.White);
        pureBlock.TryPlace(8, 5, GomokuStone.Black);
        var blk = GomokuAiPlayer.ChooseBestMove(pureBlock.CloneRawBoard(), 15, GomokuStone.White, TetrisAiDifficulty.Hard, new Random(2));
        Assert(blk.Y == 5 && (blk.X == 4 || blk.X == 9), $"Hard AI must block open-4 (got {blk.X},{blk.Y})");

        // Verify broken-4 (XX_XX), broken live-3 (_X_XX_), and key fork cell detection
        var gapEng = new GomokuEngine(new GomokuConfig(BoardSize: 15));
        gapEng.TryPlace(0, 0, GomokuStone.Black); gapEng.TryPlace(4, 4, GomokuStone.White);
        gapEng.TryPlace(0, 1, GomokuStone.Black); gapEng.TryPlace(5, 4, GomokuStone.White);
        gapEng.TryPlace(0, 2, GomokuStone.Black); gapEng.TryPlace(7, 4, GomokuStone.White);
        gapEng.TryPlace(0, 3, GomokuStone.Black); gapEng.TryPlace(8, 4, GomokuStone.White);
        Assert(gapEng.Threats.Any(t => t.Owner == GomokuStone.White && t.Severity == 4 && t.CriticalCells is not null && t.CriticalCells.Any(c => c.X == 6 && c.Y == 4)),
            "Broken-4 (XX_XX) must mark gap (6,4) as critical!");

        var forkEng = new GomokuEngine(new GomokuConfig(BoardSize: 15));
        forkEng.TryPlace(0, 0, GomokuStone.Black); forkEng.TryPlace(6, 5, GomokuStone.White);
        forkEng.TryPlace(0, 1, GomokuStone.Black); forkEng.TryPlace(6, 6, GomokuStone.White);
        forkEng.TryPlace(0, 2, GomokuStone.Black); forkEng.TryPlace(5, 7, GomokuStone.White);
        forkEng.TryPlace(0, 3, GomokuStone.Black); forkEng.TryPlace(7, 7, GomokuStone.White);
        Assert(forkEng.Threats.Any(t => t.Owner == GomokuStone.White && t.CriticalCells is not null && t.CriticalCells.Any(c => c.X == 6 && c.Y == 7)),
            "Double live-3 fork point (6,7) must be flagged as critical!");

        // AI broken-4 (●●_●●) instant win & mandatory block across Medium/Hard/Master
        var b4Board = new byte[15 * 15];
        b4Board[7 * 15 + 4] = (byte)GomokuStone.Black;
        b4Board[7 * 15 + 5] = (byte)GomokuStone.Black;
        b4Board[7 * 15 + 7] = (byte)GomokuStone.Black;
        b4Board[7 * 15 + 8] = (byte)GomokuStone.Black;
        b4Board[0 * 15 + 0] = (byte)GomokuStone.White;
        b4Board[2 * 15 + 0] = (byte)GomokuStone.White;
        b4Board[4 * 15 + 0] = (byte)GomokuStone.White;
        b4Board[0 * 15 + 2] = (byte)GomokuStone.White;
        foreach (var tier in new[] { TetrisAiDifficulty.Medium, TetrisAiDifficulty.Hard, TetrisAiDifficulty.Master })
        {
            var winB4 = GomokuAiPlayer.ChooseBestMove(b4Board, 15, GomokuStone.Black, tier, new Random(10));
            Assert(winB4.X == 6 && winB4.Y == 7 && winB4.IsWinning,
                $"Gomoku {tier} must win immediately on broken-4 gap (6,7), got ({winB4.X},{winB4.Y})");
            var blkB4 = GomokuAiPlayer.ChooseBestMove(b4Board, 15, GomokuStone.White, tier, new Random(11));
            Assert(blkB4.X == 6 && blkB4.Y == 7 && blkB4.IsMustBlock,
                $"Gomoku {tier} must block opponent broken-4 gap (6,7), got ({blkB4.X},{blkB4.Y})");
        }

        // AI broken live-3 (_●_●●_) defense: Hard & Master must neutralize the lethal gap/flank
        var b3Board = new byte[15 * 15];
        b3Board[7 * 15 + 5] = (byte)GomokuStone.Black;
        b3Board[7 * 15 + 7] = (byte)GomokuStone.Black;
        b3Board[7 * 15 + 8] = (byte)GomokuStone.Black;
        b3Board[0 * 15 + 0] = (byte)GomokuStone.White;
        b3Board[2 * 15 + 0] = (byte)GomokuStone.White;
        b3Board[0 * 15 + 2] = (byte)GomokuStone.White;
        foreach (var tier in new[] { TetrisAiDifficulty.Hard, TetrisAiDifficulty.Master })
        {
            var blkB3 = GomokuAiPlayer.ChooseBestMove(b3Board, 15, GomokuStone.White, tier, new Random(12));
            Assert(blkB3.Y == 7 && (blkB3.X == 6 || blkB3.X == 4 || blkB3.X == 9),
                $"Gomoku {tier} must neutralize broken live-3 (_●_●●_), got ({blkB3.X},{blkB3.Y})");
        }

        // Textbook multi-step VCF forced win under opponent live-3 counter-threat:
        // Black plays (7,7) [Rush-4 on row 7, White forced to (8,7)]
        // -> Black plays (7,5) [Rush-4 on col 7, White forced to (7,8)]
        // -> Black plays (8,6) or (4,2) [Open-4 on main diagonal -> unstoppable win!]
        var vcfBoard = new byte[15 * 15];
        vcfBoard[7 * 15 + 3] = (byte)GomokuStone.White; // blocks left of row 7
        vcfBoard[7 * 15 + 4] = (byte)GomokuStone.Black;
        vcfBoard[7 * 15 + 5] = (byte)GomokuStone.Black;
        vcfBoard[7 * 15 + 6] = (byte)GomokuStone.Black;
        vcfBoard[3 * 15 + 7] = (byte)GomokuStone.White; // blocks top of col 7
        vcfBoard[4 * 15 + 7] = (byte)GomokuStone.Black;
        vcfBoard[6 * 15 + 7] = (byte)GomokuStone.Black;
        vcfBoard[3 * 15 + 5] = (byte)GomokuStone.Black; // diagonal (5,3)-(6,4)-(7,5)
        vcfBoard[4 * 15 + 6] = (byte)GomokuStone.Black;
        // White has an active live-3 elsewhere so non-VCF play would lose!
        vcfBoard[2 * 15 + 11] = (byte)GomokuStone.White;
        vcfBoard[3 * 15 + 11] = (byte)GomokuStone.White;
        vcfBoard[4 * 15 + 11] = (byte)GomokuStone.White;
        var vcfMove = GomokuAiPlayer.ChooseBestMove(vcfBoard, 15, GomokuStone.Black, TetrisAiDifficulty.Master, new Random(13));
        Assert(vcfMove.X == 7 && vcfMove.Y == 7 && vcfMove.IsWinning,
            $"Gomoku Master must find 5-ply VCF forced win starting at (7,7), got ({vcfMove.X},{vcfMove.Y}) win={vcfMove.IsWinning}");

        // 4-tier smoke check: Easy / Medium / Hard / Master all return legal empty cells
        foreach (var tier in new[] { TetrisAiDifficulty.Easy, TetrisAiDifficulty.Medium, TetrisAiDifficulty.Hard, TetrisAiDifficulty.Master })
        {
            var mv = GomokuAiPlayer.ChooseBestMove(b3Board, 15, GomokuStone.White, tier, new Random(14));
            Assert(mv.X is >= 0 and < 15 && mv.Y is >= 0 and < 15 && b3Board[mv.Y * 15 + mv.X] == 0,
                $"Gomoku {tier} must return a legal empty cell");
        }

        // SQLite per-game isolation
        string dir = Path.Combine(Path.GetTempPath(), "ails_test_multi_game_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new SqliteDatabaseStore(dir);
            store.RecordGameScore("Gomoku", 15, "AiHard", 22, 0, 15, true, "AI-Hard");
            store.RecordGameScore("Puyo", 6, "Solo", 1800, 4, 2, false, null);
            store.RecordGameScore("Columns", 6, "Pvp", 2400, 18, 2, true, "Bob");
            Assert(store.GetGameStats("Gomoku", 15).AiWins == 1, "Gomoku AI win recorded");
            Assert(store.GetGameStats("Puyo", 6).BestSoloScore == 1800, "Puyo solo score recorded");
            Assert(store.GetGameStats("Columns", 6).PvpWins == 1, "Columns PvP win recorded");
            Assert(store.GetGameStats("Tetris", 15).AiWins == 0, "Tetris stats remain isolated");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static void TestPuyoEngineAndAi()
    {
        var p1 = new PuyoEngine(new PuyoConfig(6, 12, 4, 1, Seed: 112233));
        var p2 = new PuyoEngine(new PuyoConfig(6, 12, 4, 1, Seed: 112233));
        Assert(p1.ActivePivotColor == p2.ActivePivotColor && p1.ActiveSubColor == p2.ActiveSubColor, "Same seed must produce identical Puyo pairs");

        // Verify 4-connected match + adjacent garbage clearing simulation
        int w = 6, h = 12, buf = PuyoEngine.BufferRows;
        var grid = new byte[w * (h + buf)];
        int bottom = h + buf - 1;
        grid[bottom * w + 0] = (byte)PuyoColor.Red;
        grid[bottom * w + 1] = (byte)PuyoColor.Red;
        grid[(bottom - 1) * w + 0] = (byte)PuyoColor.Red;
        grid[bottom * w + 2] = (byte)PuyoColor.Garbage; // adjacent nuisance must shatter!
        PuyoEngine.SimulateApplyAndCascade(grid, w, h, buf, 1, 0, (byte)PuyoColor.Red, (byte)PuyoColor.Blue,
            out int maxChain, out int popped, out int garbPopped);
        Assert(maxChain >= 1 && popped == 4 && garbPopped == 1, $"Expected 4-match + 1 garbage pop (got chain={maxChain}, pop={popped}, garb={garbPopped})");

        // Run AI for a few seconds of simulated time
        var aiEng = new PuyoEngine(new PuyoConfig(6, 12, 4, 1, Seed: 556677));
        var ai = new PuyoAiPlayer(aiEng, TetrisAiDifficulty.Hard, seed: 7);
        for (int i = 0; i < 600; i++) ai.Tick(20);
        Assert(aiEng.Score > 0, "Puyo AI should move and soft-drop pieces to earn score");

        // Garbage receiving & offset check
        aiEng.ReceiveGarbage(6);
        Assert(aiEng.PendingGarbage == 6, "Pending garbage should accumulate");

        // Colored garbage mode (default): drops clearable normal colors 1..ColorCount, zero gray nuisance orbs
        var colEng = new PuyoEngine(new PuyoConfig(6, 12, 4, 1, Seed: 13579, GarbageMode: GameGarbageMode.Colored));
        colEng.ReceiveGarbage(30);
        colEng.HardDrop();
        for (int i = 0; i < 40 && colEng.Phase != PuyoPhase.DroppingGarbage; i++) colEng.Tick(40);
        var colSnap = colEng.CreateSnapshot();
        int coloredCount = colSnap.VisibleCells.Count(c => c >= 1 && c <= 4);
        int grayCount = colSnap.VisibleCells.Count(c => c == (byte)PuyoColor.Garbage);
        Assert(grayCount == 0 && coloredCount >= 30, $"Puyo Colored garbage should contain zero gray orbs and >=30 colored orbs (gray={grayCount}, colored={coloredCount})");
    }

    private static void TestColumnsEngineAndAi()
    {
        var eng = new ColumnsEngine(new ColumnsConfig(6, 13, 6, 1, Seed: 445566, EnableMagicGem: true));
        var g0 = (eng.ActiveGems[0], eng.ActiveGems[1], eng.ActiveGems[2]);
        Assert(eng.TryCycle(+1), "Columns cycle should succeed");
        Assert(eng.ActiveGems[0] == g0.Item3 && eng.ActiveGems[1] == g0.Item1 && eng.ActiveGems[2] == g0.Item2, "Cycle(+1) rotates bottom gem to top");
        int midXBefore = eng.ActiveX;
        int midYBefore = eng.ActiveBottomY - 1;
        Assert(eng.TryRotate(+1) && eng.ActiveRotation == 1 && ColumnsEngine.GetShapeWidth(eng.ActiveKind, eng.ActiveRotation) == 3,
            "Bar3 rotates from vertical (1x3) to horizontal (3x1)");
        Assert(eng.ActiveX + 1 == midXBefore && eng.ActiveBottomY == midYBefore,
            $"Bar3 rotation must pivot around center gem (expected ({midXBefore},{midYBefore}), got ({eng.ActiveX + 1},{eng.ActiveBottomY}))");
        Assert(eng.TryRotate(-1) && eng.ActiveRotation == 0 && eng.ActiveX == midXBefore && eng.ActiveBottomY - 1 == midYBefore,
            "Bar3 rotates back to vertical around exact same center gem");

        // Verify diagonal 3-match + adjacent petrified stone break
        int w = 6, h = 13, buf = ColumnsEngine.BufferRows;
        var grid = new byte[w * (h + buf)];
        int bot = h + buf - 1;
        grid[bot * w + 0] = (byte)ColumnsGem.Ruby;
        grid[(bot - 1) * w + 1] = (byte)ColumnsGem.Ruby;
        grid[(bot - 2) * w + 2] = (byte)ColumnsGem.Ruby;
        grid[bot * w + 1] = (byte)ColumnsGem.Stone; // adjacent to (0,bot) and (1,bot-1)
        var (matched, lines, stones) = ColumnsEngine.FindMatches(grid, w, h, buf);
        Assert(matched.Count == 3 && lines.Count == 1 && stones.Count == 1, $"Expected diagonal 3-match + 1 broken stone (got m={matched.Count}, l={lines.Count}, s={stones.Count})");

        // Verify AI runs smoothly across 4-axis board
        var aiEng = new ColumnsEngine(new ColumnsConfig(6, 13, 6, 1, Seed: 998877, EnableMagicGem: true));
        var ai = new ColumnsAiPlayer(aiEng, TetrisAiDifficulty.Hard, seed: 9);
        for (int i = 0; i < 600; i++) ai.Tick(20);
        Assert(aiEng.Score > 0, "Columns AI should place pieces and earn score");

        // Verify bottom-rising stone row queue
        aiEng.ReceiveGarbageRows(2);
        Assert(aiEng.PendingGarbageRows == 2, "Pending stone rows should queue properly");

        // Colored garbage mode (default): rises normal clearable gems 1..ColorCount, zero gray stones
        var cColEng = new ColumnsEngine(new ColumnsConfig(6, 13, 6, 1, Seed: 24680, EnableMagicGem: false, GarbageMode: GameGarbageMode.Colored));
        cColEng.ReceiveGarbageRows(2);
        cColEng.HardDrop();
        for (int i = 0; i < 40 && cColEng.Phase != ColumnsPhase.ApplyingGarbage; i++) cColEng.Tick(40);
        var cColSnap = cColEng.CreateSnapshot();
        int stoneCount = cColSnap.VisibleCells.Count(c => c == (byte)ColumnsGem.Stone);
        int botGems = cColSnap.VisibleCells.Skip((cColSnap.Height - 2) * cColSnap.Width).Count(c => c >= 1 && c <= 6);
        Assert(stoneCount == 0 && botGems == cColSnap.Width * 2, $"Columns Colored garbage rows must contain zero stones and all normal gems (stones={stoneCount}, botGems={botGems})");

        // Verify Square 10x10 board + 2x2 Square Block + Mixed shape mode AI & cycling
        var sqEng = new ColumnsEngine(new ColumnsConfig(10, 10, 6, 1, Seed: 771122, EnableMagicGem: true, PieceShapeMode: ColumnsPieceShapeMode.Square2x2));
        Assert(sqEng.Width == 10 && sqEng.Height == 10 && sqEng.ActiveGemCount == 4, "Square 10x10 with 2x2 block initialized");
        var sg0 = sqEng.ActiveGems.Take(4).ToArray();
        Assert(sqEng.TryCycle(+1) && sqEng.ActiveGems[0] == sg0[3] && sqEng.ActiveGems[1] == sg0[0], "2x2 square cycle shifts colors cleanly");
        var sqAi = new ColumnsAiPlayer(sqEng, TetrisAiDifficulty.Hard, seed: 3);
        for (int i = 0; i < 400; i++) sqAi.Tick(20);
        Assert(sqEng.Score > 0, "Square 10x10 2x2 AI should place pieces and score");

        var mixEng = new ColumnsEngine(new ColumnsConfig(12, 12, 6, 1, Seed: 882233, EnableMagicGem: true, PieceShapeMode: ColumnsPieceShapeMode.Mixed));
        var mixAi = new ColumnsAiPlayer(mixEng, TetrisAiDifficulty.Medium, seed: 5);
        for (int i = 0; i < 350; i++) mixAi.Tick(20);
        Assert(mixEng.Score > 0, "Mixed shape 12x12 AI should play cleanly");

        // Verify smart dynamic strategy switching (BuildBig on sparse 12x12 vs Survive on high-danger board)
        var sparse12 = new byte[12 * (12 + ColumnsEngine.BufferRows)];
        Assert(ColumnsAiPlayer.DetermineStrategy(sparse12, 12, 12, ColumnsEngine.BufferRows, 0) == ColumnsAiStrategy.BuildBig,
            "Sparse 12x12 board must choose BuildBig strategy");
        Assert(ColumnsAiPlayer.DetermineStrategy(sparse12, 12, 12, ColumnsEngine.BufferRows, 2) == ColumnsAiStrategy.Survive,
            "Pending garbage rows >= 2 must switch immediately to Survive strategy");
        var crowded12 = new byte[12 * (12 + ColumnsEngine.BufferRows)];
        for (int y = ColumnsEngine.BufferRows + 1; y < 12 + ColumnsEngine.BufferRows; y++)
            for (int x = 0; x < 12; x++) crowded12[y * 12 + x] = (byte)ColumnsGem.Ruby;
        Assert(ColumnsAiPlayer.DetermineStrategy(crowded12, 12, 12, ColumnsEngine.BufferRows, 0) == ColumnsAiStrategy.Survive,
            "Crowded 12x12 board must switch immediately to Survive strategy");
    }

    private static void TestSnakeEngineAndAi()
    {
        // Verify large PC arena presets (80x45 default, 100x50 ultra wide)
        var mega = new SnakeEngine(new SnakeConfig(100, 50, AiSnakeCount: 4, WrapWalls: true, EnablePortals: true, Seed: 123456), TetrisAiDifficulty.Hard);
        var snap0 = mega.CreateSnapshot();
        Assert(snap0.Width == 100 && snap0.Height == 50 && snap0.Snakes.Length == 5,
            $"100x50 arena should spawn 1 player + 4 AI snakes (got {snap0.Width}x{snap0.Height}, {snap0.Snakes.Length} snakes)");
        Assert(snap0.Portals.Length == 2, "100x50 arena should initialize 2 bidirectional portal pairs");

        var hd = new SnakeEngine(new SnakeConfig(80, 45, AiSnakeCount: 3, WrapWalls: false, EnablePortals: true, Seed: 654321, TreasureRateMultiplier: 1.0, SpecialTreasureRateMultiplier: 1.0), TetrisAiDifficulty.Medium);
        var hdSnap = hd.CreateSnapshot();
        Assert(hd.Width == 80 && hd.Height == 45 && hdSnap.Snakes.Length == 4, "80x45 HD arena spawns 4 snakes");

        // Verify default treasure density (60%) & boosted special rate (160%)
        var defRate = new SnakeEngine(new SnakeConfig(80, 45, AiSnakeCount: 2, WrapWalls: true, EnablePortals: false, Seed: 777), TetrisAiDifficulty.Medium);
        Assert(Math.Abs(defRate.TreasureRateMultiplier - 0.60) < 0.001 && Math.Abs(defRate.SpecialTreasureRateMultiplier - 1.60) < 0.001,
            "Default Snake treasure rates must be 60% density and 160% special rate");
        Assert(defRate.TargetOrbCount < 25, $"Default 60% density on 80x45 should stay well below 25 orbs (got {defRate.TargetOrbCount})");

        // Verify 360° FreeAngle mode: non-orthogonal movement, rudder steering, no self-collision & AI
        var freeEng = new SnakeEngine(new SnakeConfig(80, 45, AiSnakeCount: 2, WrapWalls: true, EnablePortals: false, Seed: 888, MovementMode: SnakeMovementMode.FreeAngle360), TetrisAiDifficulty.Medium);
        var f0 = freeEng.CreateSnapshot().Snakes[0];
        Assert(f0.IsFreeAngle && f0.BodyFloatXY is { Length: >= 12 }, "FreeAngle360 must expose IsFreeAngle and continuous BodyFloatXY");
        double targetRad = 37.0 * Math.PI / 180.0;
        freeEng.SetTargetHeading(1, targetRad);
        for (int i = 0; i < 20; i++) freeEng.Tick(20);
        var f1 = freeEng.CreateSnapshot().Snakes[0];
        Assert(f1.IsAlive && f1.BodyFloatXY![0] > f0.BodyFloatXY![0] + 0.5f && f1.BodyFloatXY[1] > f0.BodyFloatXY[1] + 0.5f,
            "FreeAngle360 snake must advance smoothly along diagonal 37° heading");
        double hBeforeRudder = f1.HeadingRad;
        freeEng.SetRudderSteer(1, +1);
        for (int i = 0; i < 25; i++) freeEng.Tick(25); // tight circle — must NOT self-collide!
        var f2 = freeEng.CreateSnapshot().Snakes[0];
        Assert(f2.IsAlive && Math.Abs(f2.HeadingRad - hBeforeRudder) > 0.2,
            "FreeAngle360 rudder turning must steer smoothly without self-collision");

        // Verify 4-player LAN Snake modes (2H+2AI and 4H with named players & independent direction queuing)
        var s2h2ai = new SnakeEngine(new SnakeConfig(80, 45, AiSnakeCount: 2, WrapWalls: true, EnablePortals: true, Seed: 4444, HumanCount: 2, PlayerNames: ["HostA", "PeerB"]), TetrisAiDifficulty.Hard);
        var s2Snap = s2h2ai.CreateSnapshot();
        Assert(s2Snap.Snakes.Length == 4 && s2Snap.Snakes.Count(s => s.IsHuman) == 2 && s2Snap.Snakes[1].Name == "PeerB",
            "Snake 2H+2AI mode should spawn 2 named human snakes + 2 AI snakes");
        var s4h = new SnakeEngine(new SnakeConfig(80, 45, AiSnakeCount: 0, WrapWalls: true, EnablePortals: true, Seed: 5555, HumanCount: 4, PlayerNames: ["P1", "P2", "P3", "P4"]), TetrisAiDifficulty.Medium);
        var s4Snap = s4h.CreateSnapshot();
        Assert(s4Snap.Snakes.Length == 4 && s4Snap.Snakes.All(s => s.IsHuman), "Snake 4H mode should spawn 4 human snakes");
        s4h.QueueDirection(3, SnakeDir.Up);
        s4h.QueueDirection(4, SnakeDir.Down);
        for (int i = 0; i < 6; i++) s4h.Tick(40);
        var s4After = s4h.CreateSnapshot();
        Assert(s4After.Snakes[2].Direction == SnakeDir.Up && s4After.Snakes[3].Direction == SnakeDir.Down,
            "Snakes 3 & 4 must respond independently to queued directions");
        Assert(hdSnap.Treasures.Count(t => t.Kind == SnakeTreasureKind.EnergyOrb) >= 30,
            $"80x45 arena should spawn abundant energy orbs (got {hdSnap.Treasures.Count(t => t.Kind == SnakeTreasureKind.EnergyOrb)})");
        var specials = hdSnap.Treasures.Where(t => t.Kind != SnakeTreasureKind.EnergyOrb).ToArray();
        Assert(specials.Length >= 4 && specials.All(t => t.MaxSec >= 45),
            $"Special treasures should pre-spawn generously with >=45s lifetime (count={specials.Length})");

        // Verify SpeedMultiplier default (1.20x), dynamic adjustment, smooth interpolation fields & mixed 3D treasure sizes
        Assert(Math.Abs(new SnakeConfig().NormalizedSpeed - 1.20) < 0.001, "Default Snake speed multiplier must be 1.20x");
        Assert(hdSnap.Treasures.Any(t => t.Scale >= 1.8f) && hdSnap.Treasures.Any(t => t.Scale <= 1.1f),
            "Arena must contain mixed Large (1.9) and Small (1.0) 3D treasures");
        var slowS = new SnakeEngine(new SnakeConfig(60, 40, AiSnakeCount: 0, WrapWalls: false, EnablePortals: false, Seed: 11, SpeedMultiplier: 0.50));
        var fastS = new SnakeEngine(new SnakeConfig(60, 40, AiSnakeCount: 0, WrapWalls: false, EnablePortals: false, Seed: 11, SpeedMultiplier: 1.80));
        for (int i = 0; i < 10; i++) { slowS.Tick(30); fastS.Tick(30); }
        var slowP = slowS.CreateSnapshot().Snakes[0];
        var fastP = fastS.CreateSnapshot().Snakes[0];
        Assert(fastP.Body[0].X > slowP.Body[0].X, $"Higher SpeedMultiplier should advance farther ({fastP.Body[0].X} > {slowP.Body[0].X})");
        Assert(slowP.PrevBody is not null && slowP.PrevBody.Length == slowP.Body.Length && slowP.MoveProgress >= 0 && slowP.MoveProgress <= 1 && slowP.StepMs > fastP.StepMs,
            "Snake snapshot must expose PrevBody, MoveProgress, and StepMs for silky sub-frame interpolation");

        // Verify dynamic black holes (random safe spawn + 3s preview + auto-relocate)
        bool portalMoved = false;
        var dynP = new SnakeEngine(new SnakeConfig(80, 45, AiSnakeCount: 0, WrapWalls: true, EnablePortals: true, Seed: 321, SpeedMultiplier: 0.4));
        dynP.SnakePortalMoved += _ => portalMoved = true;
        var initPortal = dynP.CreateSnapshot().Portals[0];
        Assert(initPortal.UsesLeft == 3 && initPortal.RemainingSec >= 18, "Portals must start with 3 uses and dynamic lifetime");
        for (int i = 0; i < 420 && !portalMoved; i++) dynP.Tick(75);
        Assert(portalMoved, "Dynamic black holes must auto-relocate when their timer expires");

        // Verify 4 new super treasures: TreasureRain, ShockBomb, PlasmaBeam & ExtraLife!
        var funEng = new SnakeEngine(new SnakeConfig(60, 40, AiSnakeCount: 2, WrapWalls: true, EnablePortals: false, Seed: 999, SpeedMultiplier: 2.0));
        int rainCount = 0; bool bombFired = false, beamFired = false;
        funEng.TreasureRainTriggered += ev => rainCount += ev.SpawnedCells.Length;
        funEng.ShockBombTriggered += _ => bombFired = true;
        funEng.PlasmaBeamFired += _ => beamFired = true;
        var pHead = funEng.CreateSnapshot().Snakes[0].Body[0];
        funEng.PlaceTreasure(pHead.X + 1, pHead.Y, SnakeTreasureKind.TreasureRain, 30);
        funEng.PlaceTreasure(pHead.X + 2, pHead.Y, SnakeTreasureKind.ShockBomb, 30);
        funEng.PlaceTreasure(pHead.X + 3, pHead.Y, SnakeTreasureKind.PlasmaBeam, 30);
        funEng.PlaceTreasure(pHead.X + 4, pHead.Y, SnakeTreasureKind.ExtraLife, 30);
        for (int i = 0; i < 20; i++) funEng.Tick(30);
        Assert(rainCount >= 10 && bombFired && beamFired, $"Expected TreasureRain ({rainCount}), ShockBomb ({bombFired}), and PlasmaBeam ({beamFired}) to fire!");

        // Verify 3 lives: 1st & 2nd wall hits respawn with invincibility; 3rd hit triggers game over!
        var lifeArena = new SnakeEngine(new SnakeConfig(32, 24, AiSnakeCount: 0, WrapWalls: false, EnablePortals: false, Seed: 77, SpeedMultiplier: 2.0, HumanLives: 3));
        int lifeLostCount = 0;
        lifeArena.SnakeLifeLost += _ => lifeLostCount++;
        Assert(lifeArena.CreateSnapshot().Snakes[0].Lives == 3, "Human player must start with 3 lives");
        for (int hit = 1; hit <= 3; hit++)
        {
            // Drive straight into right wall (wait out freeze & invincibility before each wall hit)
            for (int tick = 0; tick < 220; tick++)
            {
                var cur = lifeArena.CreateSnapshot();
                if (cur.IsGameOver) break;
                if (lifeLostCount >= hit) break;
                if (cur.Snakes[0].Direction != SnakeDir.Right && cur.Snakes[0].Direction != SnakeDir.Left)
                    lifeArena.QueueDirection(1, SnakeDir.Right);
                lifeArena.Tick(35);
            }
            var afterHit = lifeArena.CreateSnapshot();
            if (hit < 3)
            {
                Assert(!afterHit.IsGameOver && afterHit.Snakes[0].IsAlive && afterHit.Snakes[0].Lives == 3 - hit && afterHit.Snakes[0].InvincibleSec > 0,
                    $"Hit #{hit} should consume 1 life and respawn with invincibility (lives={afterHit.Snakes[0].Lives}, inv={afterHit.Snakes[0].InvincibleSec:F2})");
            }
            else
            {
                Assert(afterHit.IsGameOver && afterHit.Snakes[0].Lives == 0,
                    $"Hit #3 should end game after 3 lives lost (over={afterHit.IsGameOver}, lives={afterHit.Snakes[0].Lives})");
            }
        }

        // Zero-GC AI auto-play simulation across 100x50 mega board
        for (int i = 0; i < 80; i++) mega.Tick(30, autoPlayLocalHuman: true, autoPlayDiff: TetrisAiDifficulty.Hard);
        Assert(mega.CreateSnapshot().ElapsedSec > 2.0, "Mega 100x50 simulation should tick smoothly");

        // Verify BumperRam kinetic knockback physics, stun, recoil & tail-chopping ("把人撞短")!
        var ramArena = new SnakeEngine(new SnakeConfig(49, 28, AiSnakeCount: 0, WrapWalls: false, EnablePortals: false, Seed: 42, IncludeSecondHuman: true));
        Assert(ramArena.PlaceTreasure(10, 14, SnakeTreasureKind.BumperRam), "Place BumperRam right ahead of P1");
        int p2LenBeforeRam = ramArena.CreateSnapshot().Snakes.First(s => s.Id == 2).Body.Length;
        SnakeRamImpactEvent? ramEv = null;
        ramArena.SnakeRammed += ev => ramEv ??= ev;
        for (int i = 0; i < 120 && ramEv is null; i++)
        {
            p2LenBeforeRam = ramArena.CreateSnapshot().Snakes.First(s => s.Id == 2).Body.Length;
            ramArena.Tick(25);
        }
        Assert(ramEv is not null && ramEv.AttackerId == 1 && ramEv.VictimId == 2, "P1 with BumperRam must ram P2 head-on");
        Assert(ramEv!.Power > 15 && ramEv.SegmentsKnockedOff > 0 && ramEv.KnockedCells is not null && ramEv.KnockedCells.Length == ramEv.SegmentsKnockedOff,
            $"Kinetic Ram must knock off tail segments with length-scaled power (power={ramEv.Power}, chopped={ramEv.SegmentsKnockedOff})");

        var afterRam = ramArena.CreateSnapshot();
        var p2After = afterRam.Snakes.First(s => s.Id == 2);
        Assert(p2After.IsAlive && p2After.StunSec > 0 && p2After.Body.Length == p2LenBeforeRam - ramEv.SegmentsKnockedOff,
            $"Victim must stay alive, stunned, and shortened (len {p2LenBeforeRam} -> {p2After.Body.Length}, chopped={ramEv.SegmentsKnockedOff}, stun={p2After.StunSec:F2})");
        Assert(ramEv.KnockedCells!.All(c => afterRam.Treasures.Any(t => t.X == c.X && t.Y == c.Y && t.Kind == SnakeTreasureKind.EnergyOrb)),
            "Knocked-off tail segments must drop as collectible EnergyOrbs");

        // Tick physics reaction forward briefly to confirm stun decays smoothly before any second ram
        double stunRightAfter = p2After.StunSec;
        for (int i = 0; i < 6; i++) ramArena.Tick(25);
        var settled = ramArena.CreateSnapshot().Snakes.First(s => s.Id == 2);
        Assert(settled.StunSec < stunRightAfter, $"Victim stun should decay smoothly during physics slide ({stunRightAfter:F2} -> {settled.StunSec:F2})");

        // SQLite isolation
        string dir = Path.Combine(Path.GetTempPath(), "ails_test_snake_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new SqliteDatabaseStore(dir);
            store.RecordGameScore("Snake", 80, "AiHard", 4200, 18, 2, true, "AI-PINK");
            Assert(store.GetGameStats("Snake", 80).AiWins == 1, "Snake 80x45 AI win recorded");
            Assert(store.GetGameStats("Snake", 100).AiWins == 0, "Snake 100x50 stats isolated");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static void TestGame2048EngineAndAi()
    {
        var e1 = new Game2048Engine(new Game2048Config(4, Seed: 204899, BattleMode: true));
        var e2 = new Game2048Engine(new Game2048Config(4, Seed: 204899, BattleMode: true));
        Assert(e1.CloneCells().SequenceEqual(e2.CloneCells()), "Same seed must produce identical 2048 starting board");

        // Test merge, Undo, MoveAnimated tracks, and battle ice-brick mechanics
        Game2048MoveAnim? lastAnim = null;
        e1.MoveAnimated += a => lastAnim = a;
        var ai = new Game2048AiPlayer(e1, TetrisAiDifficulty.Hard, seed: 11);
        for (int i = 0; i < 80; i++) ai.Tick(35);
        Assert(e1.Moves > 0 && e1.Score > 0, $"Expectimax AI should play and score on 2048 (moves={e1.Moves}, score={e1.Score})");
        Assert(lastAnim is not null && lastAnim.Slides.Length > 0, "MoveAnimated event must emit continuous slide tracks");

        // Verify slide track accuracy on direct 64+64 merge
        var trackSlides = new List<TileSlideTrack>();
        var trackCells = new int[16];
        trackCells[2] = 64; trackCells[3] = 64;
        Assert(Game2048Engine.ApplyMoveInternal(trackCells, 4, MoveDir2048.Left, out _, out _, null, trackSlides), "Slide track merge moves");
        Assert(trackSlides.Count == 2 && trackSlides.All(s => s.ToX == 0 && s.ToY == 0 && s.MergedAway),
            "Both merged 64 tiles must record exact slide tracks converging onto (0,0)");

        int movesBeforeUndo = e1.Moves;
        int undoBefore = e1.UndoLeft;
        if (!e1.IsGameOver)
        {
            Assert(e1.TryUndo() && e1.Moves == movesBeforeUndo - 1 && e1.UndoLeft == undoBefore - 1, "Undo must revert one move and consume charge");
            e1.ReceiveIceAttack(2);
            Assert(e1.PendingIce == 2, "Pending ice bricks should queue cleanly");
            var hint = Game2048AiPlayer.ChooseBestDirection(e1.CloneCells(), e1.Size, TetrisAiDifficulty.Hard, new Random(7));
            Assert(hint.HasValue && Enum.IsDefined(hint.Value), "2048 AI hint must return a valid direction");
        }

        // Verify 5x5 board + Shuffle + deterministic adjacent ice melt via direct internal move helper
        var b5 = new Game2048Engine(new Game2048Config(5, Seed: 55555, BattleMode: true));
        Assert(b5.Size == 5 && b5.CloneCells().Length == 25, "5x5 2048 board initialized");
        var testCells = new int[16];
        testCells[0] = 64; testCells[1] = 64; testCells[4] = -1; // ice brick adjacent to (0,0) merge!
        int gain = 0, maxM = 0;
        var merged = new List<(int X, int Y, int Value)>();
        Assert(Game2048Engine.ApplyMoveInternal(testCells, 4, MoveDir2048.Left, out gain, out maxM, merged), "Merge 64+64 should move");
        Assert(testCells[0] == 128 && maxM == 128 && gain == 128 && merged.Count == 1, "64+64 merges into 128");

        // SQLite isolation
        string dir = Path.Combine(Path.GetTempPath(), "ails_test_2048_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new SqliteDatabaseStore(dir);
            store.RecordGameScore("Game2048", 4, "Solo", 16384, 2048, 320, true, null);
            store.RecordGameScore("Game2048", 5, "AiHard", 8192, 1024, 180, true, "AI-Hard");
            Assert(store.GetGameStats("Game2048", 4).BestSoloScore == 16384, "2048 4x4 solo score recorded");
            Assert(store.GetGameStats("Game2048", 5).AiWins == 1, "2048 5x5 AI win recorded");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static async Task TestGameMultiplayerRegressionsAsync()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "ails_test_regA_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "ails_test_regB_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svcA = new SettingsService(dirA); var sA = svcA.Load();
            sA.DisplayName = "RegHost"; sA.DiscoveryPort = 0; sA.TcpListenPort = 0; sA.UdpTransportPort = 0; sA.MediaUdpPort = 0; sA.MediaTcpPort = 0;
            sA.EnableEncryption = true; sA.EnableDebugLog = false; svcA.Save(sA);

            var svcB = new SettingsService(dirB); var sB = svcB.Load();
            sB.DisplayName = "RegClient"; sB.DiscoveryPort = 0; sB.TcpListenPort = 0; sB.UdpTransportPort = 0; sB.MediaUdpPort = 0; sB.MediaTcpPort = 0;
            sB.EnableEncryption = true; sB.EnableDebugLog = false; svcB.Save(sB);

            using var engA = new LanMessengerEngine(svcA);
            using var engB = new LanMessengerEngine(svcB);
            engA.Start(); engB.Start();

            var mB = engA.AddManualPeer("127.0.0.1", engB.BoundTcpPort, engB.BoundUdpTransportPort);
            var cB = await engA.ConnectPeerAsync(mB.DeviceId);

            // 1. Multi-slot coalescing non-overwrite: interleaved slots 0, 1, 2, 3 to SAME peer must ALL reach final Seq=25!
            var slotMaxSeq = new uint[4];
            var all4Done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            engB.GameStateSyncReceived += (_, p) =>
            {
                if (p.MatchId != "m-multislot" || p.SlotIndex >= 4) return;
                lock (slotMaxSeq)
                {
                    if (p.Seq > slotMaxSeq[p.SlotIndex]) slotMaxSeq[p.SlotIndex] = p.Seq;
                    if (slotMaxSeq[0] == 25 && slotMaxSeq[1] == 25 && slotMaxSeq[2] == 25 && slotMaxSeq[3] == 25)
                        all4Done.TrySetResult(true);
                }
            };
            for (uint seq = 1; seq <= 25; seq++)
            {
                for (byte slot = 0; slot < 4; slot++)
                {
                    engA.SendGameStateSync(cB.DeviceId, new GameStateSyncPayload
                    {
                        MatchId = "m-multislot", Seq = seq, SlotIndex = slot, BoardChanged = false, Width = 10, Height = 20, Score = (int)(slot * 1000 + seq)
                    });
                }
            }
            await all4Done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(slotMaxSeq.All(x => x == 25), $"All 4 slots must reach Seq=25 without overwriting each other (got {string.Join(',', slotMaxSeq)})");

            // 2. Keyframe preservation: BoardChanged=true at Seq=1 followed immediately by Seq=2..20 BoardChanged=false
            //    must NEVER drop the Keyframe, allowing GameRoomCoordinator to reconstruct the board cleanly!
            var rxCoord = new GameRoomCoordinator();
            rxCoord.ResetAsHost("r-kf", "m-kf", engA.Settings.DeviceId, "Host");
            byte[]? reconstructed = null;
            bool sawKeyframe = false;
            var kfDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            engB.GameStateSyncReceived += (_, p) =>
            {
                if (p.MatchId != "m-kf") return;
                if (p.BoardChanged && !string.IsNullOrEmpty(p.CellsBase64)) sawKeyframe = true;
                if (rxCoord.TryApplyStateSync(p, out var cells, out byte[]? _) && cells is not null)
                    reconstructed = cells;
                if (p.Seq == 20) kfDone.TrySetResult(true);
            };
            var kfBoard = new byte[200];
            kfBoard[195] = (byte)TetrominoKind.T;
            engA.SendGameStateSync(cB.DeviceId, new GameStateSyncPayload
            {
                MatchId = "m-kf", Seq = 1, SlotIndex = 1, BoardChanged = true, Width = 10, Height = 20, CellsBase64 = Convert.ToBase64String(kfBoard)
            });
            for (uint seq = 2; seq <= 20; seq++)
            {
                engA.SendGameStateSync(cB.DeviceId, new GameStateSyncPayload
                {
                    MatchId = "m-kf", Seq = seq, SlotIndex = 1, BoardChanged = false, Width = 10, Height = 20, CellsBase64 = null, Score = (int)seq * 10
                });
            }
            await kfDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(sawKeyframe && reconstructed is not null && reconstructed[195] == (byte)TetrominoKind.T,
                "Pending BoardChanged=true keyframe must never be overwritten by trailing delta frames");

            // 3. Strict FIFO ordering for rapid GameEvents (50 consecutive SnakeDir values 0..49)
            var rxEventVals = new List<int>(50);
            var fifoDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            engB.GameEventReceived += (_, ev) =>
            {
                if (ev.MatchId != "m-fifo" || ev.EventType != "SnakeDir") return;
                lock (rxEventVals)
                {
                    rxEventVals.Add(ev.Value);
                    if (rxEventVals.Count == 50) fifoDone.TrySetResult(true);
                }
            };
            for (int v = 0; v < 50; v++)
                engA.SendGameEvent(cB.DeviceId, new GameEventPayload { MatchId = "m-fifo", EventType = "SnakeDir", Value = v });
            await fifoDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int v = 0; v < 50; v++)
                Assert(rxEventVals[v] == v, $"Rapid GameEvents must arrive in strict FIFO order (expected {v}, got {rxEventVals[v]})");

            // 4. GameRoomCoordinator.ResetRanksForRematch resets MatchId, ranks, Seq, cached boards & AttackId dedupe
            rxCoord.SetSlot(1, engB.Settings.DeviceId, "Client", isAi: false, 0, "Ready");
            Assert(rxCoord.TryRecordAttackId("dup-1") && !rxCoord.TryRecordAttackId("dup-1"), "AttackId dedup active");
            Assert(rxCoord.MarkEliminated(1, "KO", out int r1, out int w1) && r1 == 2 && w1 == 0, "KO sets rank #2 and winner #1");
            rxCoord.ResetRanksForRematch("m-rematch-2");
            Assert(rxCoord.MatchId == "m-rematch-2", "Rematch must update Room.MatchId");
            Assert(rxCoord.GetSlotRank(0) == 0 && rxCoord.GetSlotRank(1) == 0 && rxCoord.GetSlotState(1) == "Ready", "Rematch must restore KO slots to Ready with Rank 0");
            Assert(rxCoord.TryRecordAttackId("dup-1"), "Rematch must clear AttackId dedupe set");
            Assert(!rxCoord.TryApplyStateSync(new GameStateSyncPayload { MatchId = "m-rematch-2", Seq = 1, SlotIndex = 1, BoardChanged = false }, out _, out _),
                "After rematch reset, delta without prior keyframe must be rejected until fresh full board arrives");
            Assert(rxCoord.TryApplyStateSync(new GameStateSyncPayload { MatchId = "m-rematch-2", Seq = 1, SlotIndex = 1, BoardChanged = true, CellsBase64 = Convert.ToBase64String(kfBoard) }, out var remCells, out _) && remCells![195] == (byte)TetrominoKind.T,
                "After rematch reset, fresh Seq=1 full keyframe must be accepted");

            // 5. SnakeEngine.EliminateSnake clears disconnected player's snake & concludes 2H match
            var snake = new SnakeEngine(new SnakeConfig(48, 28, AiSnakeCount: 0, Seed: 7777, HumanCount: 2, HumanLives: 3));
            bool snakeEnded = false;
            snake.GameEnded += () => snakeEnded = true;
            Assert(snake.CreateSnapshot().AliveCount == 2, "2 human snakes start alive");
            snake.EliminateSnake(2, "Left");
            var snakeAfter = snake.CreateSnapshot();
            Assert(snakeEnded && snakeAfter.IsGameOver && snakeAfter.WinnerSnakeId == 1,
                $"Eliminating disconnected snake 2 must end 2H match with WinnerSnakeId=1 (ended={snakeEnded}, winner={snakeAfter.WinnerSnakeId})");
            Assert(!snakeAfter.Snakes.First(s => s.Id == 2).IsAlive, "Eliminated snake must be dead");

            // 6. TetrisEngine IsGridEmpty() + GameMultiplayerPolicy invariants
            var tet = new TetrisEngine(new TetrisConfig(Width: 10, Height: 20, Seed: 12345, EnableSkillsAndZone: true));
            Assert(tet.IsGridEmpty(), "Fresh Tetris grid must be empty");
            tet.HardDrop();
            Assert(!tet.IsGridEmpty(), "Grid must not be empty after HardDrop");
            tet.Reset(12345);
            Assert(tet.IsGridEmpty(), "Grid must be empty again after Reset");

            Assert(GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.Tetris)
                && GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.Puyo)
                && GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.Columns)
                && GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.Snake), "4 games support multi-peer rooms");
            Assert(!GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.Gomoku)
                && !GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.Game2048), "Gomoku & 2048 must be strictly 1v1");
            Assert(GameMultiplayerPolicy.ResolveGomokuExtraHostIsBlack(true, forRecipient: false)
                && !GameMultiplayerPolicy.ResolveGomokuExtraHostIsBlack(true, forRecipient: true)
                && !GameMultiplayerPolicy.NextRematchLocalIsBlack(true), "Gomoku color assignment & rematch swap must alternate cleanly");
            Assert(GameMultiplayerPolicy.Evaluate2048RemoteFlags(true, false) == MatchEndAction.LocalLose
                && GameMultiplayerPolicy.Evaluate2048RemoteFlags(false, true) == MatchEndAction.LocalWin, "2048 remote win/loss flags");
        }
        finally
        {
            SqliteDatabaseStoreCleanup(dirA);
            SqliteDatabaseStoreCleanup(dirB);
        }
    }

    private static async Task TestAllSixGamesMultiplayerEndToEndAsync()
    {
        var dirs = Enumerable.Range(0, 3).Select(i => Path.Combine(Path.GetTempPath(), $"ails_e2e_{i}_{Guid.NewGuid():N}")).ToArray();
        var engines = new List<LanMessengerEngine>();
        var sessions = new List<GameMatchSession>();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var svc = new SettingsService(dirs[i]);
                var st = svc.Load();
                st.DisplayName = i == 0 ? "HostA" : (i == 1 ? "ClientB" : "ClientC");
                st.DiscoveryPort = 0; st.TcpListenPort = 0; st.UdpTransportPort = 0; st.MediaUdpPort = 0; st.MediaTcpPort = 0;
                st.EnableEncryption = true; st.EnableDebugLog = false;
                svc.Save(st);
                var eng = new LanMessengerEngine(svc);
                eng.Start();
                engines.Add(eng);
                sessions.Add(new GameMatchSession(eng));
            }

            var (engA, engB, engC) = (engines[0], engines[1], engines[2]);
            var (sesA, sesB, sesC) = (sessions[0], sessions[1], sessions[2]);
            var cB = await engA.ConnectPeerAsync(engA.AddManualPeer("127.0.0.1", engB.BoundTcpPort, engB.BoundUdpTransportPort).DeviceId);
            var cC = await engA.ConnectPeerAsync(engA.AddManualPeer("127.0.0.1", engC.BoundTcpPort, engC.BoundUdpTransportPort).DeviceId);
            var peers = new List<(string, string)> { (cB.DeviceId, "ClientB"), (cC.DeviceId, "ClientC") };

            static async Task WaitUntilAsync(Func<bool> cond, string failMsg, int timeoutMs = 4000)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!cond())
                {
                    if (sw.ElapsedMilliseconds > timeoutMs) throw new Exception("Timeout: " + failMsg);
                    await Task.Delay(15);
                }
            }

            // === 1. TETRIS 4P (3H + 1AI): Skill route, Shift relay, Attack broadcast to all, KO->WIN ends ALL spectators, Room Rematch ===
            await sesA.CreateMatchAsHostAsync(GameKind.Tetris, peers, GameGarbageMode.Colored, GameAttackTargetMode.All, addAiIfSpace: true);
            await WaitUntilAsync(() => sesA.Room.ReadyParticipantCount() == 4, "Tetris 4P room should have 4 ready (3H+1AI)");
            await sesA.StartRoomMatchAsHostAsync();
            await WaitUntilAsync(() => sesB.MatchId == sesA.MatchId && sesC.MatchId == sesA.MatchId, "All clients started Tetris match");

            // Client B fires Skill -> Host routes to Host A & Client C!
            sesB.SendLocalEvent("Skill", (int)GameSkillKind.SpeedSpike);
            await WaitUntilAsync(() => sesA.ReceivedEvents.Any(e => e.EventType == "Skill" && e.SlotIndex == 0)
                && sesC.ReceivedEvents.Any(e => e.EventType == "Skill" && e.SlotIndex == 2),
                "Host must route Client B's Skill to both Host A and Client C");

            // Client B fires Shift -> Host relays to Client C!
            sesB.SendLocalEvent("Shift", 0, "{\"Moves\":[]}");
            await WaitUntilAsync(() => sesC.ReceivedEvents.Any(e => e.EventType == "Shift" && e.SlotIndex == 1),
                "Host must relay Client B's Shift event to Client C");

            // Client B fires Attack -> Client C must see attacks targeting Host (Slot 0) AND Client C (Slot 2)!
            sesB.SendLocalAttack(4, "e2e-tet-atk");
            await WaitUntilAsync(() => sesC.ReceivedAttacks.Any(a => a.TargetSlot == 0 && a.FromSlot == 1)
                && sesC.ReceivedAttacks.Any(a => a.TargetSlot == 2 && a.FromSlot == 1),
                "All clients must receive attack beams even when target is Host");

            // Client C KO (#4) -> spectating (not ended yet); then B KO (#3) and AI KO (#2) -> A wins -> C MUST ALSO END!
            sesC.ReportLocalEliminated();
            await WaitUntilAsync(() => sesC.IsSpectatingKo && sesC.LocalRank == 4 && !sesC.IsEnded,
                "Early KO client C must enter spectating state with rank #4");
            sesB.ReportLocalEliminated();
            await WaitUntilAsync(() => sesB.IsSpectatingKo && sesB.LocalRank == 3, "Client B must get rank #3");
            // Host eliminates AI slot 3 -> match ends with Host A winner (#1)
            sesA.Room.MarkEliminated(3, "KO", out _, out _);
            // Trigger final WIN broadcast via Host elimination helper by creating fresh 3H elimination:
            // Actually let's test full Rematch + clean 3H elimination where Host drives every KO!
            await sesA.RematchAsHostAsync();
            await WaitUntilAsync(() => sesB.MatchId == sesA.MatchId && sesC.MatchId == sesA.MatchId && !sesB.IsEnded && !sesC.IsEnded,
                "Multi-peer Room Rematch must transition all clients cleanly to new MatchId");
            // Send fresh Seq=1 full boards after rematch
            var remBoard = new byte[200]; remBoard[190] = (byte)TetrominoKind.O;
            sesB.SendLocalBoard(remBoard, 10, 20, forceFull: false, score: 500);
            await WaitUntilAsync(() => sesC.ReconstructedBoards.TryGetValue(1, out var rb) && rb[190] == (byte)TetrominoKind.O,
                "Post-rematch fresh Seq=1 keyframe from B must relay and reconstruct on C");

            // === 2. PUYO 3P (Classic GarbageMode + PuyoPop relay + KO->WIN ending KO'd spectator) ===
            await sesA.CreateMatchAsHostAsync(GameKind.Puyo, peers, GameGarbageMode.Classic, GameAttackTargetMode.All, addAiIfSpace: false);
            await WaitUntilAsync(() => sesA.Room.ReadyParticipantCount() == 3, "Puyo 3P ready");
            await sesA.StartRoomMatchAsHostAsync();
            await WaitUntilAsync(() => sesB.MatchId == sesA.MatchId && sesC.MatchId == sesA.MatchId, "Puyo 3P started");
            Assert(sesA.ActiveGarbageMode == GameGarbageMode.Classic && sesB.ActiveGarbageMode == GameGarbageMode.Classic && sesC.ActiveGarbageMode == GameGarbageMode.Classic,
                "Puyo PvP must preserve Classic GarbageMode on Host and all Clients");
            sesB.SendLocalEvent("PuyoPop", 3);
            await WaitUntilAsync(() => sesC.ReceivedEvents.Any(e => e.EventType == "PuyoPop" && e.SlotIndex == 1 && e.Value == 3),
                "Host must relay PuyoPop with SlotIndex to Client C");
            sesC.ReportLocalEliminated();
            await WaitUntilAsync(() => sesC.IsSpectatingKo && sesC.LocalRank == 3 && !sesC.IsEnded, "Puyo C spectates at #3");
            sesB.ReportLocalEliminated();
            await WaitUntilAsync(() => sesA.IsEnded && sesA.LocalWon == true && sesB.IsEnded && sesB.LocalWon == false && sesC.IsEnded && sesC.LocalWon == false,
                "When final opponent B is KO'd, Host A wins AND already-KO'd spectator C MUST transition to IsEnded=true");

            // === 3. COLUMNS 3P (Classic GarbageMode + ColumnsClear relay) ===
            await sesA.CreateMatchAsHostAsync(GameKind.Columns, peers, GameGarbageMode.Classic, GameAttackTargetMode.TopScore, addAiIfSpace: false);
            await WaitUntilAsync(() => sesA.Room.ReadyParticipantCount() == 3, "Columns 3P ready");
            await sesA.StartRoomMatchAsHostAsync();
            await WaitUntilAsync(() => sesB.MatchId == sesA.MatchId && sesC.MatchId == sesA.MatchId, "Columns 3P started");
            Assert(sesB.ActiveGarbageMode == GameGarbageMode.Classic, "Columns PvP must preserve Classic GarbageMode");
            sesB.SendLocalEvent("ColumnsClear", 2);
            await WaitUntilAsync(() => sesC.ReceivedEvents.Any(e => e.EventType == "ColumnsClear" && e.SlotIndex == 1 && e.Value == 2),
                "Host must relay ColumnsClear to Client C");

            // === 4. SNAKE 3P (SnakeSpeed broadcast to ALL clients + Leave elimination) ===
            await sesA.CreateMatchAsHostAsync(GameKind.Snake, peers, GameGarbageMode.Colored, GameAttackTargetMode.All, addAiIfSpace: false);
            await WaitUntilAsync(() => sesA.Room.ReadyParticipantCount() == 3, "Snake 3P ready");
            await sesA.StartRoomMatchAsHostAsync();
            await WaitUntilAsync(() => sesB.MatchId == sesA.MatchId && sesC.MatchId == sesA.MatchId, "Snake 3P started");
            sesA.SendLocalEvent("SnakeSpeed", 180);
            await WaitUntilAsync(() => sesB.ReceivedEvents.Any(e => e.EventType == "SnakeSpeed" && e.Value == 180)
                && sesC.ReceivedEvents.Any(e => e.EventType == "SnakeSpeed" && e.Value == 180),
                "Host SnakeSpeed update must reach ALL clients (both B and C)");
            engB.SendGameLeave(engA.Settings.DeviceId, new GameLeavePayload { MatchId = sesA.MatchId, RoomId = sesA.RoomId, SlotIndex = 1, Reason = "Left" });
            await WaitUntilAsync(() => sesA.Room.GetSlotState(1) == "Left", "Snake client leave must mark slot Left on Host");

            // === 5. 2048 1v1 (Strict 1v1 guard even when 2 peers passed + Reached2048 ends opponent!) ===
            await sesA.CreateMatchAsHostAsync(GameKind.Game2048, peers);
            Assert(!sesA.IsMultiPeerRoom, "2048 must enforce strict 1v1 even if multiple peers were selected");
            await sesA.StartRoomMatchAsHostAsync();
            await WaitUntilAsync(() => sesB.MatchId == sesA.MatchId && !sesB.IsMultiPeerRoom, "2048 1v1 started on B");
            sesA.Report2048Reached();
            await WaitUntilAsync(() => sesB.IsEnded && sesB.LocalWon == false,
                "When Host reaches 2048, opponent B must immediately end match as loser");

            // === 6. GOMOKU 1v1 (Strict 1v1 guard + GomokuMove + Opponent Leave wins!) ===
            await sesA.CreateMatchAsHostAsync(GameKind.Gomoku, peers);
            Assert(!sesA.IsMultiPeerRoom, "Gomoku must enforce strict 1v1 even if multiple peers were selected");
            await sesA.StartRoomMatchAsHostAsync();
            await WaitUntilAsync(() => sesB.MatchId == sesA.MatchId && !sesB.IsMultiPeerRoom, "Gomoku 1v1 started on B");
            sesA.SendLocalEvent("GomokuMove", 0, "{\"X\":7,\"Y\":7,\"Stone\":1}");
            await WaitUntilAsync(() => sesB.ReceivedEvents.Any(e => e.EventType == "GomokuMove"), "GomokuMove delivered to B");
            engB.SendGameLeave(engA.Settings.DeviceId, new GameLeavePayload { MatchId = sesA.MatchId, Reason = "Left" });
            await WaitUntilAsync(() => sesA.IsEnded && sesA.LocalWon == true, "Gomoku opponent leave must end match with local win");
        }
        finally
        {
            foreach (var s in sessions) s.Dispose();
            foreach (var e in engines) e.Dispose();
            foreach (var d in dirs) SqliteDatabaseStoreCleanup(d);
        }
    }

    private static void TestSnakeFreeAngle360Mechanics()
    {
        // 1. Diagonal continuous movement, single-pass BodyFloatXY/PrevBodyFloatXY & ComputeFloatInterpT
        var eng = new SnakeEngine(new SnakeConfig(
            Width: 60, Height: 36, AiSnakeCount: 0, WrapWalls: false, EnablePortals: false,
            StartLevel: 1, Seed: 7771, HumanLives: 3, SpeedMultiplier: 1.5,
            MovementMode: SnakeMovementMode.FreeAngle360));
        eng.SetTargetHeading(1, Math.PI / 4.0);
        for (int i = 0; i < 15; i++) eng.Tick(16.0);
        var snap1 = eng.CreateSnapshot();
        var p1 = snap1.Snakes.First(s => s.Id == 1);
        Assert(p1.IsFreeAngle && p1.BodyFloatXY is not null && p1.BodyFloatXY.Length == p1.Body.Length * 2,
            "360° snapshot must provide matching BodyFloatXY");
        Assert(p1.PrevBodyFloatXY is not null && p1.FloatInterpWindowMs > 1.0,
            "360° snapshot must populate PrevBodyFloatXY and FloatInterpWindowMs for sub-frame interpolation");
        long midTs = snap1.SnapshotTimestamp + (long)(System.Diagnostics.Stopwatch.Frequency * 0.008);
        double interpT = SnakeEngine.ComputeFloatInterpT(p1, snap1.SnapshotTimestamp, midTs);
        Assert(interpT is > 0.2 and < 0.9, $"ComputeFloatInterpT should interpolate smoothly, got {interpT:0.00}");

        // 2. Rudder steering turns continuously then holds when released
        double headingBefore = p1.HeadingRad;
        eng.SetRudderSteer(1, +1);
        for (int i = 0; i < 10; i++) eng.Tick(16.0);
        double headingAfterTurn = eng.CreateSnapshot().Snakes.First(s => s.Id == 1).HeadingRad;
        Assert(Math.Abs(headingAfterTurn - headingBefore) > 0.5, "Rudder steer +1 must rotate snake heading");
        eng.SetRudderSteer(1, 0);
        for (int i = 0; i < 5; i++) eng.Tick(16.0);
        double headingAfterStop = eng.CreateSnapshot().Snakes.First(s => s.Id == 1).HeadingRad;
        Assert(Math.Abs(headingAfterStop - headingAfterTurn) < 0.01, "Releasing rudder steer (0) must hold heading steady");

        // 3. Respawn safety: crashing into wall loses 1 life and MUST NOT enter an instant-death loop!
        int lifeLostCount = 0;
        eng.SnakeLifeLost += _ => lifeLostCount++;
        eng.SetTargetHeading(1, 0.0); // Straight East into right wall
        for (int i = 0; i < 400 && lifeLostCount == 0; i++) eng.Tick(16.0);
        Assert(lifeLostCount == 1, $"Expected 1 wall life loss, got {lifeLostCount}");
        var afterHit = eng.CreateSnapshot().Snakes.First(s => s.Id == 1);
        Assert(afterHit.IsAlive && afterHit.Lives == 2 && afterHit.BodyFloatXY is not null && afterHit.BodyFloatXY[0] < 54f,
            "Respawn must reset 360° HeadX/BodyFloatXY away from the wall");

        // Advance past 0.5s RespawnFreezeSec and keep ticking -> must NOT teleport back to right wall or lose more lives!
        for (int i = 0; i < 60; i++) eng.Tick(16.0);
        var afterFreeze = eng.CreateSnapshot().Snakes.First(s => s.Id == 1);
        Assert(afterFreeze.IsAlive && afterFreeze.Lives == 2 && lifeLostCount == 1,
            $"After respawn freeze ends, snake must stay alive with 2 lives (got lives={afterFreeze.Lives}, lost={lifeLostCount})");

        // 4. Invincible wall bounce: while InvincibleSec > 0, driving into top wall must bounce inward, not die
        var invEng = new SnakeEngine(new SnakeConfig(
            Width: 28, Height: 18, AiSnakeCount: 0, WrapWalls: false, EnablePortals: false,
            StartLevel: 3, Seed: 7772, HumanLives: 3, SpeedMultiplier: 2.5,
            MovementMode: SnakeMovementMode.FreeAngle360));
        int invLost = 0;
        invEng.SnakeLifeLost += _ => invLost++;
        invEng.SetTargetHeading(1, 0.0);
        for (int i = 0; i < 300 && invLost == 0; i++) invEng.Tick(16.0);
        Assert(invLost == 1, "Initial wall hit grants 2.5s invincibility");
        // Burn 0.52s respawn freeze, then immediately drive hard into top wall while InvincibleSec > 0
        for (int i = 0; i < 35; i++) invEng.Tick(16.0);
        invEng.SetTargetHeading(1, -Math.PI / 2.0);
        for (int i = 0; i < 70; i++) invEng.Tick(16.0);
        var invSnake = invEng.CreateSnapshot().Snakes.First(s => s.Id == 1);
        Assert(invSnake.IsAlive && invSnake.Lives == 2 && invLost == 1,
            "Invincible 360° snake must bounce off walls safely instead of dying");

        // 5. TailScissors tail-chop must permanently reduce TargetLength (must NOT regrow next frame!)
        var cutEng = new SnakeEngine(new SnakeConfig(
            Width: 64, Height: 36, AiSnakeCount: 0, WrapWalls: true, EnablePortals: false,
            StartLevel: 1, Seed: 7773, HumanLives: 3, SpeedMultiplier: 1.2,
            MovementMode: SnakeMovementMode.FreeAngle360));
        cutEng.SetTargetHeading(1, 0.0);
        // Feed 4 PrismGems (+12 length -> 18) directly ahead of head
        for (int g = 0; g < 4; g++)
        {
            var cur = cutEng.CreateSnapshot().Snakes.First(s => s.Id == 1);
            int tx = Math.Clamp((int)Math.Round(cur.BodyFloatXY![0] + 1.2), 1, 62);
            int ty = Math.Clamp((int)Math.Round(cur.BodyFloatXY[1]), 1, 34);
            cutEng.PlaceTreasure(tx, ty, SnakeTreasureKind.PrismGem);
            for (int t = 0; t < 18; t++) cutEng.Tick(16.0);
        }
        int lenBeforeCut = cutEng.CreateSnapshot().Snakes.First(s => s.Id == 1).Body.Length;
        Assert(lenBeforeCut >= 14, $"Expected grown snake >= 14, got {lenBeforeCut}");
        bool tailCutFired = false;
        cutEng.TailCut += _ => tailCutFired = true;
        var preCut = cutEng.CreateSnapshot().Snakes.First(s => s.Id == 1);
        cutEng.PlaceTreasure(Math.Clamp((int)Math.Round(preCut.BodyFloatXY![0] + 1.0), 1, 62),
            Math.Clamp((int)Math.Round(preCut.BodyFloatXY[1]), 1, 34), SnakeTreasureKind.TailScissors);
        for (int t = 0; t < 25 && !tailCutFired; t++) cutEng.Tick(16.0);
        Assert(tailCutFired, "TailScissors must trigger TailCut in 360° mode");
        int lenRightAfterCut = cutEng.CreateSnapshot().Snakes.First(s => s.Id == 1).Body.Length;
        Assert(lenRightAfterCut < lenBeforeCut, $"TailScissors must shorten snake ({lenBeforeCut} -> {lenRightAfterCut})");
        // Tick 25 more frames and verify length never regrows back!
        for (int t = 0; t < 25; t++) cutEng.Tick(16.0);
        int lenLater = cutEng.CreateSnapshot().Snakes.First(s => s.Id == 1).Body.Length;
        Assert(lenLater <= lenRightAfterCut + 2 && lenLater < lenBeforeCut,
            $"Chopped tail must stay permanently shortened (before={lenBeforeCut}, after={lenRightAfterCut}, later={lenLater})");

        // 6. Knockback physical shift + ShockBomb tail-chop persists after stun ends
        var kbEng = new SnakeEngine(new SnakeConfig(
            Width: 30, Height: 20, AiSnakeCount: 0, WrapWalls: false, EnablePortals: false,
            StartLevel: 1, Seed: 7774, HumanLives: 3, HumanCount: 2, SpeedMultiplier: 1.0,
            MovementMode: SnakeMovementMode.FreeAngle360));
        // Move both toward center so P2 is within ShockBomb radius (14)
        kbEng.SetTargetHeading(1, 0.0);
        kbEng.SetTargetHeading(2, Math.PI);
        for (int i = 0; i < 35; i++) kbEng.Tick(16.0);
        var beforeBombSnap = kbEng.CreateSnapshot();
        var p1B = beforeBombSnap.Snakes.First(s => s.Id == 1);
        var p2B = beforeBombSnap.Snakes.First(s => s.Id == 2);
        int p2LenBefore = p2B.Body.Length;
        float p2XBefore = p2B.BodyFloatXY![0];
        bool bombFired = false;
        int p2OrbGrowthAfterBomb = 0;
        kbEng.ShockBombTriggered += ev => { if (ev.HitCount > 0) bombFired = true; };
        kbEng.TreasureEaten += ev =>
        {
            if (bombFired && ev.SnakeId == 2)
                p2OrbGrowthAfterBomb += ev.Kind == SnakeTreasureKind.PrismGem ? 3 : ev.Kind == SnakeTreasureKind.GoldenStar ? 2 : 1;
        };
        kbEng.PlaceTreasure(Math.Clamp((int)Math.Round(p1B.BodyFloatXY![0] + 1.0), 1, 28),
            Math.Clamp((int)Math.Round(p1B.BodyFloatXY[1]), 1, 18), SnakeTreasureKind.ShockBomb);
        for (int i = 0; i < 20 && !bombFired; i++) kbEng.Tick(16.0);
        Assert(bombFired, "ShockBomb must hit nearby P2 in 360° mode");
        var p2RightAfterBomb = kbEng.CreateSnapshot().Snakes.First(s => s.Id == 2);
        int p2LenAfterBomb = p2RightAfterBomb.Body.Length;
        Assert(p2LenAfterBomb < p2LenBefore,
            $"ShockBomb must immediately shorten P2 (before={p2LenBefore}, afterBomb={p2LenAfterBomb})");
        // Tick through physical knockback & stun (0.7s) while steering North so P2 doesn't eat its own East-dropped tail orbs
        kbEng.SetTargetHeading(2, -Math.PI / 2.0);
        for (int i = 0; i < 45; i++) kbEng.Tick(16.0);
        var p2After = kbEng.CreateSnapshot().Snakes.First(s => s.Id == 2);
        Assert(p2After.IsAlive && p2After.Body.Length <= p2LenAfterBomb + p2OrbGrowthAfterBomb * 2,
            $"ShockBomb tail-chop on P2 must persist without phantom regrowth (afterBomb={p2LenAfterBomb}, orbEats={p2OrbGrowthAfterBomb}, final={p2After.Body.Length})");
        Assert(p2After.BodyFloatXY![0] > p2XBefore + 1.0f,
            $"Knockback physical shift must persist in 360° HeadX/PathHistory (beforeX={p2XBefore:0.0}, afterX={p2After.BodyFloatXY[0]:0.0})");

        // 7. 360° AI anti-orbit & obstacle avoidance stress test (turning-circle trap + 5-snake crowded arena)
        var obsEng = new SnakeEngine(new SnakeConfig(
            Width: 60, Height: 36, AiSnakeCount: 4, WrapWalls: false, EnablePortals: false,
            StartLevel: 1, Seed: 7775, HumanLives: 3, SpeedMultiplier: 2.0,
            MovementMode: SnakeMovementMode.FreeAngle360), TetrisAiDifficulty.Hard);
        obsEng.AddRandomObstacles(20);
        double suggested = obsEng.GetSuggestedHeadingRad(1);
        Assert(!double.IsNaN(suggested) && !double.IsInfinity(suggested), "GetSuggestedHeadingRad must return valid finite angle");

        // Place an orb dead-center inside P1's turning circle (classic orbit trap!) and run 600 ticks (~9.6s) of full 5-snake AI!
        var initAiSnap = obsEng.CreateSnapshot();
        var p1Init = initAiSnap.Snakes.First(s => s.Id == 1);
        obsEng.PlaceTreasure(Math.Clamp((int)Math.Round(p1Init.BodyFloatXY![0]), 2, 57),
            Math.Clamp((int)Math.Round(p1Init.BodyFloatXY[1] + 2.5), 2, 33), SnakeTreasureKind.EnergyOrb);

        int totalAiEats = 0;
        obsEng.TreasureEaten += _ => totalAiEats++;
        var prevHeadings = new Dictionary<int, double>();
        var netTurnWindow = new Dictionary<int, double>();
        double maxSustainedOrbitRad = 0;

        for (int tick = 0; tick < 600; tick++)
        {
            obsEng.Tick(16.0, autoPlayLocalHuman: true, autoPlayDiff: TetrisAiDifficulty.Hard);
            var sSnap = obsEng.CreateSnapshot();
            foreach (var sn in sSnap.Snakes)
            {
                if (!sn.IsAlive) { prevHeadings.Remove(sn.Id); netTurnWindow.Remove(sn.Id); continue; }
                if (prevHeadings.TryGetValue(sn.Id, out double ph))
                {
                    double dAng = sn.HeadingRad - ph;
                    while (dAng > Math.PI) dAng -= Math.PI * 2;
                    while (dAng < -Math.PI) dAng += Math.PI * 2;
                    double acc = netTurnWindow.GetValueOrDefault(sn.Id, 0.0) * Math.Exp(-0.85 * 0.016) + dAng;
                    netTurnWindow[sn.Id] = acc;
                    if (Math.Abs(acc) > maxSustainedOrbitRad) maxSustainedOrbitRad = Math.Abs(acc);
                }
                prevHeadings[sn.Id] = sn.HeadingRad;
            }
        }
        Assert(totalAiEats >= 10, $"360° AI snakes should actively hunt and eat treasures (got {totalAiEats})");
        Assert(maxSustainedOrbitRad < Math.PI * 2.1,
            $"360° AI must never spin continuously in circles (peak decayed cumulative turn={maxSustainedOrbitRad:0.00} rad)");
    }

    private static async Task TestReversiEngineAiAndLanAsync()
    {
        // 1. Rules, initial state, flips, Undo, and state hash determinism
        var eng = new ReversiEngine(new ReversiConfig(8));
        Assert(eng.BlackCount == 2 && eng.WhiteCount == 2 && eng.CurrentTurn == ReversiDisc.Black, "Reversi 8x8 starts 2-2 Black turn");
        int initHash = eng.ComputeStateHash();
        var valid0 = eng.GetValidMoves(ReversiDisc.Black);
        Assert(valid0.Length == 4, $"Opening must have 4 valid Black moves, got {valid0.Length}");

        ReversiMoveRecord? lastRec = null;
        eng.MovePlaced += r => lastRec = r;
        Assert(eng.TryPlace(valid0[0].X, valid0[0].Y, ReversiDisc.Black), "Legal opening move succeeds");
        Assert(lastRec is not null && lastRec.Flipped.Length == 1 && eng.BlackCount == 4 && eng.WhiteCount == 1 && eng.CurrentTurn == ReversiDisc.White,
            "Opening flip updates counts and switches turn");
        Assert(!eng.TryPlace(0, 0, ReversiDisc.White), "Illegal corner move with 0 flips rejected");
        Assert(eng.TryUndo(1) && eng.ComputeStateHash() == initHash && eng.BlackCount == 2 && eng.WhiteCount == 2,
            "Undo restores exact board & hash");

        // 2. Auto-PASS detection & Corner choice by Bitboard AI
        var passEng = new ReversiEngine(new ReversiConfig(8));
        var custom = new byte[64];
        // Row 0: [Empty, White, Black, Empty...]; Row 1: [Empty, Black, Black...] -> Black plays (0,0) flips (1,0), White has 0 discs left -> Game Over Black wins!
        custom[1] = (byte)ReversiDisc.White;
        custom[2] = (byte)ReversiDisc.Black;
        passEng.LoadAuthoritativeState(custom, ReversiDisc.Black, 10, null);
        var ai = new ReversiAiPlayer();
        var cornerPick = ai.ChooseMove(passEng, ReversiDisc.Black, TetrisAiDifficulty.Master);
        Assert(cornerPick is not null && cornerPick.X == 0 && cornerPick.Y == 0, "Master AI must take winning corner (0,0)");
        Assert(passEng.TryPlace(0, 0) && passEng.IsGameOver && passEng.Winner == ReversiDisc.Black, "Wiping opponent ends game immediately");

        // Auto-pass check: Black plays (0,0) flipping (1,0); meanwhile col 7 has (7,0)=Black, (7,1)=White, (7,2)=Empty -> White has ZERO moves while Black can play (7,2)!
        var passEng2 = new ReversiEngine(new ReversiConfig(8));
        var custom2 = new byte[64];
        custom2[1] = (byte)ReversiDisc.White;
        custom2[2] = (byte)ReversiDisc.Black;
        custom2[7] = (byte)ReversiDisc.Black;   // (7, 0)
        custom2[15] = (byte)ReversiDisc.White;  // (7, 1)
        passEng2.LoadAuthoritativeState(custom2, ReversiDisc.Black, 12, null);
        bool passFired = false;
        passEng2.TurnPassed += d => { if (d == ReversiDisc.White) passFired = true; };
        Assert(passEng2.TryPlace(0, 0, ReversiDisc.Black), "Black plays (0,0)");
        Assert(passFired && passEng2.CurrentTurn == ReversiDisc.Black && !passEng2.IsGameOver,
            "When White has no legal moves but Black does, White must auto-PASS back to Black");

        // 3. All 4 AI tiers play legal moves on 6x6, 8x8, 10x10, and 12x12!
        foreach (int sz in new[] { 6, 8, 10, 12 })
        {
            var e = new ReversiEngine(new ReversiConfig(sz));
            foreach (var diff in new[] { TetrisAiDifficulty.Easy, TetrisAiDifficulty.Medium, TetrisAiDifficulty.Hard, TetrisAiDifficulty.Master })
            {
                var mv = ai.ChooseMove(e, e.CurrentTurn, diff);
                Assert(mv is not null && e.TryPlace(mv.X, mv.Y), $"Reversi AI ({diff}) must play legal move on {sz}x{sz}");
            }
        }

        // 3b. Exact endgame solver verification on 8x8 (10 empty <= Master 14-empty threshold)
        //     and 12x12 (6 empty <= Hard/Master generic TT endgame solver threshold):
        //     Contested corner (0,0) flips a full row for Black or full col for White!
        var end8 = new ReversiEngine(new ReversiConfig(8));
        var b8 = new byte[64];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                b8[y * 8 + x] = (byte)(y < 4 ? ReversiDisc.White : ReversiDisc.Black);
        b8[0] = 0; // (0,0) contested corner
        b8[7] = (byte)ReversiDisc.Black; // row 0: [., W*6, B]
        for (int y = 1; y <= 6; y++) b8[y * 8 + 0] = (byte)ReversiDisc.Black;
        b8[7 * 8 + 0] = (byte)ReversiDisc.White; // col 0: [., B*6, W]
        b8[1 * 8 + 7] = 0; // decoy (7,1)
        b8[1 * 8 + 5] = (byte)ReversiDisc.Black; // makes (7,1) flip (6,1)
        int[] extra8 = [3 * 8 + 3, 3 * 8 + 4, 4 * 8 + 3, 4 * 8 + 4, 2 * 8 + 2, 2 * 8 + 5, 5 * 8 + 2, 5 * 8 + 5];
        foreach (int idx in extra8) b8[idx] = 0; // total 10 empty cells
        end8.LoadAuthoritativeState(b8, ReversiDisc.Black, 50, null);
        var solve8 = ai.ChooseMove(end8, ReversiDisc.Black, TetrisAiDifficulty.Master);
        Assert(solve8 is not null && solve8.X == 0 && solve8.Y == 0,
            $"Reversi 8x8 Master 10-empty exact solver must claim decisive corner (0,0), got ({solve8?.X},{solve8?.Y})");

        var end12 = new ReversiEngine(new ReversiConfig(12));
        var b12 = new byte[144];
        for (int y = 0; y < 12; y++)
            for (int x = 0; x < 12; x++)
                b12[y * 12 + x] = (byte)(y < 6 ? ReversiDisc.White : ReversiDisc.Black);
        b12[0] = 0; // (0,0) contested corner
        b12[11] = (byte)ReversiDisc.Black; // row 0: [., W*10, B]
        for (int y = 1; y <= 10; y++) b12[y * 12 + 0] = (byte)ReversiDisc.Black;
        b12[11 * 12 + 0] = (byte)ReversiDisc.White; // col 0: [., B*10, W]
        b12[1 * 12 + 11] = 0; // decoy (11,1)
        b12[1 * 12 + 9] = (byte)ReversiDisc.Black; // makes (11,1) flip (10,1)
        b12[5 * 12 + 5] = 0; b12[5 * 12 + 6] = 0; b12[6 * 12 + 5] = 0; b12[6 * 12 + 6] = 0; // total 6 empty cells
        end12.LoadAuthoritativeState(b12, ReversiDisc.Black, 134, null);
        foreach (var tier in new[] { TetrisAiDifficulty.Hard, TetrisAiDifficulty.Master })
        {
            var solve12 = ai.ChooseMove(end12, ReversiDisc.Black, tier);
            Assert(solve12 is not null && solve12.X == 0 && solve12.Y == 0,
                $"Reversi 12x12 {tier} generic TT endgame solver must claim decisive corner (0,0), got ({solve12?.X},{solve12?.Y})");
        }

        // 4. Real 2-node encrypted 1v1 LAN Reversi sync + strict 1v1 guard + opponent leave win
        string dirA = Path.Combine(Path.GetTempPath(), $"ails_revA_{Guid.NewGuid():N}");
        string dirB = Path.Combine(Path.GetTempPath(), $"ails_revB_{Guid.NewGuid():N}");
        LanMessengerEngine? engA = null, engB = null;
        GameMatchSession? sesA = null, sesB = null;
        try
        {
            var svcA = new SettingsService(dirA); var stA = svcA.Load();
            stA.DisplayName = "RevA"; stA.DiscoveryPort = 0; stA.TcpListenPort = 0; stA.UdpTransportPort = 0; stA.MediaUdpPort = 0; stA.MediaTcpPort = 0; stA.EnableDebugLog = false; svcA.Save(stA);
            var svcB = new SettingsService(dirB); var stB = svcB.Load();
            stB.DisplayName = "RevB"; stB.DiscoveryPort = 0; stB.TcpListenPort = 0; stB.UdpTransportPort = 0; stB.MediaUdpPort = 0; stB.MediaTcpPort = 0; stB.EnableDebugLog = false; svcB.Save(stB);
            engA = new LanMessengerEngine(svcA); engB = new LanMessengerEngine(svcB);
            engA.Start(); engB.Start();
            sesA = new GameMatchSession(engA); sesB = new GameMatchSession(engB);
            var peerB = await engA.ConnectPeerAsync(engA.AddManualPeer("127.0.0.1", engB.BoundTcpPort, engB.BoundUdpTransportPort).DeviceId);

            Assert(!GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.Reversi), "Reversi must be strictly 1v1");
            await sesA.CreateMatchAsHostAsync(GameKind.Reversi, [(peerB.DeviceId, "RevB")]);
            await sesA.StartRoomMatchAsHostAsync();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sesB.MatchId != sesA.MatchId && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesB.MatchId == sesA.MatchId && !sesA.IsMultiPeerRoom, "Reversi 1v1 LAN match started cleanly");

            var boardA = new ReversiEngine(new ReversiConfig(8));
            var boardB = new ReversiEngine(new ReversiConfig(8));
            var mvA = boardA.GetValidMoves(ReversiDisc.Black)[0];
            Assert(boardA.TryPlace(mvA.X, mvA.Y, ReversiDisc.Black), "A plays opening Black move");
            string payloadJson = $"{{\"X\":{mvA.X},\"Y\":{mvA.Y},\"Disc\":1,\"Seq\":{boardA.MoveCount},\"Hash\":{boardA.ComputeStateHash()}}}";
            sesA.SendLocalEvent("ReversiMove", boardA.MoveCount, payloadJson);

            sw.Restart();
            while (!sesB.ReceivedEvents.Any(e => e.EventType == "ReversiMove") && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesB.ReceivedEvents.Any(e => e.EventType == "ReversiMove" && e.Value == 1), "B received ReversiMove seq=1");
            Assert(boardB.TryPlace(mvA.X, mvA.Y, ReversiDisc.Black) && boardA.ComputeStateHash() == boardB.ComputeStateHash(),
                "Both 1v1 Reversi nodes stay in exact hash lockstep");

            engB.SendGameLeave(engA.Settings.DeviceId, new GameLeavePayload { MatchId = sesA.MatchId, Reason = "Left" });
            sw.Restart();
            while (!sesA.IsEnded && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesA.IsEnded && sesA.LocalWon == true, "Reversi opponent leave must grant local win");
        }
        finally
        {
            sesA?.Dispose(); sesB?.Dispose(); engA?.Dispose(); engB?.Dispose();
            SqliteDatabaseStoreCleanup(dirA); SqliteDatabaseStoreCleanup(dirB);
        }
    }

    private static async Task TestDarkChessEngineAiAndLanAsync()
    {
        // 1. Deterministic 32-piece shuffle & zero-leak public view
        var d1 = new DarkChessEngine(new DarkChessConfig(Seed: 20261231));
        var d2 = new DarkChessEngine(new DarkChessConfig(Seed: 20261231));
        var pub0 = d1.CreatePublicState();
        Assert(pub0.Cells.Length == 32 && pub0.Cells.All(c => c.State == DarkChessCellState.FaceDown && c.Piece.IsEmpty),
            "All 32 face-down squares must leak ZERO hidden piece identities in PublicState");
        Assert(pub0.RemainingHiddenByType.Sum() == 32, "Remaining hidden bag must total exactly 32 pieces");

        // First flip assigns colors deterministically on both engines!
        Assert(d1.TryExecute(new DarkChessMove(DarkChessAction.Flip, 3, 1, 3, 1), expectedSeat: 0), "Seat 0 first flip succeeds");
        Assert(d2.TryExecute(new DarkChessMove(DarkChessAction.Flip, 3, 1, 3, 1), expectedSeat: 0), "Second engine mirrors exact first flip");
        Assert(d1.Seat0Side != DarkChessSide.None && d1.Seat0Side == d2.Seat0Side && d1.ComputeStateHash() == d2.ComputeStateHash(),
            "Shared seed produces identical first-flip piece and color assignment");

        // 2. Taiwan capture rules: Pawn slays General, General CANNOT eat Pawn, Cannon 1-screen jump capture!
        var rules = new DarkChessEngine(new DarkChessConfig(Seed: 99));
        var packed = new byte[64];
        // Put Red Pawn at (0,0), Black General at (1,0), Red Cannon at (0,2), FaceDown screen at (1,2), Black Advisor at (4,2), Black General at (5,2)
        static void Put(byte[] buf, int x, int y, DarkChessCellState st, DarkChessSide side, DarkChessRank rank)
        {
            int idx = DarkChessEngine.CellIndex(x, y);
            buf[idx] = (byte)st;
            buf[32 + idx] = (byte)(((byte)side << 4) | (byte)rank);
        }
        Put(packed, 0, 0, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.Pawn);
        Put(packed, 1, 0, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.General);
        Put(packed, 0, 2, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.Cannon);
        Put(packed, 1, 2, DarkChessCellState.FaceDown, DarkChessSide.Black, DarkChessRank.Pawn); // screen
        Put(packed, 4, 2, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Advisor);
        Put(packed, 5, 2, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Elephant);
        Put(packed, 7, 3, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.General);
        Put(packed, 6, 3, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Pawn);
        Assert(rules.LoadAuthoritativeState(packed, currentSeat: 0, DarkChessSide.Red, DarkChessSide.Black, moveCount: 4, noProgressPlies: 0),
            "Authoritative custom state loaded");

        // General CANNOT capture Pawn
        Assert(!rules.TryExecute(new DarkChessMove(DarkChessAction.Capture, 7, 3, 6, 3), 0), "General must NOT be allowed to capture Pawn");
        // Cannon CANNOT jump 2 screens (to 5,2) and CANNOT capture FaceDown (1,2)
        Assert(!rules.TryExecute(new DarkChessMove(DarkChessAction.Capture, 0, 2, 5, 2), 0), "Cannon must NOT jump 2 screens");
        Assert(!rules.TryExecute(new DarkChessMove(DarkChessAction.Capture, 0, 2, 1, 2), 0), "Cannon must NOT capture face-down piece");
        // Cannon CAN jump 1 screen (1,2) to capture Black Advisor at (4,2)!
        DarkChessMoveRecord? cannonRec = null;
        rules.MoveExecuted += r => cannonRec = r;
        Assert(rules.TryExecute(new DarkChessMove(DarkChessAction.Capture, 0, 2, 4, 2), 0), "Cannon 1-screen jump capture must succeed");
        Assert(cannonRec is not null && cannonRec.IsCannonShot && cannonRec.CapturedPiece?.Rank == DarkChessRank.Advisor, "Cannon shot flagged cleanly");
        Assert(rules.TryUndo(1), "Undo restores Cannon & Advisor cleanly");

        // Pawn CAN capture General (Giant Slayer!)
        DarkChessMoveRecord? slayRec = null;
        rules.MoveExecuted += r => slayRec = r;
        Assert(rules.TryExecute(new DarkChessMove(DarkChessAction.Capture, 0, 0, 1, 0), 0), "Red Pawn must be able to capture Black General");
        Assert(slayRec is not null && slayRec.IsGiantSlayer, "Pawn capturing General must set IsGiantSlayer=true");

        // 3. Fair Zero-Cheating 4-Tier AI verification (AI only sees PublicState!)
        var ai = new DarkChessAiPlayer();
        // Put Red General at (0,0) surrounded by FaceDown at (1,0), plus safe isolated FaceDown at (7,3); verify Hard/Master avoids flipping (1,0) right next to its own General!
        var riskPacked = new byte[64];
        Put(riskPacked, 0, 0, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.General);
        Put(riskPacked, 1, 0, DarkChessCellState.FaceDown, DarkChessSide.Black, DarkChessRank.Pawn); // AI CANNOT see this!
        Put(riskPacked, 7, 3, DarkChessCellState.FaceDown, DarkChessSide.Red, DarkChessRank.Horse);
        Put(riskPacked, 7, 0, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Horse);
        var riskEng = new DarkChessEngine(new DarkChessConfig(Seed: 55));
        riskEng.LoadAuthoritativeState(riskPacked, 0, DarkChessSide.Red, DarkChessSide.Black, 10, 0);
        var riskPlan = ai.ChooseMove(riskEng.CreatePublicState(), TetrisAiDifficulty.Master);
        Assert(riskPlan is not null && !(riskPlan.Move.Action == DarkChessAction.Flip && riskPlan.Move.FromX == 1 && riskPlan.Move.FromY == 0),
            "Master Dark Chess AI should avoid recklessly flipping right next to its own General while Black Pawns remain unrevealed");

        // Tactical IQ test A: Red General at (1,0) threatened by Black Pawn at (2,0) while safe FaceDown tiles exist -> MUST RESCUE General (NOT flip!)
        var rescuePacked = new byte[64];
        Put(rescuePacked, 1, 0, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.General);
        Put(rescuePacked, 2, 0, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Pawn);
        Put(rescuePacked, 7, 3, DarkChessCellState.FaceDown, DarkChessSide.Red, DarkChessRank.Horse);
        Put(rescuePacked, 6, 3, DarkChessCellState.FaceDown, DarkChessSide.Black, DarkChessRank.Horse);
        var rescueEng = new DarkChessEngine(new DarkChessConfig(Seed: 56));
        rescueEng.LoadAuthoritativeState(rescuePacked, 0, DarkChessSide.Red, DarkChessSide.Black, 10, 0);
        var rescuePlan = ai.ChooseMove(rescueEng.CreatePublicState(), TetrisAiDifficulty.Hard);
        Assert(rescuePlan is not null && rescuePlan.Move.Action == DarkChessAction.Move && rescuePlan.Move.FromX == 1 && rescuePlan.Move.FromY == 0,
            $"Hard AI MUST rescue General from adjacent enemy Pawn instead of flipping (chose {rescuePlan?.Move})");

        // Tactical IQ test B (Quiescence): Red Advisor at (1,0) next to Black Pawn at (2,0) GUARDED by Black General at (3,0) -> MUST NOT blunder Advisor to eat Pawn!
        var trapPacked = new byte[64];
        Put(trapPacked, 1, 0, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.Advisor);
        Put(trapPacked, 2, 0, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Pawn);
        Put(trapPacked, 3, 0, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.General);
        Put(trapPacked, 7, 3, DarkChessCellState.FaceDown, DarkChessSide.Red, DarkChessRank.Horse);
        var trapEng = new DarkChessEngine(new DarkChessConfig(Seed: 57));
        trapEng.LoadAuthoritativeState(trapPacked, 0, DarkChessSide.Red, DarkChessSide.Black, 12, 0);
        var trapPlan = ai.ChooseMove(trapEng.CreatePublicState(), TetrisAiDifficulty.Master);
        Assert(trapPlan is not null && !(trapPlan.Move.Action == DarkChessAction.Capture && trapPlan.Move.FromX == 1 && trapPlan.Move.ToX == 2),
            $"Master AI MUST see through poisoned Pawn guarded by Black General (chose {trapPlan?.Move})");

        // Tactical IQ test C: Red Cannon at (0,0) with screen (1,0) aimed at Black General (4,0) -> MUST fire Cannon shot!
        var shotPacked = new byte[64];
        Put(shotPacked, 0, 0, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.Cannon);
        Put(shotPacked, 1, 0, DarkChessCellState.FaceDown, DarkChessSide.Red, DarkChessRank.Pawn);
        Put(shotPacked, 4, 0, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.General);
        Put(shotPacked, 7, 3, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Horse);
        var shotEng = new DarkChessEngine(new DarkChessConfig(Seed: 58));
        shotEng.LoadAuthoritativeState(shotPacked, 0, DarkChessSide.Red, DarkChessSide.Black, 12, 0);
        var shotPlan = ai.ChooseMove(shotEng.CreatePublicState(), TetrisAiDifficulty.Hard);
        Assert(shotPlan is not null && shotPlan.IsCannonShot && shotPlan.Move.ToX == 4 && shotPlan.Move.ToY == 0,
            $"Hard AI must take free Cannon shot at Black General (chose {shotPlan?.Move})");

        // Tactical IQ test D (Grandmaster Guard-Flip): Red Cannon at (0,0) with screen (1,0) aimed at FaceDown (4,0),
        // while an enemy Cannon aims at another FaceDown (7,3) -> Master MUST prefer Guard-Flip (4,0) and NEVER feed (7,3)!
        var gfPacked = new byte[64];
        Put(gfPacked, 0, 0, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.Cannon);
        Put(gfPacked, 1, 0, DarkChessCellState.Revealed, DarkChessSide.Red, DarkChessRank.Pawn);
        Put(gfPacked, 4, 0, DarkChessCellState.FaceDown, DarkChessSide.Black, DarkChessRank.Advisor);
        Put(gfPacked, 0, 3, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Cannon);
        Put(gfPacked, 3, 3, DarkChessCellState.Revealed, DarkChessSide.Black, DarkChessRank.Pawn);
        Put(gfPacked, 7, 3, DarkChessCellState.FaceDown, DarkChessSide.Red, DarkChessRank.General);
        var gfEng = new DarkChessEngine(new DarkChessConfig(Seed: 59));
        gfEng.LoadAuthoritativeState(gfPacked, 0, DarkChessSide.Red, DarkChessSide.Black, 12, 0);
        var gfPlan = ai.ChooseMove(gfEng.CreatePublicState(), TetrisAiDifficulty.Master);
        Assert(gfPlan is not null && !(gfPlan.Move.Action == DarkChessAction.Flip && gfPlan.Move.FromX == 7 && gfPlan.Move.FromY == 3),
            $"Master AI must NEVER flip a dark tile inside enemy Cannon's kill zone (chose {gfPlan?.Move})");

        // Mathematical Zero-Peek Invariance Proof: swap ALL hidden identities under face-down cells ->
        // CreatePublicState() MUST be 100% identical and Master AI MUST pick the exact same move!
        var gfPackedSwapped = (byte[])gfPacked.Clone();
        Put(gfPackedSwapped, 4, 0, DarkChessCellState.FaceDown, DarkChessSide.Red, DarkChessRank.General);
        Put(gfPackedSwapped, 7, 3, DarkChessCellState.FaceDown, DarkChessSide.Black, DarkChessRank.Advisor);
        var gfEng2 = new DarkChessEngine(new DarkChessConfig(Seed: 59));
        gfEng2.LoadAuthoritativeState(gfPackedSwapped, 0, DarkChessSide.Red, DarkChessSide.Black, 12, 0);
        var pubA = gfEng.CreatePublicState();
        var pubB = gfEng2.CreatePublicState();
        Assert(pubA.Cells.SequenceEqual(pubB.Cells) && pubA.RemainingHiddenByType.SequenceEqual(pubB.RemainingHiddenByType)
            && pubA.RecentStateHashes.SequenceEqual(pubB.RecentStateHashes),
            "Zero-Peek invariant: swapping hidden face-down pieces must produce bit-for-bit identical PublicState");
        var gfPlan2 = new DarkChessAiPlayer().ChooseMove(pubB, TetrisAiDifficulty.Master);
        Assert(gfPlan2 is not null && gfPlan2.Move == gfPlan!.Move,
            "Zero-Peek invariant: Master AI decision must be 100% invariant to hidden face-down piece identities");

        // Simulate 30 plies of mixed 4-tier AI play to verify zero illegal moves or crashes
        var sim = new DarkChessEngine(new DarkChessConfig(Seed: 40404));
        TetrisAiDifficulty[] tiers = [TetrisAiDifficulty.Easy, TetrisAiDifficulty.Medium, TetrisAiDifficulty.Hard, TetrisAiDifficulty.Master];
        for (int ply = 0; ply < 30 && !sim.IsGameOver; ply++)
        {
            var plan = ai.ChooseMove(sim.CreatePublicState(), tiers[ply % tiers.Length]);
            Assert(plan is not null && sim.TryExecute(plan.Move), $"DarkChess AI ({tiers[ply % tiers.Length]}) must return a legal move at ply {ply}");
        }
        Assert(sim.MoveCount >= 10, "DarkChess AI simulation progressed cleanly");

        // 4. Real 2-node encrypted 1v1 LAN DarkChess match + shared seed lockstep + opponent leave win
        string dirA = Path.Combine(Path.GetTempPath(), $"ails_dcA_{Guid.NewGuid():N}");
        string dirB = Path.Combine(Path.GetTempPath(), $"ails_dcB_{Guid.NewGuid():N}");
        LanMessengerEngine? engA = null, engB = null;
        GameMatchSession? sesA = null, sesB = null;
        try
        {
            var svcA = new SettingsService(dirA); var stA = svcA.Load();
            stA.DisplayName = "DarkA"; stA.DiscoveryPort = 0; stA.TcpListenPort = 0; stA.UdpTransportPort = 0; stA.MediaUdpPort = 0; stA.MediaTcpPort = 0; stA.EnableDebugLog = false; svcA.Save(stA);
            var svcB = new SettingsService(dirB); var stB = svcB.Load();
            stB.DisplayName = "DarkB"; stB.DiscoveryPort = 0; stB.TcpListenPort = 0; stB.UdpTransportPort = 0; stB.MediaUdpPort = 0; stB.MediaTcpPort = 0; stB.EnableDebugLog = false; svcB.Save(stB);
            engA = new LanMessengerEngine(svcA); engB = new LanMessengerEngine(svcB);
            engA.Start(); engB.Start();
            sesA = new GameMatchSession(engA); sesB = new GameMatchSession(engB);
            var peerB = await engA.ConnectPeerAsync(engA.AddManualPeer("127.0.0.1", engB.BoundTcpPort, engB.BoundUdpTransportPort).DeviceId);

            Assert(!GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.DarkChess), "DarkChess must be strictly 1v1");
            await sesA.CreateMatchAsHostAsync(GameKind.DarkChess, [(peerB.DeviceId, "DarkB")]);
            await sesA.StartRoomMatchAsHostAsync();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sesB.MatchId != sesA.MatchId && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesB.MatchId == sesA.MatchId && !sesA.IsMultiPeerRoom, "DarkChess 1v1 LAN match started cleanly");

            var dcA = new DarkChessEngine(new DarkChessConfig(Seed: 987654));
            var dcB = new DarkChessEngine(new DarkChessConfig(Seed: 987654));
            var flip0 = new DarkChessMove(DarkChessAction.Flip, 2, 1, 2, 1);
            Assert(dcA.TryExecute(flip0, 0), "A flips first cell");
            sesA.SendLocalEvent("DarkChessMove", dcA.MoveCount,
                $"{{\"Action\":0,\"FromX\":2,\"FromY\":1,\"ToX\":2,\"ToY\":1,\"Seat\":0,\"Seq\":{dcA.MoveCount},\"Hash\":{dcA.ComputeStateHash()}}}");

            sw.Restart();
            while (!sesB.ReceivedEvents.Any(e => e.EventType == "DarkChessMove") && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesB.ReceivedEvents.Any(e => e.EventType == "DarkChessMove" && e.Value == 1), "B received DarkChessMove seq=1");
            Assert(dcB.TryExecute(flip0, 0) && dcA.ComputeStateHash() == dcB.ComputeStateHash(),
                "Both 1v1 DarkChess nodes stay in exact deterministic hash lockstep");

            engB.SendGameLeave(engA.Settings.DeviceId, new GameLeavePayload { MatchId = sesA.MatchId, Reason = "Left" });
            sw.Restart();
            while (!sesA.IsEnded && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesA.IsEnded && sesA.LocalWon == true, "DarkChess opponent leave must grant local win");
        }
        finally
        {
            sesA?.Dispose(); sesB?.Dispose(); engA?.Dispose(); engB?.Dispose();
            SqliteDatabaseStoreCleanup(dirA); SqliteDatabaseStoreCleanup(dirB);
        }
    }

    private static async Task TestPinballBreakoutEngineAiAndLanAsync()
    {
        // 1. Verify all 3 map layouts & both Vertical/Horizontal orientations
        var mMatrix = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.NeonMatrix, PinballOrientation.Vertical, 5, true, Seed: 101)).CreateSnapshot();
        var mArena = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.PinballArena, PinballOrientation.Horizontal, 7, true, Seed: 102)).CreateSnapshot();
        var mFort = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.TwinFortress, PinballOrientation.Vertical, 5, true, Seed: 103)).CreateSnapshot();
        Assert(mMatrix.Bricks.Length == 42 && mMatrix.Bumpers.Length == 2 && mMatrix.BoostPads.Length == 2,
            $"NeonMatrix expects 42 bricks + 2 turbo bumpers + 2 boost pads (got {mMatrix.Bricks.Length}/{mMatrix.Bumpers.Length}/{mMatrix.BoostPads.Length})");
        Assert(mMatrix.Bricks.Any(b => b.Kind == PinballBrickKind.Bomb) && mMatrix.Bricks.Any(b => b.Kind == PinballBrickKind.Prism),
            "NeonMatrix must include Bomb chain-blast bricks and Prism split bricks");
        Assert(mArena.Bumpers.Length == 5 && mArena.Slingshots.Length == 4 && mArena.Portals.Length == 2 && mArena.Orientation == PinballOrientation.Horizontal && mArena.BottomPaddle.MaxHp == 7,
            "PinballArena must spawn 5 bumpers (Turbo+Orbiting+Std), 4 slingshots, 2 linked warp portals and preserve Horizontal/7HP config");
        Assert(mFort.Bricks.Length >= 34 && mFort.Bumpers.Length == 2 && mFort.Bricks.Any(b => b.Kind == PinballBrickKind.Moving),
            "TwinFortress must spawn dual fortress walls, moving patrol bricks & 2 midfield turbo bumpers");

        // 1b. Verify Turbo Bumper rocket-boost, Bomb chain explosion, Prism split, Portal warp & Orbiting motion!
        var mechEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.PinballArena, Seed: 150));
        bool turboHit = false, portalWarped = false;
        mechEng.EventOccurred += ev =>
        {
            if (ev.Kind == PinballEventKind.TurboBumperHit) turboHit = true;
            if (ev.Kind == PinballEventKind.PortalWarp) portalWarped = true;
        };
        // Shoot directly into center Giant Turbo Bumper at (300, 450)
        mechEng.SpawnBallForTest(x: 300, y: 510, vx: 0, vy: -420, owner: 0);
        for (int i = 0; i < 12 && !turboHit; i++) mechEng.Tick(0.016);
        var turboSnap = mechEng.CreateSnapshot();
        Assert(turboHit && turboSnap.Balls.Length >= 1 && turboSnap.Balls[0].FlameTimer > 0.5 && Math.Abs(turboSnap.Balls[0].Vy) > 480,
            "Turbo Bumper must rocket-boost ball away with flame trail");

        // Shoot directly into Left Warp Portal at (54, 385)
        mechEng.SpawnBallForTest(x: 110, y: 385, vx: -420, vy: -40, owner: 0);
        for (int i = 0; i < 16 && !portalWarped; i++) mechEng.Tick(0.016);
        var portalSnap = mechEng.CreateSnapshot();
        Assert(portalWarped && portalSnap.Balls.Length >= 1 && portalSnap.Balls[0].X > 400,
            $"Warp Portal must teleport ball across arena to linked partner portal (got x={portalSnap.Balls[0].X:0.0})");

        // Shoot directly into a Bomb brick on NeonMatrix
        var matEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.NeonMatrix, Seed: 151));
        bool bombBoom = false;
        matEng.EventOccurred += ev =>
        {
            if (ev.Kind == PinballEventKind.BombExplosion) bombBoom = true;
        };
        var bombBrick = matEng.CreateSnapshot().Bricks.First(b => b.Kind == PinballBrickKind.Bomb);
        int preBombBricks = matEng.CreateSnapshot().Bricks.Length;
        matEng.SpawnBallForTest(x: bombBrick.X + bombBrick.Width * 0.5, y: bombBrick.Y + bombBrick.Height + 22, vx: 0, vy: -460, owner: 0);
        for (int i = 0; i < 10 && !bombBoom; i++) matEng.Tick(0.016);
        Assert(bombBoom && matEng.CreateSnapshot().Bricks.Length <= preBombBricks - 3,
            "Bomb brick must trigger chain explosion destroying multiple neighboring bricks");

        // Shoot directly from open midfield right into Left Prism brick at (24..70, 430..452), clear of the portal at (54, 385)!
        var prismEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.PinballArena, Seed: 152));
        bool prismSplitDirect = false;
        prismEng.EventOccurred += ev => { if (ev.Kind == PinballEventKind.PrismSplit) prismSplitDirect = true; };
        var prismBrick = prismEng.CreateSnapshot().Bricks.First(b => b.Kind == PinballBrickKind.Prism);
        prismEng.SpawnBallForTest(x: prismBrick.X + prismBrick.Width + 24, y: prismBrick.Y + prismBrick.Height * 0.5, vx: -460, vy: 20, owner: 0);
        for (int i = 0; i < 10 && !prismSplitDirect; i++) prismEng.Tick(0.016);
        Assert(prismSplitDirect && prismEng.CreateSnapshot().Balls.Length >= 2,
            "Prism brick must split hitting ball into 2 balls immediately on impact");

        // 2. 4-substep anti-tunneling + paddle cut angle (right edge cuts strongly right!)
        var cutEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.PinballArena, Seed: 202));
        cutEng.SpawnBallForTest(x: 342, y: 818, vx: 0, vy: 880, owner: 1);
        for (int i = 0; i < 6; i++) cutEng.Tick(0.016);
        var cutSnap = cutEng.CreateSnapshot();
        Assert(cutSnap.Balls.Length == 1 && cutSnap.Balls[0].Vy < -200 && cutSnap.Balls[0].Vx > 180,
            $"4-substep must prevent 880u/s tunneling and cut sharply right (vx={cutSnap.Balls[0].Vx:0.0}, vy={cutSnap.Balls[0].Vy:0.0})");

        // 2b. 120Hz fixed-step alpha interpolation produces monotonic sub-frame positions between physics ticks!
        var interpEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.PinballArena, Seed: 205));
        interpEng.SpawnBallForTest(x: 300, y: 600, vx: 0, vy: -400, owner: 0);
        interpEng.Tick(PinballBreakoutEngine.FixedStepSec * 1.25); // 1 step + 0.25 alpha
        double y1 = interpEng.CreateInterpolatedSnapshot().Balls[0].Y;
        interpEng.Tick(PinballBreakoutEngine.FixedStepSec * 0.50); // still 1 step, now 0.75 alpha!
        double y2 = interpEng.CreateInterpolatedSnapshot().Balls[0].Y;
        double yExact = interpEng.CreateSnapshot().Balls[0].Y;
        Assert(y2 < y1 && yExact < y2,
            $"Sub-frame alpha interpolation must smoothly advance between fixed steps (y1={y1:0.00}, y2={y2:0.00}, yExact={yExact:0.00})");

        // 3. Perfect Smash triggers hit-stop + piercing fireball that goes straight through bricks!
        var smashEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.NeonMatrix, Seed: 303));
        bool smashFired = false;
        smashEng.EventOccurred += ev => { if (ev.Kind == PinballEventKind.PerfectSmash) smashFired = true; };
        smashEng.SpawnBallForTest(x: 300, y: 822, vx: 0, vy: 520, owner: 1);
        Assert(smashEng.TriggerSmash(0), "Player 0 triggers Smash window");
        for (int i = 0; i < 5 && !smashFired; i++) smashEng.Tick(0.016);
        Assert(smashFired && smashEng.HitStopTimer > 0, "Perfect Smash must trigger event and arcade hit-stop freeze");
        // Advance past hit-stop and verify piercing fireball stays upward while smashing bricks
        int bricksBefore = smashEng.CreateSnapshot().Bricks.Length;
        for (int i = 0; i < 45; i++) smashEng.Tick(0.016);
        var afterSmash = smashEng.CreateSnapshot();
        Assert(afterSmash.Bricks.Length < bricksBefore, "Piercing Smash fireball must destroy bricks in its path");

        // 4. Energy Shield blocks goal leak and preserves HP
        var shieldEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.PinballArena, Seed: 404));
        bool shieldBlocked = false;
        shieldEng.EventOccurred += ev => { if (ev.Kind == PinballEventKind.ShieldBlock) shieldBlocked = true; };
        shieldEng.ApplyPowerUp(0, PinballPowerUpKind.EnergyShield);
        shieldEng.SpawnBallForTest(x: 50, y: 870, vx: 0, vy: 620, owner: 1);
        for (int i = 0; i < 8; i++) shieldEng.Tick(0.016);
        var shieldSnap = shieldEng.CreateSnapshot();
        Assert(shieldBlocked && shieldSnap.BottomPaddle.Hp == 5 && shieldSnap.Balls.Length == 1 && shieldSnap.Balls[0].Vy < 0,
            "Energy Shield must bounce goal-bound ball back without losing HP");

        // 5. Progressive Multi-Ball escalation (3 -> 5 -> 9 -> 12 -> 20) + ChaosStorm + Ball-vs-Ball elastic clash!
        var chaosEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.NeonMatrix, Seed: 505));
        int clashCount = 0;
        chaosEng.EventOccurred += ev => { if (ev.Kind == PinballEventKind.BallClash) clashCount++; };
        chaosEng.SpawnBallForTest(x: 300, y: 450, vx: 180, vy: -420, owner: 0);
        int[] expectedTiers = [3, 5, 9, 12, 20];
        foreach (int target in expectedTiers)
        {
            chaosEng.ApplyPowerUp(0, PinballPowerUpKind.MultiBall);
            int actual = chaosEng.CreateSnapshot().Balls.Length;
            Assert(actual == target, $"MultiBall tier should escalate to {target} balls, got {actual}");
        }
        // Run 40 frames of 20-ball chaos & verify elastic ball-vs-ball clashes and zero NaN coordinates!
        for (int i = 0; i < 40; i++) chaosEng.Tick(0.016);
        var chaosSnap = chaosEng.CreateSnapshot();
        Assert(clashCount > 0, $"20-ball Chaos Storm must trigger elastic Ball-vs-Ball clashes (got {clashCount})");
        Assert(chaosSnap.Balls.All(b => !double.IsNaN(b.X) && !double.IsNaN(b.Y) && b.X >= 0 && b.X <= PinballBreakoutEngine.ArenaWidth),
            "All 20 chaos balls must remain finite and bounded within arena");

        // 6. Verify remaining power-ups (Expand, Shrink, BrickRegen, TwinLaser, MagnetCatch, GravityVortex, TitanBall, ChaosStorm)
        var puEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.PinballArena, Seed: 606));
        puEng.SpawnBallForTest(x: 300, y: 450, vx: 150, vy: -420, owner: 0);
        puEng.ApplyPowerUp(0, PinballPowerUpKind.ExpandPaddle);
        puEng.ApplyPowerUp(0, PinballPowerUpKind.ShrinkOpponent);
        puEng.ApplyPowerUp(0, PinballPowerUpKind.BrickRegen);
        puEng.ApplyPowerUp(0, PinballPowerUpKind.TwinLaser);
        puEng.ApplyPowerUp(0, PinballPowerUpKind.MagnetCatch);
        puEng.ApplyPowerUp(0, PinballPowerUpKind.GravityVortex);
        puEng.ApplyPowerUp(0, PinballPowerUpKind.TitanBall);
        puEng.ApplyPowerUp(0, PinballPowerUpKind.ChaosStorm);
        for (int i = 0; i < 15; i++) puEng.Tick(0.016);
        var puSnap = puEng.CreateSnapshot();
        Assert(puSnap.BottomPaddle.HalfWidth > PinballBreakoutEngine.BasePaddleHalfW * 1.3, "ExpandPaddle widens owner paddle");
        Assert(puSnap.TopPaddle.HalfWidth < PinballBreakoutEngine.BasePaddleHalfW * 0.75, "ShrinkOpponent narrows rival paddle");
        Assert(puSnap.Vortexes.Length >= 1, "GravityVortex spawns active vortex in rival half");
        Assert(puSnap.Balls.Length >= 9 && puSnap.Balls.Any(b => b.Radius > PinballBreakoutEngine.BaseBallRadius * 1.4),
            "ChaosStorm + TitanBall must spawn 9+ balls including enlarged golden Titan ball");

        // 7. All 4 AI tiers update cleanly with bounded speeds
        foreach (var diff in new[] { TetrisAiDifficulty.Easy, TetrisAiDifficulty.Medium, TetrisAiDifficulty.Hard, TetrisAiDifficulty.Master })
        {
            var aiEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.TwinFortress, Seed: 707 + (int)diff));
            var aiTop = new PinballBreakoutAiPlayer(diff, seed: 808);
            for (int f = 0; f < 90; f++)
            {
                aiTop.Update(aiEng, 1, 0.016);
                aiEng.Tick(0.016);
            }
            var s = aiEng.CreateSnapshot();
            Assert(!double.IsNaN(s.TopPaddle.X) && s.TopPaddle.X >= s.TopPaddle.HalfWidth && s.TopPaddle.X <= PinballBreakoutEngine.ArenaWidth - s.TopPaddle.HalfWidth,
                $"Pinball AI ({diff}) must stay smoothly bounded within arena");
        }

        // 8. Real 2-node encrypted 1v1 LAN Pinball sync + strict 1v1 guard + opponent leave win
        string dirA = Path.Combine(Path.GetTempPath(), $"ails_pbA_{Guid.NewGuid():N}");
        string dirB = Path.Combine(Path.GetTempPath(), $"ails_pbB_{Guid.NewGuid():N}");
        LanMessengerEngine? engA = null, engB = null;
        GameMatchSession? sesA = null, sesB = null;
        try
        {
            var svcA = new SettingsService(dirA); var stA = svcA.Load();
            stA.DisplayName = "PinA"; stA.DiscoveryPort = 0; stA.TcpListenPort = 0; stA.UdpTransportPort = 0; stA.MediaUdpPort = 0; stA.MediaTcpPort = 0; stA.EnableDebugLog = false; svcA.Save(stA);
            var svcB = new SettingsService(dirB); var stB = svcB.Load();
            stB.DisplayName = "PinB"; stB.DiscoveryPort = 0; stB.TcpListenPort = 0; stB.UdpTransportPort = 0; stB.MediaUdpPort = 0; stB.MediaTcpPort = 0; stB.EnableDebugLog = false; svcB.Save(stB);
            engA = new LanMessengerEngine(svcA); engB = new LanMessengerEngine(svcB);
            engA.Start(); engB.Start();
            sesA = new GameMatchSession(engA); sesB = new GameMatchSession(engB);
            var peerB = await engA.ConnectPeerAsync(engA.AddManualPeer("127.0.0.1", engB.BoundTcpPort, engB.BoundUdpTransportPort).DeviceId);

            Assert(!GameMultiplayerPolicy.SupportsMultiPeerRoom(GameKind.PinballBreakout), "PinballBreakout must be strictly 1v1");
            await sesA.CreateMatchAsHostAsync(GameKind.PinballBreakout, [(peerB.DeviceId, "PinB")]);
            await sesA.StartRoomMatchAsHostAsync();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sesB.MatchId != sesA.MatchId && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesB.MatchId == sesA.MatchId && !sesA.IsMultiPeerRoom, "Pinball 1v1 LAN match started cleanly");

            sesB.SendLocalEvent("PinballInput", 1, "{\"TargetX\":412.5,\"HasTargetX\":true,\"MoveDir\":0,\"Smash\":true}");
            sw.Restart();
            while (!sesA.ReceivedEvents.Any(e => e.EventType == "PinballInput") && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesA.ReceivedEvents.Any(e => e.EventType == "PinballInput" && e.Value == 1), "Host received Client PinballInput with Smash");

            // 8b. Verify PinballWireCodec compact delta packet fits inside a single UDP MTU (< 600 bytes) & detects broken bricks locally!
            var wireEng = new PinballBreakoutEngine(new PinballBreakoutConfig(PinballMapLayout.NeonMatrix, Seed: 909));
            var initSnap = wireEng.CreateSnapshot();
            string deltaJson = System.Text.Json.JsonSerializer.Serialize(PinballWireCodec.Encode(initSnap, includeBricks: false));
            Assert(deltaJson.Length < 600, $"Compact Pinball delta frame must fit easily inside 1 UDP MTU (<600B), got {deltaJson.Length}B");
            var bombB = initSnap.Bricks.First(b => b.Kind == PinballBrickKind.Bomb);
            wireEng.SpawnBallForTest(bombB.X + bombB.Width * 0.5, bombB.Y + bombB.Height + 20, 0, -460, 0);
            for (int f = 0; f < 10; f++) wireEng.Tick(0.016);
            var afterSnap = wireEng.CreateSnapshot();
            var decoded = PinballWireCodec.Decode(PinballWireCodec.Encode(afterSnap, includeBricks: true), initSnap, out var brokenList);
            Assert(decoded.Bricks.Length == afterSnap.Bricks.Length && brokenList is { Count: >= 3 },
                $"PinballWireCodec must accurately sync bricks & locally detect broken bricks (broken={brokenList?.Count ?? 0})");

            // 8c. Verify 1v1 Rematch signal arrives cleanly on peer
            bool rematchGot = false;
            engB.GameRematchReceived += (_, _) => rematchGot = true;
            engA.SendGameRematch(peerB.DeviceId, new GameRematchPayload { MatchId = sesA.MatchId, NewMatchId = Guid.NewGuid().ToString("N"), Seed = 4242, BoardWidth = 600, StartLevel = 1 });
            sw.Restart();
            while (!rematchGot && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(rematchGot, "Peer B must receive GameRematch notification immediately");

            engB.SendGameLeave(engA.Settings.DeviceId, new GameLeavePayload { MatchId = sesA.MatchId, Reason = "Left" });
            sw.Restart();
            while (!sesA.IsEnded && sw.ElapsedMilliseconds < 4000) await Task.Delay(15);
            Assert(sesA.IsEnded && sesA.LocalWon == true, "Pinball opponent leave must grant local win");
        }
        finally
        {
            sesA?.Dispose(); sesB?.Dispose(); engA?.Dispose(); engB?.Dispose();
            SqliteDatabaseStoreCleanup(dirA); SqliteDatabaseStoreCleanup(dirB);
        }
    }
}
