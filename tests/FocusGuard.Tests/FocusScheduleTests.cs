using FocusGuard.Core.Models;
using FocusGuard.Core.Services;

namespace FocusGuard.Tests;

public sealed class FocusScheduleTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    private static FocusSession Session(BreakMode mode, int work = 0, int rest = 0, int allowance = 0) => new()
    {
        StartTime = Start,
        EndTime = Start.AddHours(2),
        BreakMode = mode,
        WorkMinutes = work,
        BreakMinutes = rest,
        AllowanceMinutes = allowance
    };

    [Fact]
    public void NoBreaks_BlocksForTheWholeSession()
    {
        var session = Session(BreakMode.None);
        Assert.True(FocusSchedule.IsBlocking(session, Start.AddMinutes(1)));
        Assert.True(FocusSchedule.IsBlocking(session, Start.AddMinutes(119)));
        Assert.False(FocusSchedule.IsBlocking(session, Start.AddMinutes(120)));
        Assert.Equal(session.EndTime, FocusSchedule.NextChange(session, Start.AddMinutes(5)));
    }

    [Fact]
    public void Pomodoro_AlternatesBlockAndBreak()
    {
        var session = Session(BreakMode.Pomodoro, work: 25, rest: 5);
        Assert.True(FocusSchedule.IsBlocking(session, Start.AddMinutes(24)));
        Assert.False(FocusSchedule.IsBlocking(session, Start.AddMinutes(26)));
        Assert.True(FocusSchedule.IsBlocking(session, Start.AddMinutes(31)));
        Assert.Equal(Start.AddMinutes(25), FocusSchedule.NextChange(session, Start.AddMinutes(10)));
        Assert.Equal(Start.AddMinutes(30), FocusSchedule.NextChange(session, Start.AddMinutes(27)));
    }

    [Fact]
    public void Allowance_StartsBlockingAfterTheAllowance()
    {
        var session = Session(BreakMode.Allowance, allowance: 15);
        Assert.False(FocusSchedule.IsBlocking(session, Start.AddMinutes(14)));
        Assert.True(FocusSchedule.IsBlocking(session, Start.AddMinutes(15)));
        Assert.Equal(Start.AddMinutes(15), FocusSchedule.NextChange(session, Start.AddMinutes(3)));
        Assert.Equal(session.EndTime, FocusSchedule.NextChange(session, Start.AddMinutes(20)));
    }

    [Fact]
    public void BrowserPayload_ReportsBreakState()
    {
        var session = Session(BreakMode.Pomodoro, work: 25, rest: 5);
        var payload = BrowserSessionPayload.From(session, Start.AddMinutes(26));
        Assert.True(payload.Active);
        Assert.False(payload.Blocking);
        Assert.Equal("pomodoro", payload.BreakMode);
        Assert.Equal(Start.AddMinutes(30), payload.NextChange);
    }
}
