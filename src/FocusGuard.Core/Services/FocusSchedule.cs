using FocusGuard.Core.Models;

namespace FocusGuard.Core.Services;

/// <summary>Options chosen before a session starts.</summary>
public sealed record SessionOptions(
    TimeSpan Duration,
    bool UntilRestart = false,
    BreakMode BreakMode = BreakMode.None,
    int WorkMinutes = 25,
    int BreakMinutes = 5,
    int AllowanceMinutes = 10)
{
    /// <summary>How long an until-restart session is kept if the PC is never restarted.</summary>
    public static readonly TimeSpan UntilRestartLimit = TimeSpan.FromDays(7);
}

/// <summary>Answers whether a session is blocking or on a break at a moment in time.</summary>
public static class FocusSchedule
{
    public static bool IsBlocking(FocusSession session, DateTimeOffset now)
    {
        if (now < session.StartTime || now >= session.EndTime) return false;
        var elapsed = now - session.StartTime;
        return session.BreakMode switch
        {
            BreakMode.Pomodoro when session.WorkMinutes > 0 && session.BreakMinutes > 0 =>
                elapsed.Ticks % CycleLength(session).Ticks < TimeSpan.FromMinutes(session.WorkMinutes).Ticks,
            BreakMode.Allowance => elapsed >= TimeSpan.FromMinutes(Math.Max(0, session.AllowanceMinutes)),
            _ => true
        };
    }

    /// <summary>The next moment the blocking state flips, or the session end.</summary>
    public static DateTimeOffset NextChange(FocusSession session, DateTimeOffset now)
    {
        if (now < session.StartTime) return session.StartTime;
        if (now >= session.EndTime) return session.EndTime;
        var elapsed = now - session.StartTime;
        DateTimeOffset next = session.BreakMode switch
        {
            BreakMode.Pomodoro when session.WorkMinutes > 0 && session.BreakMinutes > 0 => NextPomodoroChange(session, elapsed),
            BreakMode.Allowance when elapsed < TimeSpan.FromMinutes(session.AllowanceMinutes) =>
                session.StartTime + TimeSpan.FromMinutes(session.AllowanceMinutes),
            _ => session.EndTime
        };
        return next < session.EndTime ? next : session.EndTime;
    }

    public static string Describe(FocusSession session) => session.BreakMode switch
    {
        BreakMode.Pomodoro => $"{session.BreakMinutes} min break every {session.WorkMinutes + session.BreakMinutes} min",
        BreakMode.Allowance => $"{session.AllowanceMinutes} min allowance before blocking",
        _ => "No breaks"
    };

    private static TimeSpan CycleLength(FocusSession session) =>
        TimeSpan.FromMinutes(session.WorkMinutes + session.BreakMinutes);

    private static DateTimeOffset NextPomodoroChange(FocusSession session, TimeSpan elapsed)
    {
        var cycle = CycleLength(session);
        var cycleStart = session.StartTime + TimeSpan.FromTicks(elapsed.Ticks / cycle.Ticks * cycle.Ticks);
        var breakStart = cycleStart + TimeSpan.FromMinutes(session.WorkMinutes);
        return session.StartTime + elapsed < breakStart ? breakStart : cycleStart + cycle;
    }
}

/// <summary>Identifies the current Windows boot so until-restart sessions can end after a reboot.</summary>
public static class SystemBoot
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    public static long CurrentBootTicks =>
        (DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64)).UtcTicks;

    public static bool IsSameBoot(long bootTicks) =>
        bootTicks > 0 && Math.Abs(CurrentBootTicks - bootTicks) < Tolerance.Ticks;
}
