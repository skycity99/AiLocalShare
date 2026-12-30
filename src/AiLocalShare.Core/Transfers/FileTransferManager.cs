using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using AiLocalShare.Core.Models;
using AiLocalShare.Core.Network;

namespace AiLocalShare.Core.Transfers;

public sealed class FileTransferManager : IDisposable
{
    private sealed class OutgoingContext
    {
        public required FileTransferItem Item { get; init; }
        public required string SourcePath { get; init; }
        public required PeerSession Session { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public volatile bool PauseRequested;
        public TaskCompletionSource<FileAcceptPayload?> OfferResponseTcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<FileDoneAckPayload> DoneAckTcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record PausedTransferState(
        FileTransferItem Item,
        string? SourcePath,
        string? TempPartPath,
        PeerSession LastSession);

    private sealed class IncomingContext : IDisposable
    {
        public required FileTransferItem Item { get; init; }
        public required PeerSession Session { get; init; }
        public required string TargetFinalPath { get; init; }
        public required string TempPartPath { get; init; }
        public required FileStream Stream { get; init; }
        public required Stopwatch Stopwatch { get; init; }
        public long LastReportedBytes { get; set; }
        public long LastReportMs { get; set; }
        public double LastReportedPercent { get; set; }
        public DateTime LastChunkUtc { get; set; } = DateTime.UtcNow;
        public void Dispose() => Stream.Dispose();
    }

    private readonly AppSettings _settings;
    private readonly Action<string, string> _log;
    private readonly ConcurrentDictionary<string, OutgoingContext> _outgoing = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IncomingContext> _incoming = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PausedTransferState> _paused = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, FileTransferItem> _pendingManualApprovals = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (PeerSession Session, FileOfferPayload Offer)> _pendingOffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _stallWatchdogTimer;

    public event Action<FileTransferItem>? TransferAdded;
    public event Action<FileTransferItem>? TransferUpdated;
    public event Action<FileTransferItem>? IncomingApprovalRequired;

    public FileTransferManager(AppSettings settings, Action<string, string> log)
    {
        _settings = settings;
        _log = log;
        _stallWatchdogTimer = new Timer(_ => CheckStalledIncomingTransfers(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
    }

    public Task<FileTransferItem> SendFileEntryAsync(
        PeerSession session,
        OutgoingFileEntry entry,
        string? batchId,
        CancellationToken ct = default)
        => SendFileEntryInternalAsync(session, entry, batchId, null, null, ct);

    private async Task<FileTransferItem> SendFileEntryInternalAsync(
        PeerSession session,
        OutgoingFileEntry entry,
        string? batchId,
        string? existingTransferId,
        FileTransferItem? existingItem,
        CancellationToken ct)
    {
        string transferId = existingTransferId ?? Guid.NewGuid().ToString("N");
        var item = existingItem ?? new FileTransferItem
        {
            TransferId = transferId,
            BatchId = batchId,
            PeerDeviceId = session.RemoteDeviceId,
            PeerName = session.RemoteDisplayName,
            IsOutgoing = true,
            FileName = entry.FileName,
            RelativePath = entry.RelativePath,
            RootFolderName = entry.RootFolderName,
            TotalBytes = entry.FileSize,
            LocalPath = entry.SourceFullPath,
            State = TransferState.Negotiating,
            IsImage = entry.IsImage,
            IsVoiceMessage = entry.IsVoiceMessage,
            VoiceDurationSeconds = entry.VoiceDurationSeconds,
            VoiceWaveformJson = entry.VoiceWaveformJson
        };
        if (existingItem is not null)
        {
            item.State = TransferState.Negotiating;
            item.ErrorMessage = null;
            item.BytesPerSecond = 0;
            item.EtaSeconds = 0;
            TransferUpdated?.Invoke(item);
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ctx = new OutgoingContext
        {
            Item = item,
            SourcePath = entry.SourceFullPath,
            Session = session,
            Cts = cts
        };

        _outgoing[transferId] = ctx;
        if (existingItem is null)
            TransferAdded?.Invoke(item);

        _ = Task.Run(() => ExecuteOutgoingAsync(ctx));
        return item;
    }

    private async Task ExecuteOutgoingAsync(OutgoingContext ctx)
    {
        var item = ctx.Item;
        using var disconnectCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.Cts.Token, disconnectCts.Token);
        var ct = linkedCts.Token;

        void OnSessionDisconnected(PeerSession _, string? reason)
        {
            disconnectCts.Cancel();
        }

        ctx.Session.Disconnected += OnSessionDisconnected;
        if (!ctx.Session.IsAlive)
            disconnectCts.Cancel();

        try
        {
            if (!ctx.Session.IsAlive)
                throw new IOException("Peer disconnected");

            int chunkSize = ctx.Session.Mode switch
            {
                TransportMode.UdpBroadcast => 8192,
                TransportMode.UdpReliable => 16384,
                _ => 65536
            };
            var offer = new FileOfferPayload
            {
                TransferId = item.TransferId,
                BatchId = item.BatchId,
                FileName = item.FileName,
                RelativePath = item.RelativePath,
                RootFolderName = item.RootFolderName,
                FileSize = item.TotalBytes,
                IsImage = item.IsImage,
                IsVoiceMessage = item.IsVoiceMessage,
                VoiceDurationSeconds = item.VoiceDurationSeconds,
                VoiceWaveformJson = item.VoiceWaveformJson,
                ChunkSize = chunkSize
            };

            await ctx.Session.SendControlAsync(FrameType.FileOffer, offer, ct).ConfigureAwait(false);

            using var offerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            offerTimeout.CancelAfter(TimeSpan.FromSeconds(12));

            FileAcceptPayload? accept;
            try
            {
                accept = await ctx.OfferResponseTcs.Task.WaitAsync(offerTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ctx.Cts.IsCancellationRequested)
            {
                if (disconnectCts.IsCancellationRequested || !ctx.Session.IsAlive)
                    throw new IOException("Peer disconnected");
                throw new TimeoutException("Waiting for peer response timed out (peer may be offline)");
            }

            if (accept is null)
            {
                item.State = TransferState.Cancelled;
                item.ErrorMessage = "Rejected by receiver";
                TransferUpdated?.Invoke(item);
                return;
            }

            long resumeOffset = Math.Clamp(accept.ResumeOffset, 0, item.TotalBytes);
            item.TransferredBytes = resumeOffset;
            item.State = TransferState.Transferring;
            TransferUpdated?.Invoke(item);

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var fs = new FileStream(ctx.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, chunkSize, useAsync: true);

            // If resuming, hash [0..resumeOffset) first so FileDone carries complete file SHA-256
            if (resumeOffset > 0)
            {
                byte[] preBuf = new byte[65536];
                long hashed = 0;
                while (hashed < resumeOffset)
                {
                    int toRead = (int)Math.Min(preBuf.Length, resumeOffset - hashed);
                    int n = await fs.ReadAsync(preBuf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    sha.AppendData(preBuf, 0, n);
                    hashed += n;
                }
            }

            byte[] buffer = new byte[chunkSize];
            long offset = resumeOffset;
            var sw = Stopwatch.StartNew();
            long lastReportMs = 0;
            long lastReportedBytes = resumeOffset;
            double lastReportedPercent = item.TotalBytes > 0 ? resumeOffset * 100.0 / item.TotalBytes : 0;

            while (offset < item.TotalBytes)
            {
                ct.ThrowIfCancellationRequested();
                int n = await fs.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n == 0) break;

                sha.AppendData(buffer, 0, n);
                byte[] framePayload = FileChunkCodec.Encode(item.TransferId, offset, buffer.AsSpan(0, n));

                using var chunkTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                chunkTimeout.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    await ctx.Session.SendFileChunkAsync(framePayload, chunkTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ctx.Cts.IsCancellationRequested)
                {
                    if (disconnectCts.IsCancellationRequested || !ctx.Session.IsAlive)
                        throw new IOException("Peer disconnected");
                    throw new TimeoutException("Send timed out (peer did not respond or is offline)");
                }

                offset += n;
                item.TransferredBytes = offset;

                long nowMs = sw.ElapsedMilliseconds;
                double pct = item.TotalBytes > 0 ? offset * 100.0 / item.TotalBytes : 100;
                if (nowMs - lastReportMs >= 45 || pct - lastReportedPercent >= 2.0)
                {
                    double dt = Math.Max((nowMs - lastReportMs) / 1000.0, 0.02);
                    item.BytesPerSecond = (offset - lastReportedBytes) / dt;
                    item.EtaSeconds = item.BytesPerSecond > 1 ? (item.TotalBytes - offset) / item.BytesPerSecond : 0;
                    lastReportMs = nowMs;
                    lastReportedBytes = offset;
                    lastReportedPercent = pct;
                    TransferUpdated?.Invoke(item);
                }
            }

            string sha256Hex = Convert.ToHexString(sha.GetHashAndReset());
            item.Sha256 = sha256Hex;
            item.TransferredBytes = item.TotalBytes;
            TransferUpdated?.Invoke(item);

            await ctx.Session.SendFileOrderedControlAsync(FrameType.FileDone, new FileDonePayload
            {
                TransferId = item.TransferId,
                Sha256 = sha256Hex,
                TotalBytes = item.TotalBytes
            }, ct).ConfigureAwait(false);

            // Wait briefly for receiver SHA-256 verification confirmation so progress reflects actual completion
            try
            {
                using var ackTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ackTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                var ack = await ctx.DoneAckTcs.Task.WaitAsync(ackTimeout.Token).ConfigureAwait(false);
                if (!ack.Verified)
                    throw new IOException(ack.ErrorMessage ?? "Receiver failed verification.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Proceed if receiver doesn't send FileDoneAck within 10s
            }

            item.State = TransferState.Completed;
            item.CompletedUtc = DateTime.UtcNow;
            item.EtaSeconds = 0;
            TransferUpdated?.Invoke(item);
            _log("XFER", $"Sent {item.RelativePath} ({item.TotalBytes} bytes) to {item.PeerName}");
        }
        catch (OperationCanceledException) when (disconnectCts.IsCancellationRequested || !ctx.Session.IsAlive)
        {
            item.State = TransferState.Failed;
            item.ErrorMessage = "Peer disconnected";
            TransferUpdated?.Invoke(item);
            _log("XFER", $"Send failed for {item.FileName}: Peer disconnected");
        }
        catch (OperationCanceledException) when (ctx.PauseRequested)
        {
            item.State = TransferState.Paused;
            item.BytesPerSecond = 0;
            item.EtaSeconds = 0;
            item.ErrorMessage = null;
            _paused[item.TransferId] = new PausedTransferState(item, ctx.SourcePath, null, ctx.Session);
            TransferUpdated?.Invoke(item);
            _log("XFER", $"Paused outgoing transfer {item.FileName} at {item.TransferredBytes}/{item.TotalBytes} bytes");
        }
        catch (OperationCanceledException)
        {
            item.State = TransferState.Cancelled;
            item.ErrorMessage = "Cancelled";
            TransferUpdated?.Invoke(item);
        }
        catch (Exception ex)
        {
            item.State = TransferState.Failed;
            item.ErrorMessage = ex.Message;
            TransferUpdated?.Invoke(item);
            _log("XFER", $"Send failed for {item.FileName}: {ex.Message}");
        }
        finally
        {
            ctx.Session.Disconnected -= OnSessionDisconnected;
            // Value-matched removal prevents a paused old task from deleting a newly-resumed OutgoingContext!
            _outgoing.TryRemove(new KeyValuePair<string, OutgoingContext>(item.TransferId, ctx));
            ctx.Cts.Dispose();
        }
    }

    public async Task PauseTransferAsync(string transferId)
    {
        if (_outgoing.TryGetValue(transferId, out var outCtx))
        {
            outCtx.PauseRequested = true;
            outCtx.Cts.Cancel();
            try
            {
                await outCtx.Session.SendControlAsync(FrameType.FilePause, new FilePausePayload { TransferId = transferId }).ConfigureAwait(false);
            }
            catch { }
            return;
        }

        if (_incoming.TryRemove(transferId, out var inCtx))
        {
            try { await inCtx.Stream.FlushAsync().ConfigureAwait(false); } catch { }
            inCtx.Dispose();
            inCtx.Item.State = TransferState.Paused;
            inCtx.Item.BytesPerSecond = 0;
            inCtx.Item.EtaSeconds = 0;
            inCtx.Item.ErrorMessage = null;
            _paused[transferId] = new PausedTransferState(inCtx.Item, null, inCtx.TempPartPath, inCtx.Session);
            TransferUpdated?.Invoke(inCtx.Item);
            try
            {
                await inCtx.Session.SendControlAsync(FrameType.FilePause, new FilePausePayload { TransferId = transferId }).ConfigureAwait(false);
            }
            catch { }
            _log("XFER", $"Paused incoming transfer {inCtx.Item.FileName} at {inCtx.Item.TransferredBytes}/{inCtx.Item.TotalBytes} bytes");
        }
    }

    public async Task<bool> ResumeTransferAsync(string transferId, PeerSession? currentSession = null)
    {
        if (!_paused.TryRemove(transferId, out var state))
            return false;

        var session = currentSession ?? state.LastSession;
        if (!session.IsAlive)
        {
            _paused[transferId] = state;
            return false;
        }

        if (state.Item.IsOutgoing && !string.IsNullOrWhiteSpace(state.SourcePath) && File.Exists(state.SourcePath))
        {
            var fi = new FileInfo(state.SourcePath);
            var entry = new OutgoingFileEntry(
                state.SourcePath,
                state.Item.FileName,
                state.Item.RelativePath,
                state.Item.RootFolderName,
                fi.Length,
                state.Item.IsImage,
                state.Item.IsVoiceMessage,
                state.Item.VoiceDurationSeconds,
                state.Item.VoiceWaveformJson);
            await SendFileEntryInternalAsync(session, entry, state.Item.BatchId, transferId, state.Item, CancellationToken.None).ConfigureAwait(false);
            return true;
        }

        if (!state.Item.IsOutgoing)
        {
            long offset = 0;
            if (!string.IsNullOrWhiteSpace(state.TempPartPath) && File.Exists(state.TempPartPath))
                offset = new FileInfo(state.TempPartPath).Length;

            state.Item.TransferredBytes = offset;
            state.Item.State = TransferState.Negotiating;
            state.Item.ErrorMessage = null;
            TransferUpdated?.Invoke(state.Item);
            try
            {
                await session.SendControlAsync(FrameType.FileResume, new FileResumePayload
                {
                    TransferId = transferId,
                    ResumeOffset = offset
                }).ConfigureAwait(false);
                return true;
            }
            catch
            {
                state.Item.State = TransferState.Paused;
                _paused[transferId] = state;
                TransferUpdated?.Invoke(state.Item);
                return false;
            }
        }

        return false;
    }

    public async Task CancelTransferAsync(string transferId)
    {
        _paused.TryRemove(transferId, out var pausedState);
        if (pausedState is not null)
        {
            pausedState.Item.State = TransferState.Cancelled;
            pausedState.Item.ErrorMessage = "Cancelled";
            TransferUpdated?.Invoke(pausedState.Item);
            try
            {
                await pausedState.LastSession.SendControlAsync(FrameType.FileCancel, new FileCancelPayload { TransferId = transferId }).ConfigureAwait(false);
            }
            catch { }
        }

        if (_outgoing.TryGetValue(transferId, out var outCtx))
        {
            outCtx.PauseRequested = false;
            outCtx.Cts.Cancel();
            try
            {
                await outCtx.Session.SendControlAsync(FrameType.FileCancel, new FileCancelPayload { TransferId = transferId }).ConfigureAwait(false);
            }
            catch { }
        }

        if (_incoming.TryRemove(transferId, out var inCtx))
        {
            inCtx.Item.State = TransferState.Cancelled;
            inCtx.Item.ErrorMessage = "Cancelled";
            inCtx.Dispose();
            TransferUpdated?.Invoke(inCtx.Item);
        }
    }

    public async Task ApproveIncomingAsync(string transferId, bool accept)
    {
        if (!_pendingOffers.TryRemove(transferId, out var pending))
            return;
        _pendingManualApprovals.TryRemove(transferId, out _);

        if (accept)
            await StartReceivingAsync(pending.Session, pending.Offer).ConfigureAwait(false);
        else
            await pending.Session.SendControlAsync(FrameType.FileReject, new FileRejectPayload { TransferId = transferId }).ConfigureAwait(false);
    }

    public async Task HandleFrameAsync(PeerSession session, FrameType type, byte[] payload)
    {
        switch (type)
        {
            case FrameType.FileOffer:
            {
                var offer = FrameCodec.DeserializeJson<FileOfferPayload>(payload);
                if (offer is null) return;
                await OnFileOfferReceivedAsync(session, offer).ConfigureAwait(false);
                break;
            }
            case FrameType.FileAccept:
            {
                var accept = FrameCodec.DeserializeJson<FileAcceptPayload>(payload);
                if (accept is not null && _outgoing.TryGetValue(accept.TransferId, out var ctx))
                    ctx.OfferResponseTcs.TrySetResult(accept);
                break;
            }
            case FrameType.FileReject:
            {
                var reject = FrameCodec.DeserializeJson<FileRejectPayload>(payload);
                if (reject is not null && _outgoing.TryGetValue(reject.TransferId, out var ctx))
                    ctx.OfferResponseTcs.TrySetResult(null);
                break;
            }
            case FrameType.FileChunk:
            {
                var (transferId, offset, data) = FileChunkCodec.Decode(payload);
                await OnFileChunkReceivedAsync(transferId, offset, data).ConfigureAwait(false);
                break;
            }
            case FrameType.FileDone:
            {
                var done = FrameCodec.DeserializeJson<FileDonePayload>(payload);
                if (done is not null && _incoming.TryRemove(done.TransferId, out var ctx))
                    _ = FinalizeIncomingAsync(ctx, done);
                break;
            }
            case FrameType.FileDoneAck:
            {
                var ack = FrameCodec.DeserializeJson<FileDoneAckPayload>(payload);
                if (ack is not null && _outgoing.TryGetValue(ack.TransferId, out var outCtx))
                    outCtx.DoneAckTcs.TrySetResult(ack);
                break;
            }
            case FrameType.FilePause:
            {
                var pause = FrameCodec.DeserializeJson<FilePausePayload>(payload);
                if (pause is not null)
                {
                    if (_outgoing.TryGetValue(pause.TransferId, out var outCtx))
                    {
                        outCtx.PauseRequested = true;
                        outCtx.Cts.Cancel();
                    }
                    if (_incoming.TryRemove(pause.TransferId, out var inCtx))
                    {
                        try { await inCtx.Stream.FlushAsync().ConfigureAwait(false); } catch { }
                        inCtx.Dispose();
                        inCtx.Item.State = TransferState.Paused;
                        inCtx.Item.BytesPerSecond = 0;
                        inCtx.Item.EtaSeconds = 0;
                        _paused[pause.TransferId] = new PausedTransferState(inCtx.Item, null, inCtx.TempPartPath, inCtx.Session);
                        TransferUpdated?.Invoke(inCtx.Item);
                    }
                }
                break;
            }
            case FrameType.FileResume:
            {
                var resume = FrameCodec.DeserializeJson<FileResumePayload>(payload);
                if (resume is not null)
                    await ResumeTransferAsync(resume.TransferId, session).ConfigureAwait(false);
                break;
            }
            case FrameType.FileCancel:
            {
                var cancel = FrameCodec.DeserializeJson<FileCancelPayload>(payload);
                if (cancel is not null)
                {
                    if (_paused.TryRemove(cancel.TransferId, out var pState))
                    {
                        pState.Item.State = TransferState.Cancelled;
                        pState.Item.ErrorMessage = cancel.Reason;
                        TransferUpdated?.Invoke(pState.Item);
                    }
                    if (_outgoing.TryGetValue(cancel.TransferId, out var outCtx))
                    {
                        outCtx.PauseRequested = false;
                        outCtx.Cts.Cancel();
                    }
                    if (_incoming.TryRemove(cancel.TransferId, out var inCtx))
                    {
                        inCtx.Item.State = TransferState.Cancelled;
                        inCtx.Item.ErrorMessage = cancel.Reason;
                        inCtx.Dispose();
                        TransferUpdated?.Invoke(inCtx.Item);
                    }
                }
                break;
            }
        }
    }

    private async Task OnFileOfferReceivedAsync(PeerSession session, FileOfferPayload offer)
    {
        bool autoAccept = _settings.AutoAcceptFiles;
        if (autoAccept && _settings.AutoAcceptMaxSizeMb > 0)
        {
            long maxBytes = _settings.AutoAcceptMaxSizeMb * 1024L * 1024L;
            if (offer.FileSize > maxBytes)
                autoAccept = false;
        }

        if (_settings.RequireFirstTimeTrust && !_settings.TrustedDeviceIds.Contains(session.RemoteDeviceId))
            autoAccept = false;

        if (!autoAccept)
        {
            string targetPath = PathSafetyHelper.ResolveSafeSavePath(
                _settings.DefaultSaveDirectory,
                session.RemoteDisplayName,
                _settings.CreateSenderSubfolder,
                offer.RootFolderName,
                offer.RelativePath,
                offer.FileName);

            var pendingItem = new FileTransferItem
            {
                TransferId = offer.TransferId,
                BatchId = offer.BatchId,
                PeerDeviceId = session.RemoteDeviceId,
                PeerName = session.RemoteDisplayName,
                IsOutgoing = false,
                FileName = offer.FileName,
                RelativePath = offer.RelativePath,
                RootFolderName = offer.RootFolderName,
                TotalBytes = offer.FileSize,
                LocalPath = targetPath,
                State = TransferState.Negotiating,
                IsImage = offer.IsImage,
                IsVoiceMessage = offer.IsVoiceMessage,
                VoiceDurationSeconds = offer.VoiceDurationSeconds,
                VoiceWaveformJson = offer.VoiceWaveformJson
            };

            _pendingOffers[offer.TransferId] = (session, offer);
            _pendingManualApprovals[offer.TransferId] = pendingItem;
            TransferAdded?.Invoke(pendingItem);
            IncomingApprovalRequired?.Invoke(pendingItem);
            return;
        }

        await StartReceivingAsync(session, offer).ConfigureAwait(false);
    }

    private async Task StartReceivingAsync(PeerSession session, FileOfferPayload offer)
    {
        string targetPath = PathSafetyHelper.ResolveSafeSavePath(
            _settings.DefaultSaveDirectory,
            session.RemoteDisplayName,
            _settings.CreateSenderSubfolder,
            offer.RootFolderName,
            offer.RelativePath,
            offer.FileName);

        string finalPath = PathSafetyHelper.ApplyDuplicatePolicy(targetPath, _settings.DuplicateFilePolicy);
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);

        // Deterministic .ailspart name for resume support across interrupted runs
        string partPath = targetPath + ".ailspart";
        long resumeOffset = 0;
        if (File.Exists(partPath))
        {
            var fi = new FileInfo(partPath);
            if (fi.Length > 0 && fi.Length < offer.FileSize)
                resumeOffset = fi.Length;
            else if (fi.Length >= offer.FileSize)
                File.Delete(partPath);
        }

        var fs = new FileStream(partPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 65536, useAsync: true);
        if (resumeOffset > 0)
            fs.Seek(resumeOffset, SeekOrigin.Begin);

        var item = new FileTransferItem
        {
            TransferId = offer.TransferId,
            BatchId = offer.BatchId,
            PeerDeviceId = session.RemoteDeviceId,
            PeerName = session.RemoteDisplayName,
            IsOutgoing = false,
            FileName = offer.FileName,
            RelativePath = offer.RelativePath,
            RootFolderName = offer.RootFolderName,
            TotalBytes = offer.FileSize,
            TransferredBytes = resumeOffset,
            LocalPath = finalPath,
            State = TransferState.Transferring,
            IsImage = offer.IsImage,
            IsVoiceMessage = offer.IsVoiceMessage,
            VoiceDurationSeconds = offer.VoiceDurationSeconds,
            VoiceWaveformJson = offer.VoiceWaveformJson
        };

        var ctx = new IncomingContext
        {
            Item = item,
            Session = session,
            TargetFinalPath = finalPath,
            TempPartPath = partPath,
            Stream = fs,
            Stopwatch = Stopwatch.StartNew(),
            LastReportedBytes = resumeOffset,
            LastReportedPercent = offer.FileSize > 0 ? resumeOffset * 100.0 / offer.FileSize : 0
        };

        bool isResume = _paused.TryRemove(offer.TransferId, out _);
        _incoming[offer.TransferId] = ctx;
        if (isResume)
            TransferUpdated?.Invoke(item);
        else
            TransferAdded?.Invoke(item);

        await session.SendControlAsync(FrameType.FileAccept, new FileAcceptPayload
        {
            TransferId = offer.TransferId,
            ResumeOffset = resumeOffset
        }).ConfigureAwait(false);
    }

    private async Task OnFileChunkReceivedAsync(string transferId, long offset, ReadOnlyMemory<byte> data)
    {
        if (!_incoming.TryGetValue(transferId, out var ctx))
            return;

        if (ctx.Stream.Position != offset)
            ctx.Stream.Seek(offset, SeekOrigin.Begin);

        await ctx.Stream.WriteAsync(data).ConfigureAwait(false);
        ctx.LastChunkUtc = DateTime.UtcNow;
        ctx.Item.TransferredBytes = Math.Max(ctx.Item.TransferredBytes, offset + data.Length);

        long nowMs = ctx.Stopwatch.ElapsedMilliseconds;
        double pct = ctx.Item.TotalBytes > 0 ? ctx.Item.TransferredBytes * 100.0 / ctx.Item.TotalBytes : 100;
        if (nowMs - ctx.LastReportMs >= 45 || pct - ctx.LastReportedPercent >= 2.0)
        {
            double dt = Math.Max((nowMs - ctx.LastReportMs) / 1000.0, 0.02);
            ctx.Item.BytesPerSecond = (ctx.Item.TransferredBytes - ctx.LastReportedBytes) / dt;
            ctx.Item.EtaSeconds = ctx.Item.BytesPerSecond > 1
                ? (ctx.Item.TotalBytes - ctx.Item.TransferredBytes) / ctx.Item.BytesPerSecond
                : 0;
            ctx.LastReportMs = nowMs;
            ctx.LastReportedBytes = ctx.Item.TransferredBytes;
            ctx.LastReportedPercent = pct;
            TransferUpdated?.Invoke(ctx.Item);
        }
    }

    private async Task FinalizeIncomingAsync(IncomingContext ctx, FileDonePayload done)
    {
        try
        {
            await ctx.Stream.FlushAsync().ConfigureAwait(false);
            ctx.Stream.Seek(0, SeekOrigin.Begin);

            byte[] hashBytes = await SHA256.HashDataAsync(ctx.Stream).ConfigureAwait(false);
            string actualSha = Convert.ToHexString(hashBytes);
            ctx.Dispose();

            if (!string.IsNullOrWhiteSpace(done.Sha256) &&
                !string.Equals(actualSha, done.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                ctx.Item.State = TransferState.Failed;
                ctx.Item.ErrorMessage = "SHA-256 verification failed";
                TransferUpdated?.Invoke(ctx.Item);
                await ctx.Session.SendControlAsync(FrameType.FileDoneAck, new FileDoneAckPayload
                {
                    TransferId = done.TransferId,
                    Verified = false,
                    ErrorMessage = "SHA-256 verification failed"
                }).ConfigureAwait(false);
                return;
            }

            string dest = PathSafetyHelper.ApplyDuplicatePolicy(ctx.TargetFinalPath, _settings.DuplicateFilePolicy);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Move(ctx.TempPartPath, dest, overwrite: true);

            ctx.Item.Sha256 = actualSha;
            ctx.Item.LocalPath = dest;
            ctx.Item.TransferredBytes = ctx.Item.TotalBytes;
            ctx.Item.State = TransferState.Completed;
            ctx.Item.CompletedUtc = DateTime.UtcNow;
            ctx.Item.EtaSeconds = 0;
            TransferUpdated?.Invoke(ctx.Item);

            await ctx.Session.SendControlAsync(FrameType.FileDoneAck, new FileDoneAckPayload
            {
                TransferId = done.TransferId,
                Verified = true
            }).ConfigureAwait(false);

            _log("XFER", $"Received {ctx.Item.RelativePath} -> {dest} (SHA-256 OK)");
        }
        catch (Exception ex)
        {
            ctx.Dispose();
            ctx.Item.State = TransferState.Failed;
            ctx.Item.ErrorMessage = ex.Message;
            TransferUpdated?.Invoke(ctx.Item);
            _log("XFER", $"Receive finalize failed for {ctx.Item.FileName}: {ex.Message}");
        }
    }

    public void FailActiveTransfersForPeer(string peerDeviceId, string reason)
    {
        foreach (var kv in _outgoing)
        {
            if (string.Equals(kv.Value.Item.PeerDeviceId, peerDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                kv.Value.Item.ErrorMessage = reason;
                kv.Value.OfferResponseTcs.TrySetException(new IOException(reason));
                kv.Value.DoneAckTcs.TrySetException(new IOException(reason));
            }
        }

        foreach (var kv in _incoming)
        {
            if (string.Equals(kv.Value.Item.PeerDeviceId, peerDeviceId, StringComparison.OrdinalIgnoreCase) &&
                _incoming.TryRemove(kv.Key, out var inCtx))
            {
                inCtx.Dispose();
                inCtx.Item.State = TransferState.Failed;
                inCtx.Item.ErrorMessage = reason;
                TransferUpdated?.Invoke(inCtx.Item);
            }
        }

        foreach (var kv in _paused)
        {
            if (string.Equals(kv.Value.Item.PeerDeviceId, peerDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                kv.Value.Item.ErrorMessage = reason;
                TransferUpdated?.Invoke(kv.Value.Item);
            }
        }
    }

    private void CheckStalledIncomingTransfers()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _incoming)
        {
            var ctx = kv.Value;
            if (!ctx.Session.IsAlive || (now - ctx.LastChunkUtc).TotalSeconds >= 12)
            {
                if (_incoming.TryRemove(kv.Key, out var removed))
                {
                    removed.Dispose();
                    removed.Item.State = TransferState.Failed;
                    removed.Item.ErrorMessage = !removed.Session.IsAlive ? "Peer disconnected" : "Receive timed out";
                    TransferUpdated?.Invoke(removed.Item);
                }
            }
        }
    }

    public void Dispose()
    {
        _stallWatchdogTimer.Dispose();
        foreach (var kv in _outgoing)
            kv.Value.Cts.Cancel();
        _outgoing.Clear();

        foreach (var kv in _incoming)
            kv.Value.Dispose();
        _incoming.Clear();
        _paused.Clear();
    }
}
