namespace SpikeCore;

/// <summary>How often one kind of notification arrived, and when it last did.</summary>
public sealed class NotificationStat
{
    public string Name { get; init; } = "";

    /// <summary>Which side of a pause/resume cycle this kind belongs to, for the asymmetry check.</summary>
    public string Side { get; init; } = "";

    public int Count { get; set; }

    public string LastUtc { get; set; } = "";
}

/// <summary>
/// Every lifecycle notification the app listens to, counted separately, plus the order they arrived
/// in. The device showed APPLICATION_PAUSED firing every time while APPLICATION_RESUMED dropped one,
/// so counting the pair together hides exactly the thing worth knowing: which kind is missing.
/// </summary>
public sealed class LifecycleTrace
{
    private const int RecentEventLimit = 24;

    private readonly List<string> _recent = [];

    public LifecycleTrace()
    {
        foreach (var (name, side) in Tracked)
        {
            Types.Add(new NotificationStat { Name = name, Side = side });
        }
    }

    /// <summary>The kinds this build records, and which side of a cycle each belongs to.</summary>
    public static readonly (string Name, string Side)[] Tracked =
    [
        ("APPLICATION_PAUSED", "pause"),
        ("APPLICATION_RESUMED", "resume"),
        ("APPLICATION_FOCUS_OUT", "pause"),
        ("APPLICATION_FOCUS_IN", "resume"),
        ("WM_WINDOW_FOCUS_OUT", "pause"),
        ("WM_WINDOW_FOCUS_IN", "resume"),
        ("OS_MEMORY_WARNING", "other"),
    ];

    public List<NotificationStat> Types { get; } = [];

    /// <summary>The most recent events, oldest first, as <c>HH:mm:ss.fff NAME</c>.</summary>
    public IReadOnlyList<string> Recent => _recent;

    public void Touch(string name, DateTime utc)
    {
        var stat = Types.FirstOrDefault(t => t.Name == name);
        if (stat is null)
        {
            return;
        }

        stat.Count++;
        stat.LastUtc = utc.ToString("O");
        _recent.Add($"{utc:HH:mm:ss.fff} {name}");
        if (_recent.Count > RecentEventLimit)
        {
            _recent.RemoveAt(0);
        }
    }

    public int CountOf(string name) => Types.FirstOrDefault(t => t.Name == name)?.Count ?? 0;

    public int PauseSideCount => Types.Where(t => t.Side == "pause").Sum(t => t.Count);

    public int ResumeSideCount => Types.Where(t => t.Side == "resume").Sum(t => t.Count);
}
