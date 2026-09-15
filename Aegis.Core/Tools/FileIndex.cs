using System.IO;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-SEARCH1: a lightweight name index of files and folders under the user's common roots,
/// rebuilt on a schedule and on demand. Names only (no content) — fuzzy-matched by the same
/// FuzzyMatcher the app launcher uses, so "open my resume" behaves like "launch word". Capped in
/// breadth/depth/count so the walk stays fast and bounded; opening a hit is non-destructive.
/// </summary>
public sealed class FileIndex : IDisposable
{
    public sealed record Entry(string Name, string FullPath, bool IsDir);
    public sealed record FileMatch(Entry? Winner, IReadOnlyList<Entry> Candidates)
    {
        public bool IsAmbiguous => Winner is null && Candidates.Count > 0;
    }

    private const int MaxEntries = 60_000;
    private const int MaxDepth = 6;
    private const int MatchThreshold = 75;

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".vs", "bin", "obj", "AppData", "$Recycle.Bin", "Windows",
        "packages", ".nuget", "__pycache__", ".gradle", "target", ".idea", "Temp",
    };

    private readonly Func<IReadOnlyList<string>> _roots;
    private volatile List<Entry> _entries = new();
    private DateTime _builtUtc = DateTime.MinValue;
    private Timer? _timer;
    private readonly object _buildLock = new();

    public FileIndex(Func<IReadOnlyList<string>> roots) => _roots = roots;

    public int Count => _entries.Count;
    public DateTime BuiltUtc => _builtUtc;

    /// <summary>Common roots covered by default; a "search_roots" preference can override.</summary>
    public static IReadOnlyList<string> DefaultRoots()
    {
        var roots = new List<string>();
        void Add(string p) { if (!string.IsNullOrEmpty(p)) roots.Add(p); }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Path.Combine(profile, "Downloads"));
        Add(Path.Combine(profile, "source", "repos"));
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Rebuild the index now (used on demand and on the schedule). Thread-safe; one at a time.</summary>
    public void Rebuild()
    {
        lock (_buildLock)
        {
            var list = new List<Entry>(4096);
            foreach (var root in _roots())
            {
                if (list.Count >= MaxEntries) break;
                if (Directory.Exists(root)) Walk(root, 0, list);
            }
            _entries = list;
            _builtUtc = DateTime.UtcNow;
        }
    }

    public void EnsureFresh(TimeSpan maxAge)
    {
        if (_entries.Count == 0 || DateTime.UtcNow - _builtUtc > maxAge) Rebuild();
    }

    /// <summary>Build once in the background now, then refresh every <paramref name="period"/>.</summary>
    public void StartAutoRefresh(TimeSpan period)
    {
        _timer = new Timer(_ => { try { Rebuild(); } catch { } }, null, TimeSpan.Zero, period);
    }

    private void Walk(string dir, int depth, List<Entry> acc)
    {
        if (acc.Count >= MaxEntries || depth > MaxDepth) return;

        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                acc.Add(new Entry(Path.GetFileName(f), f, false));
                if (acc.Count >= MaxEntries) return;
            }
        }
        catch { /* unreadable dir — skip its files */ }

        string[] subdirs;
        try { subdirs = Directory.GetDirectories(dir); }
        catch { return; }

        foreach (var sd in subdirs)
        {
            var name = Path.GetFileName(sd);
            if (SkipDirs.Contains(name) || name.StartsWith('.')) continue;
            try { if ((File.GetAttributes(sd) & FileAttributes.Hidden) != 0) continue; } catch { continue; }
            acc.Add(new Entry(name, sd, true));
            if (acc.Count >= MaxEntries) return;
            Walk(sd, depth + 1, acc);
        }
    }

    /// <summary>Fuzzy-match the query against indexed names; clear winner → open, else candidates to ask.</summary>
    public FileMatch Match(string query)
    {
        var entries = _entries;
        var scored = entries
            .Select(e => (e, score: Math.Max(
                FuzzyMatcher.Score(query, e.Name),
                FuzzyMatcher.Score(query, Path.GetFileNameWithoutExtension(e.Name)))))
            .Where(x => x.score >= MatchThreshold)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.e.Name.Length)
            .ToList();

        if (scored.Count == 0) return new FileMatch(null, Array.Empty<Entry>());
        if (scored.Count == 1) return new FileMatch(scored[0].e, new[] { scored[0].e });

        var top = scored[0];
        var second = scored[1];
        if ((top.score == 100 && second.score < 100) || top.score - second.score >= 15)
            return new FileMatch(top.e, new[] { top.e });

        // Genuinely comparable matches — hand back a few so the caller asks one clean question.
        return new FileMatch(null, scored.Take(3).Select(x => x.e).ToList());
    }

    /// <summary>Top-N fuzzy matches for a browse UI (looser threshold than Match, which picks ONE winner).</summary>
    public IReadOnlyList<Entry> Search(string query, int limit)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<Entry>();
        return _entries
            .Select(e => (e, score: Math.Max(
                FuzzyMatcher.Score(query, e.Name),
                FuzzyMatcher.Score(query, Path.GetFileNameWithoutExtension(e.Name)))))
            .Where(x => x.score >= 55)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.e.Name.Length)
            .Take(limit)
            .Select(x => x.e)
            .ToList();
    }

    public void Dispose() => _timer?.Dispose();
}
