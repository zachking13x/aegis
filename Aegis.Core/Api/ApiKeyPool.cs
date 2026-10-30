namespace Aegis.Core.Api;

/// <summary>
/// Zach's Anthropic API keys from his separate Console accounts, used in order: stay on the current key until
/// Anthropic says its account is OUT OF CREDITS, then fail over to the next and retry the same request. Only a
/// credit error switches — a bad key, rate limit or outage on one account is not a reason to bill the other.
/// Each launch starts back on key #1, so topping that account up "just works" (a credit 400 costs nothing).
/// </summary>
public sealed class ApiKeyPool
{
    private readonly List<string> _keys;
    private int _index;
    private readonly object _lock = new();

    public ApiKeyPool(IEnumerable<string?> keys)
    {
        _keys = keys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!.Trim()).Distinct().ToList();
        if (_keys.Count == 0) throw new ArgumentException("At least one API key is required.", nameof(keys));
    }

    public int Count { get { lock (_lock) return _keys.Count; } }
    /// <summary>1-based account number currently in use.</summary>
    public int ActiveAccount { get { lock (_lock) return _index + 1; } }
    public string Current { get { lock (_lock) return _keys[_index]; } }

    /// <summary>Set the backup (account #2) key live, from Settings — no restart needed. Replaces any previous
    /// backup; the primary key is never touched.</summary>
    public void SetBackup(string key)
    {
        lock (_lock)
        {
            if (_keys.Count > 1) _keys.RemoveRange(1, _keys.Count - 1);
            if (_index > 0) _index = 0; // a fresh backup means account #1 gets the next try again
            if (!string.IsNullOrWhiteSpace(key) && key.Trim() != _keys[0]) _keys.Add(key.Trim());
        }
    }

    /// <summary>Raised once per switch with (from, to) 1-based account numbers.</summary>
    public event Action<int, int>? Switched;

    /// <summary>The key a failed request used is out of credits — move past it. True if there's another account
    /// to try. Concurrent turns that hit the same empty key only advance once (compare-on-key).</summary>
    public bool FailOver(string exhaustedKey)
    {
        int from, to;
        lock (_lock)
        {
            if (_keys[_index] != exhaustedKey) return true;      // another turn already switched — just retry
            if (_index + 1 >= _keys.Count) return false;          // every account is out
            from = _index + 1;
            to = ++_index + 1;
        }
        Switched?.Invoke(from, to);
        return true;
    }

    /// <summary>Anthropic's "out of credits" error (HTTP 400 today, 402 accepted too) — as opposed to every other
    /// 400, which must NOT trigger a switch.</summary>
    public static bool IsOutOfCredits(int status, string message) =>
        status is 400 or 402 && message.Contains("credit balance", StringComparison.OrdinalIgnoreCase);
}
