using System.Collections.Concurrent;

namespace AiLocalShare.Core.Whiteboard;

/// <summary>
/// Thread-safe per-peer whiteboard state manager supporting:
/// - Live streaming strokes
/// - Independent per-author Undo/Redo (local user undo never erases remote peer strokes)
/// - Atomic BatchReplace for geometric eraser cutting + multi-select transform
/// - Embedded binary image asset store
/// - .ailswb save/load and reconnect snapshot sync
/// </summary>
public sealed class WhiteboardDocument
{
    private readonly object _lock = new();
    private readonly Dictionary<string, WhiteboardElement> _elements = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _assets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<List<UndoDelta>> _undoStack = new();
    private readonly Stack<List<UndoDelta>> _redoStack = new();
    private int _nextZIndex = 1;

    private sealed record UndoDelta(string Id, WhiteboardElement? Before, WhiteboardElement? After);

    public string PeerDeviceId { get; }
    public WhiteboardPaperStyle PaperStyle { get; set; } = WhiteboardPaperStyle.LightPaper;

    public bool CanUndo { get { lock (_lock) return _undoStack.Count > 0; } }
    public bool CanRedo { get { lock (_lock) return _redoStack.Count > 0; } }

    public WhiteboardDocument(string peerDeviceId)
    {
        PeerDeviceId = peerDeviceId;
    }

    public int AllocateNextZIndex()
    {
        lock (_lock)
            return _nextZIndex++;
    }

    public void StoreAsset(string assetId, byte[] imageBytes)
    {
        if (string.IsNullOrWhiteSpace(assetId) || imageBytes.Length == 0) return;
        lock (_lock)
            _assets[assetId] = imageBytes;
    }

    public byte[]? GetAsset(string assetId)
    {
        lock (_lock)
            return _assets.TryGetValue(assetId, out var bytes) ? bytes : null;
    }

    public Dictionary<string, byte[]> SnapshotAssets()
    {
        lock (_lock)
            return new Dictionary<string, byte[]>(_assets, StringComparer.OrdinalIgnoreCase);
    }

    public List<WhiteboardElement> GetLiveElements()
    {
        lock (_lock)
        {
            return _elements.Values
                .Where(e => !e.IsDeleted)
                .OrderBy(e => e.ZIndex)
                .Select(e => e.Clone())
                .ToList();
        }
    }

    public WhiteboardElement? GetElement(string id)
    {
        lock (_lock)
            return _elements.TryGetValue(id, out var el) && !el.IsDeleted ? el.Clone() : null;
    }

    public WhiteboardSnapshotMessage CreateSnapshot()
    {
        lock (_lock)
        {
            return new WhiteboardSnapshotMessage
            {
                PaperStyle = PaperStyle,
                Elements = _elements.Values
                    .Where(e => !e.IsDeleted)
                    .OrderBy(e => e.ZIndex)
                    .Select(e => e.Clone())
                    .ToList()
            };
        }
    }

    public void ApplyRemoteOrSnapshot(WhiteboardSnapshotMessage snapshot, bool replaceExisting)
    {
        lock (_lock)
        {
            if (replaceExisting)
            {
                _elements.Clear();
                _undoStack.Clear();
                _redoStack.Clear();
                _nextZIndex = 1;
            }

            PaperStyle = snapshot.PaperStyle;
            foreach (var el in snapshot.Elements)
            {
                _elements[el.Id] = el.Clone();
                if (el.ZIndex >= _nextZIndex)
                    _nextZIndex = el.ZIndex + 1;
            }
        }
    }

    /// <summary>
    /// Applies a local operation and records an Undo entry (clearing Redo).
    /// Returns the outbound WhiteboardOpMessage to transmit to the peer.
    /// </summary>
    public WhiteboardOpMessage CommitLocalElements(
        string localDeviceId,
        IEnumerable<WhiteboardElement> afterStates,
        IEnumerable<WhiteboardElement>? beforeOverrides = null)
    {
        var op = new WhiteboardOpMessage
        {
            AuthorDeviceId = localDeviceId,
            OpType = WhiteboardOpType.BatchUpsert
        };

        var beforeMap = beforeOverrides?.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            var deltas = new List<UndoDelta>();
            foreach (var rawAfter in afterStates)
            {
                var after = rawAfter.Clone();
                if (after.ZIndex <= 0)
                    after.ZIndex = _nextZIndex++;
                else if (after.ZIndex >= _nextZIndex)
                    _nextZIndex = after.ZIndex + 1;

                after.UpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                WhiteboardElement? before = null;
                if (beforeMap is not null && beforeMap.TryGetValue(after.Id, out var explicitBefore))
                    before = explicitBefore.Clone();
                else if (_elements.TryGetValue(after.Id, out var existing))
                    before = existing.Clone();

                _elements[after.Id] = after;
                op.Elements.Add(after.Clone());
                if (before is not null)
                    op.BeforeStates.Add(before.Clone());

                deltas.Add(new UndoDelta(after.Id, before, after.Clone()));
            }

            if (deltas.Count > 0)
            {
                _undoStack.Push(deltas);
                _redoStack.Clear();
            }
        }

        if (op.Elements.Count == 1)
            op.OpType = WhiteboardOpType.UpsertElement;

        return op;
    }

    /// <summary>
    /// Applies a live streaming preview stroke (does NOT push to Undo stack yet).
    /// </summary>
    public void ApplyLivePreview(WhiteboardElement preview)
    {
        lock (_lock)
        {
            var clone = preview.Clone();
            if (clone.ZIndex >= _nextZIndex)
                _nextZIndex = clone.ZIndex + 1;
            _elements[clone.Id] = clone;
        }
    }

    /// <summary>
    /// Applies a remote operation cleanly without disturbing local user's Undo/Redo stacks.
    /// </summary>
    public void ApplyRemoteOp(WhiteboardOpMessage op)
    {
        lock (_lock)
        {
            if (op.OpType == WhiteboardOpType.ClearCanvas)
            {
                foreach (var el in _elements.Values)
                    el.IsDeleted = true;
                return;
            }

            foreach (var el in op.Elements)
            {
                _elements[el.Id] = el.Clone();
                if (el.ZIndex >= _nextZIndex)
                    _nextZIndex = el.ZIndex + 1;
            }
        }
    }

    public WhiteboardOpMessage? ClearAllLocal(string localDeviceId)
    {
        var live = GetLiveElements();
        if (live.Count == 0) return null;

        var deleted = live.Select(e =>
        {
            var d = e.Clone();
            d.IsDeleted = true;
            return d;
        }).ToList();

        return CommitLocalElements(localDeviceId, deleted, live);
    }

    public WhiteboardOpMessage? Undo(string localDeviceId)
    {
        lock (_lock)
        {
            if (_undoStack.Count == 0) return null;
            var deltas = _undoStack.Pop();
            _redoStack.Push(deltas);

            var op = new WhiteboardOpMessage
            {
                AuthorDeviceId = localDeviceId,
                OpType = WhiteboardOpType.BatchUpsert,
                IsUndoOrRedoReplay = true
            };

            foreach (var d in deltas)
            {
                if (d.Before is null)
                {
                    // Element did not exist before -> tombstone delete
                    var del = d.After!.Clone();
                    del.IsDeleted = true;
                    del.UpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _elements[d.Id] = del;
                    op.Elements.Add(del.Clone());
                }
                else
                {
                    var restored = d.Before.Clone();
                    restored.UpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _elements[d.Id] = restored;
                    op.Elements.Add(restored.Clone());
                }
            }

            return op;
        }
    }

    public WhiteboardOpMessage? Redo(string localDeviceId)
    {
        lock (_lock)
        {
            if (_redoStack.Count == 0) return null;
            var deltas = _redoStack.Pop();
            _undoStack.Push(deltas);

            var op = new WhiteboardOpMessage
            {
                AuthorDeviceId = localDeviceId,
                OpType = WhiteboardOpType.BatchUpsert,
                IsUndoOrRedoReplay = true
            };

            foreach (var d in deltas)
            {
                var target = d.After!.Clone();
                target.UpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _elements[d.Id] = target;
                op.Elements.Add(target.Clone());
            }

            return op;
        }
    }
}

public sealed class WhiteboardSyncManager
{
    private readonly ConcurrentDictionary<string, WhiteboardDocument> _boards = new(StringComparer.OrdinalIgnoreCase);

    public WhiteboardDocument GetOrCreateBoard(string peerDeviceId) =>
        _boards.GetOrAdd(peerDeviceId, id => new WhiteboardDocument(id));

    public void MergePeerId(string oldPeerId, string realPeerId)
    {
        if (string.Equals(oldPeerId, realPeerId, StringComparison.OrdinalIgnoreCase))
            return;

        if (_boards.TryRemove(oldPeerId, out var oldBoard))
        {
            var real = GetOrCreateBoard(realPeerId);
            foreach (var (assetId, bytes) in oldBoard.SnapshotAssets())
                real.StoreAsset(assetId, bytes);
            var snap = oldBoard.CreateSnapshot();
            if (snap.Elements.Count > 0)
                real.ApplyRemoteOrSnapshot(snap, replaceExisting: false);
        }
    }
}
