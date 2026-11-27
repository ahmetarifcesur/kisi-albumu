namespace KisiAlbumu.Jobs;

public sealed class JobState
{
    public required int Id { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public bool Running { get; set; } = true;
    public long Done { get; set; }
    public long Total { get; set; }
    public string? Message { get; set; }
    /// <summary>"count" (dosya sayısı) ya da "bytes" (bayt) — arayüz ilerlemeyi buna göre yazar.</summary>
    public string Unit { get; set; } = "count";
    public string? Error { get; set; }
    public bool Cancelled { get; set; }
    public object? Result { get; set; }
    public DateTime StartedAt { get; init; } = DateTime.Now;
    public DateTime? FinishedAt { get; set; }
}

public sealed class JobContext(JobState state, CancellationToken token)
{
    public CancellationToken Token { get; } = token;

    public void Report(long done, long total, string? message = null)
    {
        state.Done = done;
        state.Total = total;
        if (message is not null) state.Message = message;
    }

    public void Message(string message) => state.Message = message;

    public void UseBytes() => state.Unit = "bytes";

    public void UseCount() => state.Unit = "count";
}

/// <summary>
/// Uzun süren işleri (tarama, yedekleme, düzenleme…) arka planda TEK TEK çalıştırır.
/// Aynı anda iki iş çalışmaz; böylece dosyalar üzerinde çakışma olmaz.
/// Arayüz ilerlemeyi /api/job ile sorar.
/// </summary>
public sealed class JobRunner(ILogger<JobRunner> logger)
{
    private readonly Lock _lock = new();
    private CancellationTokenSource? _cts;
    private int _nextId;

    public JobState? Current { get; private set; }

    public bool IsBusy => Current is { Running: true };

    public bool TryStart(string kind, string title, Func<JobContext, Task<object?>> work, out string? error)
    {
        lock (_lock)
        {
            if (IsBusy)
            {
                error = $"Şu an başka bir iş çalışıyor: {Current!.Title}";
                return false;
            }
            var state = new JobState { Id = ++_nextId, Kind = kind, Title = title };
            _cts = new CancellationTokenSource();
            Current = state;
            var ctx = new JobContext(state, _cts.Token);
            _ = Task.Run(async () =>
            {
                try
                {
                    state.Result = await work(ctx);
                }
                catch (OperationCanceledException)
                {
                    state.Cancelled = true;
                    state.Error = "İş iptal edildi.";
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "İş başarısız: {Title}", title);
                    state.Error = ex.Message;
                }
                finally
                {
                    state.FinishedAt = DateTime.Now;
                    state.Running = false;
                }
            });
            error = null;
            return true;
        }
    }

    public void Cancel()
    {
        lock (_lock) _cts?.Cancel();
    }
}
