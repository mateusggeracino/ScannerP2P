using System.Collections.Concurrent;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

public class MarketStateService
{
    private readonly ConcurrentDictionary<string, MarketSnapshot> _latest = new();
    private readonly ConcurrentDictionary<string, List<MarketSnapshot>> _history = new();
    private readonly ConcurrentDictionary<int, Opportunity> _activeOpportunities = new();
    private List<P2POffer> _topOffers = new();
    private IReadOnlyList<DestinationQuote> _destinationRanking = Array.Empty<DestinationQuote>();
    private readonly List<SpreadPoint> _spreadHistory = new();
    private readonly object _spreadLock = new();

    private const int MaxHistoryPoints = 4320;

    public event Action? OnStateChanged;

    public MarketSnapshot? GetLatest(string source) =>
        _latest.TryGetValue(source, out var snap) ? snap : null;

    public IReadOnlyList<MarketSnapshot> GetHistory(string source, TimeSpan window)
    {
        if (!_history.TryGetValue(source, out var list)) return Array.Empty<MarketSnapshot>();
        var cutoff = DateTime.UtcNow - window;
        lock (list)
        {
            return list.Where(x => x.CollectedAt >= cutoff).ToList();
        }
    }

    public IReadOnlyList<Opportunity> GetActiveOpportunities() =>
        _activeOpportunities.Values
            .OrderByDescending(o => o.SpreadPercent)
            .ToList();

    public IReadOnlyList<P2POffer> GetTopOffers() => _topOffers;
    public IReadOnlyList<DestinationQuote> GetDestinationRanking() => _destinationRanking;

    public void UpdateDestinationRanking(IReadOnlyList<DestinationQuote> ranking)
    {
        _destinationRanking = ranking;
        OnStateChanged?.Invoke();
    }

    public IReadOnlyList<SpreadPoint> GetSpreadHistory(TimeSpan window)
    {
        var cutoff = DateTime.UtcNow - window;
        lock (_spreadLock)
        {
            return _spreadHistory.Where(p => p.At >= cutoff).ToList();
        }
    }

    public void UpdateSnapshot(MarketSnapshot snapshot)
    {
        _latest[snapshot.Source] = snapshot;
        var list = _history.GetOrAdd(snapshot.Source, _ => new List<MarketSnapshot>());
        lock (list)
        {
            list.Add(snapshot);
            var cutoff = DateTime.UtcNow - TimeSpan.FromHours(6);
            list.RemoveAll(s => s.CollectedAt < cutoff);
            if (list.Count > MaxHistoryPoints)
                list.RemoveRange(0, list.Count - MaxHistoryPoints);
        }
        OnStateChanged?.Invoke();
    }

    public void UpdateTopOffers(IEnumerable<P2POffer> offers)
    {
        _topOffers = offers.ToList();
        OnStateChanged?.Invoke();
    }

    public void UpsertOpportunity(Opportunity opp)
    {
        _activeOpportunities[opp.Id] = opp;
        OnStateChanged?.Invoke();
    }

    public void ExpireOpportunity(int id)
    {
        _activeOpportunities.TryRemove(id, out _);
        OnStateChanged?.Invoke();
    }

    public IReadOnlyDictionary<int, Opportunity> SnapshotActive() =>
        new Dictionary<int, Opportunity>(_activeOpportunities);

    public void AddSpreadPoint(decimal spreadPercent)
    {
        var point = new SpreadPoint(DateTime.UtcNow, spreadPercent);
        lock (_spreadLock)
        {
            _spreadHistory.Add(point);
            var cutoff = DateTime.UtcNow - TimeSpan.FromDays(7);
            _spreadHistory.RemoveAll(p => p.At < cutoff);
        }
    }

    public DateTime? LastUpdateUtc =>
        _latest.Values.Any() ? _latest.Values.Max(s => s.CollectedAt) : null;
}

public record SpreadPoint(DateTime At, decimal SpreadPercent);

public record DestinationQuote(
    string Source,
    decimal Bid,
    decimal Ask,
    decimal SpreadAtoBPercent,
    decimal ProfitAtoBBRL,
    decimal SpreadBtoAPercent,
    decimal ProfitBtoABRL,
    decimal Volume24hBRL)
{
    /// <summary>Melhor direção (A→B ou B→A) pelo spread. Positivo = oportunidade.</summary>
    public decimal BestSpread => Math.Max(SpreadAtoBPercent, SpreadBtoAPercent);
    public string BestDirection => SpreadAtoBPercent >= SpreadBtoAPercent ? "A→B" : "B→A";
}
