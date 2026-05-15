using ScannerP2P.Models;

namespace ScannerP2P.Services;

public class ExecutionStateService
{
    private readonly object _lock = new();
    private bool _armed;
    private Execution? _active;

    public event Action? OnStateChanged;

    public bool Armed
    {
        get { lock (_lock) return _armed; }
    }

    public Execution? Active
    {
        get { lock (_lock) return _active; }
    }

    public void SetArmed(bool value)
    {
        lock (_lock) _armed = value;
        OnStateChanged?.Invoke();
    }

    public void SetActive(Execution? exec)
    {
        lock (_lock) _active = exec;
        OnStateChanged?.Invoke();
    }

    public void Notify() => OnStateChanged?.Invoke();
}
