using System.IO;
using System.Text.Json;
using AppMover.Models;

namespace AppMover.Services;

/// <summary>
/// Loads and saves the move history to
/// %APPDATA%\AppMover\history.json using System.Text.Json.
/// Thread-safe for concurrent reads; writes are serialised via a lock.
/// </summary>
public static class HistoryService
{
    private static readonly string HistoryDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                     "AppMover");

    private static readonly string HistoryFile =
        Path.Combine(HistoryDir, "history.json");

    private static readonly object _lock = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    // ── Public API ────────────────────────────────────────────────────────

    public static List<MoveRecord> Load()
    {
        lock (_lock)
        {
            if (!File.Exists(HistoryFile)) return [];
            try
            {
                var json    = File.ReadAllText(HistoryFile);
                var records = JsonSerializer.Deserialize<List<MoveRecord>>(json, JsonOptions);
                return records ?? [];
            }
            catch
            {
                // Corrupt file — start fresh
                return [];
            }
        }
    }

    public static void Append(MoveRecord record)
    {
        lock (_lock)
        {
            var records = LoadUnsafe();
            records.Insert(0, record);   // newest first
            SaveUnsafe(records);
        }
    }

    public static void Save(List<MoveRecord> records)
    {
        lock (_lock) SaveUnsafe(records);
    }

    // ── Internal ──────────────────────────────────────────────────────────
    private static List<MoveRecord> LoadUnsafe()
    {
        if (!File.Exists(HistoryFile)) return [];
        try
        {
            var json    = File.ReadAllText(HistoryFile);
            return JsonSerializer.Deserialize<List<MoveRecord>>(json, JsonOptions) ?? [];
        }
        catch { return []; }
    }

    private static void SaveUnsafe(List<MoveRecord> records)
    {
        Directory.CreateDirectory(HistoryDir);
        var json = JsonSerializer.Serialize(records, JsonOptions);
        File.WriteAllText(HistoryFile, json);
    }
}
