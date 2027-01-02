using StudentSync.Contracts;

namespace StudentSync.Web.Services;

/// <summary>
/// The signed-in student's admission test, kept for the life of the page connection: the home screen shows "Attend your
/// exam" from it, the popup is shown once, and while the test is being taken every other page sends the student back
/// to it (the shell asks here). The server owns the test and its clock; this only saves asking on every page.
/// </summary>
public sealed class AdmissionTestSession(ApiClient api)
{
    private bool _loaded;

    public AdmissionTestDto? Test { get; private set; }

    /// <summary>The popup was already shown (or closed with "Later") on this connection.</summary>
    public bool Prompted { get; set; }

    /// <summary>Being taken right now: started, not handed in, time not up.</summary>
    public bool InProgress => Test is { State: AdmissionTestState.InProgress, DeadlineUtc: { } deadline } && DateTime.UtcNow < deadline;

    public async Task<AdmissionTestDto?> GetAsync(bool refresh = false)
    {
        if (_loaded && !refresh) return Test;
        Test = (await api.GetAsync<AdmissionTestAnswer>("admission-test/mine")).Test;
        _loaded = true;
        return Test;
    }

    public void Set(AdmissionTestDto? test) => (Test, _loaded) = (test, true);
}
