using Microsoft.AspNetCore.Components;
using StudentSync.Contracts;
using StudentSync.Web.Services;

namespace StudentSync.Web.Components;

/// <summary>
/// Base for the game screens (Play &amp; learn): the level, the "games are locked" state, and a heartbeat while the game is
/// open so thinking time counts towards the day's limit. The server decides everything; this only shows it.
/// </summary>
public abstract class GamePage : AppPage, IDisposable
{
    protected static readonly IReadOnlyList<Shared.Segmented<int>.Option> Levels = [new(1, "Easy"), new(2, "Medium"), new(3, "Hard")];

    [SupplyParameterFromQuery(Name = "level")] public int? LevelParam { get; set; }

    protected int Level { get; private set; } = 1;
    /// <summary>Why games cannot be played right now; empty when they can.</summary>
    protected string? LockReason { get; private set; }
    protected bool Loaded { get; private set; }
    private Timer? _timer;

    protected override async Task LoadAsync()
    {
        if (LevelParam is >= 1 and <= 3) Level = LevelParam.Value;
        await LoadGameAsync();
        Loaded = true;
        _timer = new Timer(_ => InvokeAsync(BeatAsync), null, 45_000, 45_000);
    }

    /// <summary>Loads the day's game for <see cref="Level"/>.</summary>
    protected abstract Task LoadGameAsync();

    protected async Task SetLevel(int level)
    {
        Level = level;
        await LoadGameAsync();
    }

    /// <summary>Calls the API for a game; a "locked" answer becomes the lock notice, any other error a toast.</summary>
    protected async Task<T?> Game<T>(Func<Task<T>> call)
    {
        try
        {
            var value = await call();
            LockReason = null;
            return value;
        }
        catch (ApiException ex) when (ex.Status == 401) { Nav.NavigateTo("/login", forceLoad: true); }
        catch (ApiException ex) when (ex.Code == "play_locked") { LockReason = ex.Message; }
        catch (ApiException ex) { Toasts.Show(ex.Describe(), ToastKind.Error); }
        return default;
    }

    private async Task BeatAsync()
    {
        if (LockReason is not null) return;
        try
        {
            var gate = await Api.PostAsync<PlayGateDto>("play/beat", null);
            if (!gate.CanPlay) { LockReason = gate.Reason; StateHasChanged(); }
        }
        catch (ApiException) { /* a missed beat only means a little time is not counted */ }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        GC.SuppressFinalize(this);
    }
}
