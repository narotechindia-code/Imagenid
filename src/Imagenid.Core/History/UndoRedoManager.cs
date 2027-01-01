using System.Text.Json;
using Imagenid.Core.Model;

namespace Imagenid.Core.History;

public sealed class HistoryEntry
{
    public string Description { get; init; } = "";
    public string? CoalesceKey { get; init; }
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public required string SnapshotJson { get; init; }
}

public sealed class UndoRedoManager
{
    private readonly List<HistoryEntry> _undoStack = [];
    private readonly List<HistoryEntry> _redoStack = [];
    private readonly int _maxDepth;
    private string _currentSnapshot = "";

    public event EventHandler? HistoryChanged;

    public UndoRedoManager(int maxDepth = 60)
    {
        _maxDepth = Math.Max(10, maxDepth);
    }

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;
    public string? NextUndoDescription => _undoStack.Count > 0 ? _undoStack[^1].Description : null;
    public string? NextRedoDescription => _redoStack.Count > 0 ? _redoStack[^1].Description : null;

    public void Reset(ProjectDocument doc)
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _currentSnapshot = Serialize(doc);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Record(ProjectDocument doc, string description, string? coalesceKey = null)
    {
        var next = Serialize(doc);
        if (next == _currentSnapshot) return;

        bool canCoalesce =
            coalesceKey != null &&
            _undoStack.Count > 0 &&
            _undoStack[^1].CoalesceKey == coalesceKey &&
            (DateTime.UtcNow - _undoStack[^1].TimestampUtc).TotalMilliseconds < 1200;

        if (!canCoalesce)
        {
            _undoStack.Add(new HistoryEntry
            {
                Description = description,
                CoalesceKey = coalesceKey,
                TimestampUtc = DateTime.UtcNow,
                SnapshotJson = _currentSnapshot
            });
            while (_undoStack.Count > _maxDepth)
                _undoStack.RemoveAt(0);
        }
        else
        {
            var prev = _undoStack[^1];
            _undoStack[^1] = new HistoryEntry
            {
                Description = description,
                CoalesceKey = coalesceKey,
                TimestampUtc = DateTime.UtcNow,
                SnapshotJson = prev.SnapshotJson
            };
        }

        _redoStack.Clear();
        _currentSnapshot = next;
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public ProjectDocument? Undo(ProjectDocument current)
    {
        if (!CanUndo) return null;
        var entry = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);

        _redoStack.Add(new HistoryEntry
        {
            Description = entry.Description,
            SnapshotJson = _currentSnapshot
        });

        _currentSnapshot = entry.SnapshotJson;
        var restored = Deserialize(entry.SnapshotJson, current.Assets);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return restored;
    }

    public ProjectDocument? Redo(ProjectDocument current)
    {
        if (!CanRedo) return null;
        var entry = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);

        _undoStack.Add(new HistoryEntry
        {
            Description = entry.Description,
            SnapshotJson = _currentSnapshot
        });

        _currentSnapshot = entry.SnapshotJson;
        var restored = Deserialize(entry.SnapshotJson, current.Assets);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return restored;
    }

    private static string Serialize(ProjectDocument doc) =>
        JsonSerializer.Serialize(doc, DocumentJson.CompactOptions);

    private static ProjectDocument Deserialize(string json, Dictionary<string, (string Extension, byte[] Data)> assets)
    {
        var doc = JsonSerializer.Deserialize<ProjectDocument>(json, DocumentJson.CompactOptions)!;
        doc.Assets = assets;
        return doc;
    }
}
