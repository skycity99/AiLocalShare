using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Storage;

public sealed class ChatHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _historyDir;
    private readonly ConcurrentDictionary<string, object> _peerLocks = new(StringComparer.OrdinalIgnoreCase);

    public ChatHistoryStore(string dataDirectory)
    {
        _historyDir = Path.Combine(dataDirectory, "history");
        Directory.CreateDirectory(_historyDir);
    }

    public List<ChatMessage> LoadMessages(string peerDeviceId)
    {
        string path = GetHistoryPath(peerDeviceId);
        var gate = _peerLocks.GetOrAdd(peerDeviceId, _ => new object());

        lock (gate)
        {
            if (!File.Exists(path))
                return [];

            try
            {
                string json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<List<ChatMessage>>(json, JsonOptions) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public void SaveMessages(string peerDeviceId, IReadOnlyList<ChatMessage> messages)
    {
        string path = GetHistoryPath(peerDeviceId);
        var gate = _peerLocks.GetOrAdd(peerDeviceId, _ => new object());

        lock (gate)
        {
            Directory.CreateDirectory(_historyDir);
            // Keep most recent 2000 messages per peer
            var toSave = messages.Count > 2000 ? messages.Skip(messages.Count - 2000).ToList() : messages;
            string json = JsonSerializer.Serialize(toSave, JsonOptions);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
    }

    public void ClearHistory(string peerDeviceId)
    {
        string path = GetHistoryPath(peerDeviceId);
        var gate = _peerLocks.GetOrAdd(peerDeviceId, _ => new object());
        lock (gate)
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private string GetHistoryPath(string peerDeviceId)
    {
        string safe = new string(peerDeviceId.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (string.IsNullOrWhiteSpace(safe)) safe = "unknown";
        return Path.Combine(_historyDir, $"{safe}.json");
    }
}
