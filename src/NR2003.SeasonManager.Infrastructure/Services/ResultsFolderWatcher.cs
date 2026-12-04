namespace NR2003.SeasonManager.Infrastructure.Services;

/// <summary>
/// Watches an NR2003 export folder for new or changed HTML files. Events are debounced (NR2003 writes files
/// in several chunks) and only raised once the file can be opened for reading. Nothing is imported
/// automatically: the UI offers the file to the import wizard.
/// </summary>
public sealed class ResultsFolderWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Dictionary<string, DateTime> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;
    private readonly object _gate = new();
    public TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(900);
    public string Folder { get; }

    public event Action<string>? FileReady;

    public ResultsFolderWatcher(string folder)
    {
        Folder = folder;
        _watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _watcher.Filters.Add("*.htm");
        _watcher.Filters.Add("*.html");
        _watcher.Created += (_, e) => Touch(e.FullPath);
        _watcher.Changed += (_, e) => Touch(e.FullPath);
        _watcher.Renamed += (_, e) => Touch(e.FullPath);
        _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start() => _watcher.EnableRaisingEvents = true;
    public void Stop() => _watcher.EnableRaisingEvents = false;

    private void Touch(string path)
    {
        lock (_gate)
        {
            _pending[path] = DateTime.UtcNow;
            _timer.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush()
    {
        List<string> ready = new();
        lock (_gate)
        {
            var cutoff = DateTime.UtcNow - Debounce;
            foreach (var (path, t) in _pending.ToList())
            {
                if (t > cutoff) continue;
                if (!CanRead(path)) { _pending[path] = DateTime.UtcNow; continue; }
                _pending.Remove(path);
                ready.Add(path);
            }
            if (_pending.Count > 0) _timer.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
        foreach (var p in ready) FileReady?.Invoke(p);
    }

    private static bool CanRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return fs.Length > 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _timer.Dispose();
    }
}
