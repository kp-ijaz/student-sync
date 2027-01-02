using StudentSync.Contracts;

namespace StudentSync.Web.Services;

/// <summary>How an admission test's state reads on the admin's and the family's screens.</summary>
public static class AdmissionStyles
{
    public static StatusStyle For(AdmissionTestState state) => state switch
    {
        AdmissionTestState.Done => new("Taken", "green"),
        AdmissionTestState.InProgress => new("Being taken now", "orange"),
        AdmissionTestState.Missed => new("Not taken", "red"),
        _ => new("Waiting for the student", "slate"),
    };

    public static string When(AdmissionTestDto t, string tz) => t.State switch
    {
        AdmissionTestState.Done => $"Handed in {Time.Short(t.SubmittedAtUtc ?? t.ClosesAtUtc, tz)}",
        AdmissionTestState.InProgress => $"Ends {Time.Short(t.DeadlineUtc ?? t.ClosesAtUtc, tz)}",
        AdmissionTestState.Missed => $"The last day was {Time.Short(t.ClosesAtUtc, tz)}",
        _ => $"To take by {Time.Short(t.ClosesAtUtc, tz)}",
    };
}
