using System.Collections.Concurrent;

namespace ScannerP2P.Services;

public enum ActivityLevel { Info, Probe, Collected, Compute, Hit, Miss, Warn, Error }

public record ActivityEvent(
    long Id,
    DateTime At,
    ActivityLevel Level,
    string Source,
    string Message,
    string? Detail = null);

public class ActivityLogService
{
    private readonly ConcurrentQueue<ActivityEvent> _events = new();
    private long _nextId;
    private const int MaxEvents = 200;

    public event Action? OnNewEvent;

    public IReadOnlyList<ActivityEvent> Snapshot() => _events.ToArray();

    public long LastId => Interlocked.Read(ref _nextId);

    public void Emit(ActivityLevel level, string source, string message, string? detail = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        var ev = new ActivityEvent(id, DateTime.UtcNow, level, source, message, detail);
        _events.Enqueue(ev);
        while (_events.Count > MaxEvents) _events.TryDequeue(out _);
        OnNewEvent?.Invoke();
    }

    public void Info(string source, string message, string? detail = null) =>
        Emit(ActivityLevel.Info, source, message, detail);

    public void Probe(string source, string message, string? detail = null) =>
        Emit(ActivityLevel.Probe, source, message, detail);

    public void Collected(string source, string message, string? detail = null) =>
        Emit(ActivityLevel.Collected, source, message, detail);

    public void Compute(string source, string message, string? detail = null) =>
        Emit(ActivityLevel.Compute, source, message, detail);

    public void Hit(string source, string message, string? detail = null) =>
        Emit(ActivityLevel.Hit, source, message, detail);

    public void Miss(string source, string message, string? detail = null) =>
        Emit(ActivityLevel.Miss, source, message, detail);

    public void Warn(string source, string message, string? detail = null) =>
        Emit(ActivityLevel.Warn, source, message, detail);

    public void Error(string source, string message, string? detail = null) =>
        Emit(ActivityLevel.Error, source, message, detail);
}
