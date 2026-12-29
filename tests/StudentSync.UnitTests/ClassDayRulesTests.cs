using StudentSync.Application.Common;
using StudentSync.Application.Scheduling;
using StudentSync.Contracts;
using StudentSync.Domain.Doubts;
using StudentSync.Domain.Scheduling;
using StudentSync.Web.Services;

namespace StudentSync.UnitTests;

/// <summary>Class times in notifications follow the reader's zone; a doubt's turn is one rule everywhere.</summary>
public class ClassDayRulesTests
{
    private static readonly DateTime ThreePmDubai = new(2026, 12, 30, 11, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("Asia/Kolkata", "Wed 30 Dec, 4:30 PM India time")]
    [InlineData("Asia/Riyadh", "Wed 30 Dec, 2:00 PM Saudi time")]
    [InlineData("Asia/Dubai", "Wed 30 Dec, 3:00 PM UAE time")]
    [InlineData("America/New_York", "Wed 30 Dec, 6:00 AM New York time")]
    public void A_class_time_is_rewritten_for_the_reader(string zone, string expected)
    {
        var written = $"Now {SchedulingService.DescribeLocal(ThreePmDubai, "Asia/Dubai")} and 2 classes after it.";
        Assert.Equal($"Now {expected} and 2 classes after it.", NotificationTimes.For(written, zone));
    }

    [Fact]
    public void The_date_moves_with_the_reader_when_it_is_already_tomorrow_there()
    {
        var lateDubai = new DateTime(2026, 12, 30, 19, 30, 0, DateTimeKind.Utc); // 11:30 PM in the UAE
        Assert.Equal("Thu 31 Dec, 1:00 AM India time", NotificationTimes.For(SchedulingService.DescribeLocal(lateDubai, "Asia/Dubai"), "Asia/Kolkata"));
    }

    [Fact]
    public void Every_time_in_the_text_is_rewritten_and_other_text_is_left_alone()
    {
        var a = SchedulingService.DescribeLocal(ThreePmDubai, "Asia/Dubai");
        var b = SchedulingService.DescribeLocal(ThreePmDubai.AddDays(1), "Asia/Kolkata");
        Assert.Equal("From Wed 30 Dec, 4:30 PM India time to Thu 31 Dec, 4:30 PM India time (holiday).", NotificationTimes.For($"From {a} to {b} (holiday).", "Asia/Kolkata"));
        Assert.Equal("Closed Friday (Eid). Fees due 30 Dec 2026.", NotificationTimes.For("Closed Friday (Eid). Fees due 30 Dec 2026.", "Asia/Kolkata"));
    }

    [Fact]
    public void A_bare_utc_time_is_worded_for_the_reader_too()
    {
        // Assignments and exams word their times this way ("Due 2026-12-30 11:00:00Z").
        Assert.Equal("Due Wed 30 Dec, 4:30 PM India time", NotificationTimes.For($"Due {ThreePmDubai:u}", "Asia/Kolkata"));
        Assert.Equal("Opens Wed 30 Dec, 2:00 PM Saudi time, 60 minutes.", NotificationTimes.For($"Opens {ThreePmDubai:u}, 60 minutes.", "Asia/Riyadh"));
        Assert.Equal("Version 2026-12-30 is out", NotificationTimes.For("Version 2026-12-30 is out", "Asia/Kolkata"));
    }

    [Theory]
    [InlineData("2027-03-14T06:30:00Z", "America/New_York")] // the hour the clocks skip
    [InlineData("2027-11-07T05:30:00Z", "America/New_York")] // the hour that happens twice
    public void A_time_in_a_clock_change_never_fails(string utc, string zone)
    {
        var at = DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var text = NotificationTimes.For(SchedulingService.DescribeLocal(at, "Asia/Dubai"), zone);
        Assert.EndsWith("New York time", text);
        // And a time written in the zone that changes its clocks is read back without an error.
        Assert.EndsWith("India time", NotificationTimes.For(SchedulingService.DescribeLocal(at, zone), "Asia/Kolkata"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mars/Phobos")]
    public void An_unknown_reader_zone_keeps_the_text_as_written(string? zone)
    {
        var written = SchedulingService.DescribeLocal(ThreePmDubai, "Asia/Dubai");
        Assert.Equal(written, NotificationTimes.For(written, zone));
    }

    [Theory]
    [InlineData(DoubtStatus.New, null, DoubtTurn.Teacher)]
    [InlineData(DoubtStatus.Assigned, null, DoubtTurn.Teacher)]
    [InlineData(DoubtStatus.Reopened, true, DoubtTurn.Teacher)]
    [InlineData(DoubtStatus.InProgress, true, DoubtTurn.Student)]
    [InlineData(DoubtStatus.InProgress, false, DoubtTurn.Teacher)]
    [InlineData(DoubtStatus.InProgress, null, DoubtTurn.Teacher)]
    [InlineData(DoubtStatus.Answered, true, DoubtTurn.Student)]
    [InlineData(DoubtStatus.PendingConfirmation, null, DoubtTurn.Student)]
    [InlineData(DoubtStatus.Resolved, true, DoubtTurn.Done)]
    public void A_doubt_is_someones_turn(DoubtStatus status, bool? lastReplyByTeacher, DoubtTurn turn) =>
        Assert.Equal(turn, DoubtTurns.Of(status, lastReplyByTeacher));

    private static SessionListItemDto Class(string title, SessionStatus status, int startsInMinutes, int minutes = 60) =>
        new(Guid.NewGuid(), title, SessionType.OneToOne, status, Now.AddMinutes(startsInMinutes), Now.AddMinutes(startsInMinutes + minutes), "Asia/Dubai",
            Guid.NewGuid(), "Priya Nair", null, null, "Chemistry", 1, DeliveryMode.Online, true, false);

    private static readonly DateTime Now = new(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_next_class_is_never_one_that_is_over()
    {
        var finished = Class("finished", SessionStatus.Scheduled, -90);
        var cancelled = Class("cancelled", SessionStatus.Cancelled, 5);
        var running = Class("running", SessionStatus.Scheduled, -10);
        var later = Class("later", SessionStatus.Scheduled, 120);

        Assert.Equal("running", TeachingRules.NextClass([finished, cancelled, later, running, null], Now)!.Title);
        Assert.Equal("later", TeachingRules.NextClass([finished, cancelled, later], Now)!.Title);
        Assert.Null(TeachingRules.NextClass([finished, cancelled], Now));
        // A class the teacher has not closed yet stays "live" past its end time.
        Assert.Equal("overrun", TeachingRules.NextClass([Class("overrun", SessionStatus.Live, -90), later], Now)!.Title);
    }

    [Theory]
    [InlineData(SessionStatus.Scheduled, 60, true)]    // still to come
    [InlineData(SessionStatus.Scheduled, -20, true)]   // running a little late
    [InlineData(SessionStatus.Scheduled, -45, false)]  // over
    [InlineData(SessionStatus.Live, -300, true)]       // not closed by the teacher yet
    [InlineData(SessionStatus.Completed, 60, false)]
    [InlineData(SessionStatus.Cancelled, 60, false)]
    public void The_class_link_is_given_out_only_while_a_class_can_be_joined(SessionStatus status, int endsInMinutes, bool expected) =>
        Assert.Equal(expected, SchedulingService.CanStillBeJoined(status, Now.AddMinutes(endsInMinutes), Now));

    [Fact]
    public void A_class_reminder_is_never_held_by_quiet_hours()
    {
        Assert.True(StudentSync.Application.Jobs.NotificationDeliveryJob.IgnoresQuietHours(StudentSync.Domain.Communication.NotificationType.SessionReminder));
        Assert.False(StudentSync.Application.Jobs.NotificationDeliveryJob.IgnoresQuietHours(StudentSync.Domain.Communication.NotificationType.DoubtReplied));
        Assert.False(StudentSync.Application.Jobs.NotificationDeliveryJob.IgnoresQuietHours(StudentSync.Domain.Communication.NotificationType.AssignmentPublished));
    }
}
