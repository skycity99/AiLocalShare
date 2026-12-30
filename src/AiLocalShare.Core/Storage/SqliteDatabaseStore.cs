using System.Text.Json;
using System.Text.Json.Serialization;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Models;
using Microsoft.Data.Sqlite;

namespace AiLocalShare.Core.Storage;

public sealed class SqliteDatabaseStore : IDisposable
{
    private static readonly JsonSerializerOptions LegacyJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _connectionString;
    private readonly object _dbLock = new();
    private bool _disposed;

    public string DatabasePath { get; }

    public SqliteDatabaseStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        DatabasePath = Path.Combine(dataDirectory, "ailocalshare.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
        MigrateLegacyJsonHistory(Path.Combine(dataDirectory, "history"));
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS peers (
                    device_id TEXT PRIMARY KEY,
                    display_name TEXT NOT NULL,
                    machine_name TEXT NOT NULL,
                    last_ip TEXT NOT NULL,
                    tcp_port INTEGER NOT NULL,
                    udp_port INTEGER NOT NULL,
                    last_seen_utc INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS messages (
                    id TEXT PRIMARY KEY,
                    peer_device_id TEXT NOT NULL,
                    is_outgoing INTEGER NOT NULL,
                    timestamp_utc INTEGER NOT NULL,
                    kind TEXT NOT NULL,
                    text TEXT NOT NULL,
                    delivery_state TEXT NOT NULL,
                    transfer_id TEXT,
                    batch_id TEXT,
                    file_name TEXT,
                    relative_path TEXT,
                    root_folder_name TEXT,
                    file_size INTEGER NOT NULL,
                    local_file_path TEXT,
                    transfer_state TEXT,
                    progress_percent REAL NOT NULL,
                    transfer_error TEXT,
                    is_recalled INTEGER NOT NULL DEFAULT 0,
                    recalled_utc INTEGER
                );

                CREATE TABLE IF NOT EXISTS pending_recalls (
                    message_id TEXT PRIMARY KEY,
                    peer_device_id TEXT NOT NULL,
                    transfer_id TEXT,
                    recalled_utc INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS message_reactions (
                    message_id TEXT NOT NULL,
                    reactor_device_id TEXT NOT NULL,
                    emoji TEXT NOT NULL,
                    updated_utc INTEGER NOT NULL,
                    PRIMARY KEY (message_id, reactor_device_id)
                );

                CREATE INDEX IF NOT EXISTS idx_message_reactions_msg
                    ON message_reactions(message_id);

                CREATE TABLE IF NOT EXISTS pending_reactions (
                    message_id TEXT NOT NULL,
                    peer_device_id TEXT NOT NULL,
                    reactor_device_id TEXT NOT NULL,
                    emoji TEXT,
                    updated_utc INTEGER NOT NULL,
                    PRIMARY KEY (message_id, reactor_device_id)
                );

                CREATE INDEX IF NOT EXISTS idx_messages_peer_time
                    ON messages(peer_device_id, timestamp_utc);

                CREATE INDEX IF NOT EXISTS idx_messages_transfer_id
                    ON messages(transfer_id);

                CREATE VIRTUAL TABLE IF NOT EXISTS messages_fts
                    USING fts5(id UNINDEXED, peer_device_id UNINDEXED, text, file_name);

                CREATE TABLE IF NOT EXISTS transfers (
                    transfer_id TEXT PRIMARY KEY,
                    batch_id TEXT,
                    peer_device_id TEXT NOT NULL,
                    peer_name TEXT NOT NULL,
                    is_outgoing INTEGER NOT NULL,
                    file_name TEXT NOT NULL,
                    relative_path TEXT NOT NULL,
                    root_folder_name TEXT,
                    total_bytes INTEGER NOT NULL,
                    transferred_bytes INTEGER NOT NULL,
                    sha256 TEXT,
                    local_path TEXT NOT NULL,
                    state TEXT NOT NULL,
                    error_message TEXT,
                    created_utc INTEGER NOT NULL,
                    completed_utc INTEGER,
                    is_image INTEGER NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_transfers_created
                    ON transfers(created_utc DESC);

                CREATE TABLE IF NOT EXISTS trusted_identities (
                    device_id TEXT PRIMARY KEY,
                    fingerprint TEXT NOT NULL,
                    identity_pub_spki TEXT NOT NULL,
                    is_verified INTEGER NOT NULL DEFAULT 0,
                    first_seen_utc INTEGER NOT NULL,
                    last_verified_utc INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS game_scores (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    game_kind TEXT NOT NULL,
                    board_width INTEGER NOT NULL,
                    mode TEXT NOT NULL,
                    score INTEGER NOT NULL,
                    lines INTEGER NOT NULL,
                    level INTEGER NOT NULL,
                    won INTEGER NOT NULL DEFAULT 0,
                    opponent_name TEXT,
                    played_utc INTEGER NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_game_scores_lookup
                    ON game_scores(game_kind, board_width, played_utc DESC);

                CREATE TABLE IF NOT EXISTS pending_edits (
                    message_id TEXT PRIMARY KEY,
                    peer_device_id TEXT NOT NULL,
                    new_text TEXT NOT NULL,
                    edited_utc INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS pending_pins (
                    message_id TEXT PRIMARY KEY,
                    peer_device_id TEXT NOT NULL,
                    is_pinned INTEGER NOT NULL,
                    pinned_utc INTEGER NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
            EnsureMessageRecallColumns(conn);
        }
    }

    private static void EnsureMessageRecallColumns(SqliteConnection conn)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = conn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(messages);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
                existing.Add(reader.GetString(1));
        }

        void EnsureColumn(string name, string sqlType)
        {
            if (existing.Contains(name)) return;
            using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE messages ADD COLUMN {name} {sqlType};";
            alter.ExecuteNonQuery();
        }

        EnsureColumn("is_recalled", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("recalled_utc", "INTEGER");
        EnsureColumn("edited_utc", "INTEGER");
        EnsureColumn("is_pinned", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("pinned_utc", "INTEGER");
        EnsureColumn("reply_to_message_id", "TEXT");
        EnsureColumn("reply_to_sender_name", "TEXT");
        EnsureColumn("reply_to_preview", "TEXT");
        EnsureColumn("reply_to_timestamp_utc", "INTEGER");
        EnsureColumn("reply_to_kind", "TEXT");
        EnsureColumn("voice_duration_sec", "REAL");
        EnsureColumn("voice_waveform_json", "TEXT");
    }

    public void UpsertPeer(PeerInfo peer)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO peers (device_id, display_name, machine_name, last_ip, tcp_port, udp_port, last_seen_utc)
                VALUES ($id, $dn, $mn, $ip, $tcp, $udp, $seen)
                ON CONFLICT(device_id) DO UPDATE SET
                    display_name = excluded.display_name,
                    machine_name = excluded.machine_name,
                    last_ip = excluded.last_ip,
                    tcp_port = excluded.tcp_port,
                    udp_port = excluded.udp_port,
                    last_seen_utc = excluded.last_seen_utc;
                """;
            cmd.Parameters.AddWithValue("$id", peer.DeviceId);
            cmd.Parameters.AddWithValue("$dn", peer.DisplayName);
            cmd.Parameters.AddWithValue("$mn", peer.MachineName);
            cmd.Parameters.AddWithValue("$ip", peer.IpAddress);
            cmd.Parameters.AddWithValue("$tcp", peer.TcpPort);
            cmd.Parameters.AddWithValue("$udp", peer.UdpTransportPort);
            cmd.Parameters.AddWithValue("$seen", new DateTimeOffset(peer.LastSeenUtc).ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
        }
    }

    public void DeletePeer(string deviceId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM peers WHERE device_id = $id;";
            cmd.Parameters.AddWithValue("$id", deviceId);
            cmd.ExecuteNonQuery();
        }
    }

    public List<PeerInfo> LoadCachedPeers()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT device_id, display_name, machine_name, last_ip, tcp_port, udp_port, last_seen_utc FROM peers;";
            var list = new List<PeerInfo>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PeerInfo
                {
                    DeviceId = reader.GetString(0),
                    DisplayName = reader.GetString(1),
                    MachineName = reader.GetString(2),
                    IpAddress = reader.GetString(3),
                    TcpPort = reader.GetInt32(4),
                    UdpTransportPort = reader.GetInt32(5),
                    LastSeenUtc = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)).UtcDateTime,
                    IsOnline = false
                });
            }
            return list;
        }
    }

    public void UpsertMessage(ChatMessage msg)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            UpsertMessageInternal(conn, tx, msg);
            tx.Commit();
        }
    }

    private static void UpsertMessageInternal(SqliteConnection conn, SqliteTransaction tx, ChatMessage msg)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO messages (
                id, peer_device_id, is_outgoing, timestamp_utc, kind, text, delivery_state,
                transfer_id, batch_id, file_name, relative_path, root_folder_name,
                file_size, local_file_path, transfer_state, progress_percent, transfer_error,
                is_recalled, recalled_utc,
                edited_utc, is_pinned, pinned_utc,
                reply_to_message_id, reply_to_sender_name, reply_to_preview, reply_to_timestamp_utc, reply_to_kind,
                voice_duration_sec, voice_waveform_json)
            VALUES (
                $id, $peer, $out, $ts, $kind, $text, $deliv,
                $tid, $bid, $fn, $rel, $root,
                $size, $path, $tstate, $prog, $err,
                $recalled, $recalled_utc,
                $edited_utc, $is_pinned, $pinned_utc,
                $r_id, $r_sender, $r_prev, $r_ts, $r_kind,
                $v_dur, $v_wave)
            ON CONFLICT(id) DO UPDATE SET
                text = excluded.text,
                delivery_state = excluded.delivery_state,
                file_name = excluded.file_name,
                relative_path = excluded.relative_path,
                root_folder_name = excluded.root_folder_name,
                local_file_path = excluded.local_file_path,
                transfer_state = excluded.transfer_state,
                progress_percent = excluded.progress_percent,
                transfer_error = excluded.transfer_error,
                is_recalled = excluded.is_recalled,
                recalled_utc = excluded.recalled_utc,
                edited_utc = excluded.edited_utc,
                is_pinned = excluded.is_pinned,
                pinned_utc = excluded.pinned_utc,
                reply_to_message_id = excluded.reply_to_message_id,
                reply_to_sender_name = excluded.reply_to_sender_name,
                reply_to_preview = excluded.reply_to_preview,
                reply_to_timestamp_utc = excluded.reply_to_timestamp_utc,
                reply_to_kind = excluded.reply_to_kind,
                voice_duration_sec = excluded.voice_duration_sec,
                voice_waveform_json = excluded.voice_waveform_json;
            """;

        cmd.Parameters.AddWithValue("$id", msg.Id);
        cmd.Parameters.AddWithValue("$peer", msg.PeerDeviceId);
        cmd.Parameters.AddWithValue("$out", msg.IsOutgoing ? 1 : 0);
        cmd.Parameters.AddWithValue("$ts", new DateTimeOffset(msg.TimestampUtc).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$kind", msg.Kind.ToString());
        cmd.Parameters.AddWithValue("$text", msg.Text);
        cmd.Parameters.AddWithValue("$deliv", msg.DeliveryState.ToString());
        cmd.Parameters.AddWithValue("$tid", (object?)msg.TransferId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bid", (object?)msg.BatchId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fn", (object?)msg.FileName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rel", (object?)msg.RelativePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$root", (object?)msg.RootFolderName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$size", msg.FileSize);
        cmd.Parameters.AddWithValue("$path", (object?)msg.LocalFilePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tstate", msg.TransferState?.ToString() ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$prog", msg.ProgressPercent);
        cmd.Parameters.AddWithValue("$err", (object?)msg.TransferError ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$recalled", msg.IsRecalled ? 1 : 0);
        cmd.Parameters.AddWithValue("$recalled_utc", msg.RecalledUtc.HasValue
            ? new DateTimeOffset(msg.RecalledUtc.Value).ToUnixTimeMilliseconds()
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$edited_utc", msg.EditedUtc.HasValue
            ? new DateTimeOffset(msg.EditedUtc.Value).ToUnixTimeMilliseconds()
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$is_pinned", msg.IsPinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$pinned_utc", msg.PinnedUtc.HasValue
            ? new DateTimeOffset(msg.PinnedUtc.Value).ToUnixTimeMilliseconds()
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$r_id", (object?)msg.ReplyToMessageId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$r_sender", (object?)msg.ReplyToSenderName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$r_prev", (object?)msg.ReplyToPreview ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$r_ts", msg.ReplyToTimestampUtc.HasValue
            ? new DateTimeOffset(msg.ReplyToTimestampUtc.Value).ToUnixTimeMilliseconds()
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$r_kind", msg.ReplyToKind?.ToString() ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$v_dur", (object?)msg.VoiceDurationSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$v_wave", (object?)msg.VoiceWaveformJson ?? DBNull.Value);
        cmd.ExecuteNonQuery();

        using var ftsDel = conn.CreateCommand();
        ftsDel.Transaction = tx;
        ftsDel.CommandText = "DELETE FROM messages_fts WHERE id = $id;";
        ftsDel.Parameters.AddWithValue("$id", msg.Id);
        ftsDel.ExecuteNonQuery();

        if (!msg.IsRecalled)
        {
            using var ftsIns = conn.CreateCommand();
            ftsIns.Transaction = tx;
            ftsIns.CommandText = "INSERT INTO messages_fts (id, peer_device_id, text, file_name) VALUES ($id, $peer, $text, $fn);";
            ftsIns.Parameters.AddWithValue("$id", msg.Id);
            ftsIns.Parameters.AddWithValue("$peer", msg.PeerDeviceId);
            ftsIns.Parameters.AddWithValue("$text", msg.Text);
            ftsIns.Parameters.AddWithValue("$fn", msg.FileName ?? string.Empty);
            ftsIns.ExecuteNonQuery();
        }
    }

    public void DeleteMessage(string messageId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (string sql in new[]
            {
                "DELETE FROM messages WHERE id = $id;",
                "DELETE FROM messages_fts WHERE id = $id;",
                "DELETE FROM pending_recalls WHERE message_id = $id;",
                "DELETE FROM pending_edits WHERE message_id = $id;",
                "DELETE FROM pending_pins WHERE message_id = $id;",
                "DELETE FROM message_reactions WHERE message_id = $id;",
                "DELETE FROM pending_reactions WHERE message_id = $id;"
            })
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$id", messageId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void EnqueuePendingRecall(string messageId, string peerDeviceId, string? transferId, DateTime recalledUtc)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO pending_recalls (message_id, peer_device_id, transfer_id, recalled_utc)
                VALUES ($mid, $peer, $tid, $ts)
                ON CONFLICT(message_id) DO UPDATE SET
                    peer_device_id = excluded.peer_device_id,
                    transfer_id = excluded.transfer_id,
                    recalled_utc = excluded.recalled_utc;
                """;
            cmd.Parameters.AddWithValue("$mid", messageId);
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            cmd.Parameters.AddWithValue("$tid", (object?)transferId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ts", new DateTimeOffset(recalledUtc).ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
        }
    }

    public List<(string MessageId, string? TransferId, DateTime RecalledUtc)> GetPendingRecalls(string peerDeviceId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT message_id, transfer_id, recalled_utc FROM pending_recalls WHERE peer_device_id = $peer ORDER BY recalled_utc ASC;";
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            var list = new List<(string, string?, DateTime)>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add((
                    r.GetString(0),
                    r.IsDBNull(1) ? null : r.GetString(1),
                    DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)).UtcDateTime));
            }
            return list;
        }
    }

    public void RemovePendingRecall(string messageId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM pending_recalls WHERE message_id = $mid;";
            cmd.Parameters.AddWithValue("$mid", messageId);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpsertReaction(string messageId, string reactorDeviceId, string? emoji, DateTime updatedUtc)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            if (string.IsNullOrWhiteSpace(emoji))
            {
                cmd.CommandText = "DELETE FROM message_reactions WHERE message_id = $mid AND reactor_device_id = $rid;";
                cmd.Parameters.AddWithValue("$mid", messageId);
                cmd.Parameters.AddWithValue("$rid", reactorDeviceId);
            }
            else
            {
                cmd.CommandText = """
                    INSERT INTO message_reactions (message_id, reactor_device_id, emoji, updated_utc)
                    VALUES ($mid, $rid, $emoji, $ts)
                    ON CONFLICT(message_id, reactor_device_id) DO UPDATE SET
                        emoji = excluded.emoji,
                        updated_utc = excluded.updated_utc
                    WHERE excluded.updated_utc >= message_reactions.updated_utc;
                    """;
                cmd.Parameters.AddWithValue("$mid", messageId);
                cmd.Parameters.AddWithValue("$rid", reactorDeviceId);
                cmd.Parameters.AddWithValue("$emoji", emoji);
                cmd.Parameters.AddWithValue("$ts", new DateTimeOffset(updatedUtc).ToUnixTimeMilliseconds());
            }
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteReactionsForMessage(string messageId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (string sql in new[]
            {
                "DELETE FROM message_reactions WHERE message_id = $mid;",
                "DELETE FROM pending_reactions WHERE message_id = $mid;"
            })
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$mid", messageId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void EnqueuePendingReaction(string messageId, string peerDeviceId, string reactorDeviceId, string? emoji, DateTime updatedUtc)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO pending_reactions (message_id, peer_device_id, reactor_device_id, emoji, updated_utc)
                VALUES ($mid, $peer, $rid, $emoji, $ts)
                ON CONFLICT(message_id, reactor_device_id) DO UPDATE SET
                    peer_device_id = excluded.peer_device_id,
                    emoji = excluded.emoji,
                    updated_utc = excluded.updated_utc
                WHERE excluded.updated_utc >= pending_reactions.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$mid", messageId);
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            cmd.Parameters.AddWithValue("$rid", reactorDeviceId);
            cmd.Parameters.AddWithValue("$emoji", string.IsNullOrWhiteSpace(emoji) ? DBNull.Value : emoji);
            cmd.Parameters.AddWithValue("$ts", new DateTimeOffset(updatedUtc).ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
        }
    }

    public List<(string MessageId, string ReactorDeviceId, string? Emoji, DateTime UpdatedUtc)> GetPendingReactions(string peerDeviceId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT message_id, reactor_device_id, emoji, updated_utc FROM pending_reactions WHERE peer_device_id = $peer ORDER BY updated_utc ASC;";
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            var list = new List<(string, string, string?, DateTime)>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add((
                    r.GetString(0),
                    r.GetString(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)).UtcDateTime));
            }
            return list;
        }
    }

    public void RemovePendingReaction(string messageId, string reactorDeviceId, long ackedUnixMs)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM pending_reactions WHERE message_id = $mid AND reactor_device_id = $rid AND updated_utc <= $ts;";
            cmd.Parameters.AddWithValue("$mid", messageId);
            cmd.Parameters.AddWithValue("$rid", reactorDeviceId);
            cmd.Parameters.AddWithValue("$ts", ackedUnixMs);
            cmd.ExecuteNonQuery();
        }
    }

    public void MigratePendingPeerId(string oldPeerId, string newPeerId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (string table in new[] { "pending_recalls", "pending_reactions", "pending_edits", "pending_pins" })
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"UPDATE {table} SET peer_device_id = $newId WHERE peer_device_id = $oldId;";
                cmd.Parameters.AddWithValue("$newId", newPeerId);
                cmd.Parameters.AddWithValue("$oldId", oldPeerId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void EnqueuePendingEdit(string messageId, string peerDeviceId, string newText, DateTime editedUtc)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO pending_edits (message_id, peer_device_id, new_text, edited_utc)
                VALUES ($mid, $peer, $txt, $ts)
                ON CONFLICT(message_id) DO UPDATE SET
                    peer_device_id = excluded.peer_device_id,
                    new_text = excluded.new_text,
                    edited_utc = excluded.edited_utc
                WHERE excluded.edited_utc >= pending_edits.edited_utc;
                """;
            cmd.Parameters.AddWithValue("$mid", messageId);
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            cmd.Parameters.AddWithValue("$txt", newText);
            cmd.Parameters.AddWithValue("$ts", new DateTimeOffset(editedUtc).ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
        }
    }

    public List<(string MessageId, string NewText, DateTime EditedUtc)> GetPendingEdits(string peerDeviceId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT message_id, new_text, edited_utc FROM pending_edits WHERE peer_device_id = $peer ORDER BY edited_utc ASC;";
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            var list = new List<(string, string, DateTime)>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add((r.GetString(0), r.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)).UtcDateTime));
            return list;
        }
    }

    public void RemovePendingEdit(string messageId, long ackedUnixMs)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM pending_edits WHERE message_id = $mid AND edited_utc <= $ts;";
            cmd.Parameters.AddWithValue("$mid", messageId);
            cmd.Parameters.AddWithValue("$ts", ackedUnixMs);
            cmd.ExecuteNonQuery();
        }
    }

    public void EnqueuePendingPin(string messageId, string peerDeviceId, bool isPinned, DateTime pinnedUtc)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO pending_pins (message_id, peer_device_id, is_pinned, pinned_utc)
                VALUES ($mid, $peer, $pin, $ts)
                ON CONFLICT(message_id) DO UPDATE SET
                    peer_device_id = excluded.peer_device_id,
                    is_pinned = excluded.is_pinned,
                    pinned_utc = excluded.pinned_utc
                WHERE excluded.pinned_utc >= pending_pins.pinned_utc;
                """;
            cmd.Parameters.AddWithValue("$mid", messageId);
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            cmd.Parameters.AddWithValue("$pin", isPinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$ts", new DateTimeOffset(pinnedUtc).ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
        }
    }

    public List<(string MessageId, bool IsPinned, DateTime PinnedUtc)> GetPendingPins(string peerDeviceId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT message_id, is_pinned, pinned_utc FROM pending_pins WHERE peer_device_id = $peer ORDER BY pinned_utc ASC;";
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            var list = new List<(string, bool, DateTime)>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add((r.GetString(0), r.GetInt32(1) != 0, DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)).UtcDateTime));
            return list;
        }
    }

    public void RemovePendingPin(string messageId, long ackedUnixMs)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM pending_pins WHERE message_id = $mid AND pinned_utc <= $ts;";
            cmd.Parameters.AddWithValue("$mid", messageId);
            cmd.Parameters.AddWithValue("$ts", ackedUnixMs);
            cmd.ExecuteNonQuery();
        }
    }

    public void RemovePendingEditAndPin(string messageId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (string table in new[] { "pending_edits", "pending_pins" })
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"DELETE FROM {table} WHERE message_id = $mid;";
                cmd.Parameters.AddWithValue("$mid", messageId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void UpdateMessageDelivery(string messageId, MessageDeliveryState state)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET delivery_state = $state WHERE id = $id;";
            cmd.Parameters.AddWithValue("$state", state.ToString());
            cmd.Parameters.AddWithValue("$id", messageId);
            cmd.ExecuteNonQuery();
        }
    }

    public List<ChatMessage> LoadMessages(string peerDeviceId, int limit = 250)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, peer_device_id, is_outgoing, timestamp_utc, kind, text, delivery_state,
                       transfer_id, batch_id, file_name, relative_path, root_folder_name,
                       file_size, local_file_path, transfer_state, progress_percent, transfer_error,
                       is_recalled, recalled_utc,
                       edited_utc, is_pinned, pinned_utc,
                       reply_to_message_id, reply_to_sender_name, reply_to_preview, reply_to_timestamp_utc, reply_to_kind,
                       voice_duration_sec, voice_waveform_json
                FROM (
                    SELECT * FROM messages
                    WHERE peer_device_id = $peer
                    ORDER BY timestamp_utc DESC
                    LIMIT $limit
                ) sub
                ORDER BY timestamp_utc ASC;
                """;
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            cmd.Parameters.AddWithValue("$limit", limit);
            var messages = ReadMessages(cmd);
            AttachReactions(conn, messages);
            return messages;
        }
    }

    public List<ChatMessage> SearchMessages(string peerDeviceId, string query, int limit = 250)
    {
        string trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return LoadMessages(peerDeviceId, limit);

        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            // Combine LIKE substring matching (great for CJK/symbols) ordered chronologically
            cmd.CommandText = """
                SELECT id, peer_device_id, is_outgoing, timestamp_utc, kind, text, delivery_state,
                       transfer_id, batch_id, file_name, relative_path, root_folder_name,
                       file_size, local_file_path, transfer_state, progress_percent, transfer_error,
                       is_recalled, recalled_utc,
                       edited_utc, is_pinned, pinned_utc,
                       reply_to_message_id, reply_to_sender_name, reply_to_preview, reply_to_timestamp_utc, reply_to_kind,
                       voice_duration_sec, voice_waveform_json
                FROM messages
                WHERE peer_device_id = $peer
                  AND is_recalled = 0
                  AND (text LIKE $pat OR COALESCE(file_name, '') LIKE $pat OR COALESCE(relative_path, '') LIKE $pat)
                ORDER BY timestamp_utc ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$peer", peerDeviceId);
            cmd.Parameters.AddWithValue("$pat", $"%{trimmed}%");
            cmd.Parameters.AddWithValue("$limit", limit);
            var messages = ReadMessages(cmd);
            AttachReactions(conn, messages);
            return messages;
        }
    }

    public List<ChatMessage> SearchAllPeersFts(string keyword, int limit = 100)
    {
        string trimmed = keyword.Trim();
        if (string.IsNullOrEmpty(trimmed)) return [];

        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            string safePhrase = $"\"{trimmed.Replace("\"", "\"\"")}\"";
            cmd.CommandText = """
                SELECT m.id, m.peer_device_id, m.is_outgoing, m.timestamp_utc, m.kind, m.text, m.delivery_state,
                       m.transfer_id, m.batch_id, m.file_name, m.relative_path, m.root_folder_name,
                       m.file_size, m.local_file_path, m.transfer_state, m.progress_percent, m.transfer_error,
                       m.is_recalled, m.recalled_utc,
                       m.edited_utc, m.is_pinned, m.pinned_utc,
                       m.reply_to_message_id, m.reply_to_sender_name, m.reply_to_preview, m.reply_to_timestamp_utc, m.reply_to_kind,
                       m.voice_duration_sec, m.voice_waveform_json
                FROM messages m
                INNER JOIN messages_fts f ON m.id = f.id
                WHERE messages_fts MATCH $q
                ORDER BY m.timestamp_utc DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$q", safePhrase);
            cmd.Parameters.AddWithValue("$limit", limit);
            try
            {
                return ReadMessages(cmd);
            }
            catch
            {
                return [];
            }
        }
    }

    public void ClearPeerMessages(string peerDeviceId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using (var c1 = conn.CreateCommand())
            {
                c1.Transaction = tx;
                c1.CommandText = "DELETE FROM message_reactions WHERE message_id IN (SELECT id FROM messages WHERE peer_device_id = $peer);";
                c1.Parameters.AddWithValue("$peer", peerDeviceId);
                c1.ExecuteNonQuery();
            }
            using (var c2 = conn.CreateCommand())
            {
                c2.Transaction = tx;
                c2.CommandText = "DELETE FROM pending_reactions WHERE peer_device_id = $peer;";
                c2.Parameters.AddWithValue("$peer", peerDeviceId);
                c2.ExecuteNonQuery();
            }
            foreach (string pendingTable in new[] { "pending_recalls", "pending_edits", "pending_pins" })
            {
                using var cp = conn.CreateCommand();
                cp.Transaction = tx;
                cp.CommandText = $"DELETE FROM {pendingTable} WHERE peer_device_id = $peer;";
                cp.Parameters.AddWithValue("$peer", peerDeviceId);
                cp.ExecuteNonQuery();
            }
            using (var c3 = conn.CreateCommand())
            {
                c3.Transaction = tx;
                c3.CommandText = "DELETE FROM messages WHERE peer_device_id = $peer;";
                c3.Parameters.AddWithValue("$peer", peerDeviceId);
                c3.ExecuteNonQuery();
            }
            using (var c4 = conn.CreateCommand())
            {
                c4.Transaction = tx;
                c4.CommandText = "DELETE FROM messages_fts WHERE peer_device_id = $peer;";
                c4.Parameters.AddWithValue("$peer", peerDeviceId);
                c4.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void UpsertTransfer(FileTransferItem item)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO transfers (
                    transfer_id, batch_id, peer_device_id, peer_name, is_outgoing,
                    file_name, relative_path, root_folder_name, total_bytes, transferred_bytes,
                    sha256, local_path, state, error_message, created_utc, completed_utc, is_image)
                VALUES (
                    $id, $bid, $peer, $pname, $out,
                    $fn, $rel, $root, $tot, $txb,
                    $sha, $path, $state, $err, $created, $comp, $img)
                ON CONFLICT(transfer_id) DO UPDATE SET
                    transferred_bytes = excluded.transferred_bytes,
                    sha256 = excluded.sha256,
                    local_path = excluded.local_path,
                    state = excluded.state,
                    error_message = excluded.error_message,
                    completed_utc = excluded.completed_utc;
                """;
            cmd.Parameters.AddWithValue("$id", item.TransferId);
            cmd.Parameters.AddWithValue("$bid", (object?)item.BatchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$peer", item.PeerDeviceId);
            cmd.Parameters.AddWithValue("$pname", item.PeerName);
            cmd.Parameters.AddWithValue("$out", item.IsOutgoing ? 1 : 0);
            cmd.Parameters.AddWithValue("$fn", item.FileName);
            cmd.Parameters.AddWithValue("$rel", item.RelativePath);
            cmd.Parameters.AddWithValue("$root", (object?)item.RootFolderName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tot", item.TotalBytes);
            cmd.Parameters.AddWithValue("$txb", item.TransferredBytes);
            cmd.Parameters.AddWithValue("$sha", (object?)item.Sha256 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$path", item.LocalPath);
            cmd.Parameters.AddWithValue("$state", item.State.ToString());
            cmd.Parameters.AddWithValue("$err", (object?)item.ErrorMessage ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$created", new DateTimeOffset(item.CreatedUtc).ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$comp", item.CompletedUtc.HasValue
                ? new DateTimeOffset(item.CompletedUtc.Value).ToUnixTimeMilliseconds()
                : DBNull.Value);
            cmd.Parameters.AddWithValue("$img", item.IsImage ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    public List<FileTransferItem> LoadRecentTransfers(int limit = 200)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT transfer_id, batch_id, peer_device_id, peer_name, is_outgoing,
                       file_name, relative_path, root_folder_name, total_bytes, transferred_bytes,
                       sha256, local_path, state, error_message, created_utc, completed_utc, is_image
                FROM transfers
                ORDER BY created_utc DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);
            var list = new List<FileTransferItem>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                _ = Enum.TryParse<TransferState>(r.GetString(12), out var state);
                list.Add(new FileTransferItem
                {
                    TransferId = r.GetString(0),
                    BatchId = r.IsDBNull(1) ? null : r.GetString(1),
                    PeerDeviceId = r.GetString(2),
                    PeerName = r.GetString(3),
                    IsOutgoing = r.GetInt32(4) == 1,
                    FileName = r.GetString(5),
                    RelativePath = r.GetString(6),
                    RootFolderName = r.IsDBNull(7) ? null : r.GetString(7),
                    TotalBytes = r.GetInt64(8),
                    TransferredBytes = r.GetInt64(9),
                    Sha256 = r.IsDBNull(10) ? null : r.GetString(10),
                    LocalPath = r.GetString(11),
                    State = state,
                    ErrorMessage = r.IsDBNull(13) ? null : r.GetString(13),
                    CreatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(14)).UtcDateTime,
                    CompletedUtc = r.IsDBNull(15) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(15)).UtcDateTime,
                    IsImage = r.GetInt32(16) == 1
                });
            }
            return list;
        }
    }

    public int DeleteTransfer(string transferId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM transfers WHERE transfer_id = $id;";
            cmd.Parameters.AddWithValue("$id", transferId);
            return cmd.ExecuteNonQuery();
        }
    }

    public int DeleteFinishedTransfers()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM transfers
                WHERE state IN ('Completed', 'Failed', 'Cancelled');
                """;
            return cmd.ExecuteNonQuery();
        }
    }

    private void MigrateLegacyJsonHistory(string legacyHistoryDir)
    {
        if (!Directory.Exists(legacyHistoryDir)) return;
        string marker = Path.Combine(legacyHistoryDir, ".migrated_to_sqlite");
        if (File.Exists(marker)) return;

        var files = Directory.GetFiles(legacyHistoryDir, "*.json");
        if (files.Length == 0)
        {
            File.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
            return;
        }

        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (string file in files)
            {
                try
                {
                    string json = File.ReadAllText(file);
                    var msgs = JsonSerializer.Deserialize<List<ChatMessage>>(json, LegacyJsonOptions);
                    if (msgs is null) continue;
                    foreach (var m in msgs)
                        UpsertMessageInternal(conn, tx, m);
                }
                catch
                {
                    // Skip malformed legacy files
                }
            }
            tx.Commit();
            File.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
        }
    }

    private static void AttachReactions(SqliteConnection conn, List<ChatMessage> messages)
    {
        if (messages.Count == 0) return;
        var map = messages.ToDictionary(m => m.Id, m => m, StringComparer.Ordinal);
        using var cmd = conn.CreateCommand();
        var placeholders = new List<string>(messages.Count);
        for (int i = 0; i < messages.Count; i++)
        {
            string p = $"$m{i}";
            placeholders.Add(p);
            cmd.Parameters.AddWithValue(p, messages[i].Id);
        }
        cmd.CommandText = $"""
            SELECT message_id, reactor_device_id, emoji, updated_utc
            FROM message_reactions
            WHERE message_id IN ({string.Join(",", placeholders)})
            ORDER BY updated_utc ASC;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string mid = r.GetString(0);
            if (!map.TryGetValue(mid, out var msg)) continue;
            msg.Reactions.Add(new MessageReaction
            {
                ReactorDeviceId = r.GetString(1),
                Emoji = r.GetString(2),
                UpdatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)).UtcDateTime
            });
        }
    }

    private static List<ChatMessage> ReadMessages(SqliteCommand cmd)
    {
        var list = new List<ChatMessage>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            _ = Enum.TryParse<ChatMessageKind>(r.GetString(4), out var kind);
            _ = Enum.TryParse<MessageDeliveryState>(r.GetString(6), out var deliv);
            TransferState? tstate = r.IsDBNull(14)
                ? null
                : Enum.TryParse<TransferState>(r.GetString(14), out var parsed) ? parsed : null;

            list.Add(new ChatMessage
            {
                Id = r.GetString(0),
                PeerDeviceId = r.GetString(1),
                IsOutgoing = r.GetInt32(2) == 1,
                TimestampUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)).UtcDateTime,
                Kind = kind,
                Text = r.GetString(5),
                DeliveryState = deliv,
                TransferId = r.IsDBNull(7) ? null : r.GetString(7),
                BatchId = r.IsDBNull(8) ? null : r.GetString(8),
                FileName = r.IsDBNull(9) ? null : r.GetString(9),
                RelativePath = r.IsDBNull(10) ? null : r.GetString(10),
                RootFolderName = r.IsDBNull(11) ? null : r.GetString(11),
                FileSize = r.GetInt64(12),
                LocalFilePath = r.IsDBNull(13) ? null : r.GetString(13),
                TransferState = tstate,
                ProgressPercent = r.GetDouble(15),
                TransferError = r.IsDBNull(16) ? null : r.GetString(16),
                IsRecalled = !r.IsDBNull(17) && r.GetInt32(17) == 1,
                RecalledUtc = r.IsDBNull(18) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(18)).UtcDateTime,
                EditedUtc = r.IsDBNull(19) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(19)).UtcDateTime,
                IsPinned = !r.IsDBNull(20) && r.GetInt32(20) == 1,
                PinnedUtc = r.IsDBNull(21) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(21)).UtcDateTime,
                ReplyToMessageId = r.IsDBNull(22) ? null : r.GetString(22),
                ReplyToSenderName = r.IsDBNull(23) ? null : r.GetString(23),
                ReplyToPreview = r.IsDBNull(24) ? null : r.GetString(24),
                ReplyToTimestampUtc = r.IsDBNull(25) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(25)).UtcDateTime,
                ReplyToKind = r.IsDBNull(26) ? null : Enum.TryParse<ChatMessageKind>(r.GetString(26), out var rk) ? rk : null,
                VoiceDurationSeconds = r.IsDBNull(27) ? null : r.GetDouble(27),
                VoiceWaveformJson = r.IsDBNull(28) ? null : r.GetString(28)
            });
        }
        return list;
    }

    public sealed record TrustedIdentityRecord(
        string DeviceId,
        string Fingerprint,
        string IdentityPubSpkiBase64,
        bool IsVerified,
        DateTime FirstSeenUtc,
        DateTime LastVerifiedUtc);

    public TrustedIdentityRecord? GetTrustedIdentity(string deviceId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT device_id, fingerprint, identity_pub_spki, is_verified, first_seen_utc, last_verified_utc
                FROM trusted_identities
                WHERE device_id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", deviceId);
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                return null;

            return new TrustedIdentityRecord(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetInt32(3) != 0,
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)).UtcDateTime,
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5)).UtcDateTime);
        }
    }

    public void UpsertTrustedIdentity(string deviceId, string fingerprint, string identityPubSpkiBase64, bool isVerified)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO trusted_identities (device_id, fingerprint, identity_pub_spki, is_verified, first_seen_utc, last_verified_utc)
                VALUES ($id, $fp, $pub, $ver, $now, $now)
                ON CONFLICT(device_id) DO UPDATE SET
                    fingerprint = excluded.fingerprint,
                    identity_pub_spki = excluded.identity_pub_spki,
                    is_verified = excluded.is_verified,
                    last_verified_utc = excluded.last_verified_utc;
                """;
            cmd.Parameters.AddWithValue("$id", deviceId);
            cmd.Parameters.AddWithValue("$fp", fingerprint);
            cmd.Parameters.AddWithValue("$pub", identityPubSpkiBase64);
            cmd.Parameters.AddWithValue("$ver", isVerified ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", nowMs);
            cmd.ExecuteNonQuery();
        }
    }

    public void RemoveTrustedIdentity(string deviceId)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM trusted_identities WHERE device_id = $id;";
            cmd.Parameters.AddWithValue("$id", deviceId);
            cmd.ExecuteNonQuery();
        }
    }

    public void RecordGameScore(string gameKind, int boardWidth, string mode, int score, int lines, int level, bool won, string? opponentName)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO game_scores (game_kind, board_width, mode, score, lines, level, won, opponent_name, played_utc)
                VALUES ($kind, $w, $mode, $score, $lines, $level, $won, $opp, $now);
                """;
            cmd.Parameters.AddWithValue("$kind", gameKind);
            cmd.Parameters.AddWithValue("$w", boardWidth);
            cmd.Parameters.AddWithValue("$mode", mode);
            cmd.Parameters.AddWithValue("$score", score);
            cmd.Parameters.AddWithValue("$lines", lines);
            cmd.Parameters.AddWithValue("$level", level);
            cmd.Parameters.AddWithValue("$won", won ? 1 : 0);
            cmd.Parameters.AddWithValue("$opp", (object?)opponentName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", nowMs);
            cmd.ExecuteNonQuery();
        }
    }

    public GameStatsSummary GetGameStats(string gameKind, int boardWidth)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT
                    COALESCE(MAX(CASE WHEN mode = 'Solo' THEN score ELSE 0 END), 0),
                    COALESCE(MAX(CASE WHEN mode = 'Solo' THEN lines ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN mode = 'Pvp' AND won = 1 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN mode = 'Pvp' AND won = 0 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN mode LIKE 'Ai%' AND won = 1 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN mode LIKE 'Ai%' AND won = 0 THEN 1 ELSE 0 END), 0)
                FROM game_scores
                WHERE game_kind = $kind AND board_width = $w;
                """;
            cmd.Parameters.AddWithValue("$kind", gameKind);
            cmd.Parameters.AddWithValue("$w", boardWidth);
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                return new GameStatsSummary(0, 0, 0, 0, 0, 0);
            return new GameStatsSummary(
                r.GetInt32(0),
                r.GetInt32(1),
                r.GetInt32(2),
                r.GetInt32(3),
                r.GetInt32(4),
                r.GetInt32(5));
        }
    }

    public List<GameScoreRecord> GetRecentGameScores(string gameKind, int boardWidth, int limit = 10)
    {
        var list = new List<GameScoreRecord>();
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, game_kind, board_width, mode, score, lines, level, won, opponent_name, played_utc
                FROM game_scores
                WHERE game_kind = $kind AND board_width = $w
                ORDER BY played_utc DESC
                LIMIT $lim;
                """;
            cmd.Parameters.AddWithValue("$kind", gameKind);
            cmd.Parameters.AddWithValue("$w", boardWidth);
            cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 100));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GameScoreRecord(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetInt32(2),
                    r.GetString(3),
                    r.GetInt32(4),
                    r.GetInt32(5),
                    r.GetInt32(6),
                    r.GetInt32(7) != 0,
                    r.IsDBNull(8) ? null : r.GetString(8),
                    DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(9)).UtcDateTime));
            }
        }
        return list;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SqliteConnection.ClearAllPools();
    }
}
