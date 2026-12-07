namespace MusicVisualizer.Services;

/// <summary>What Windows says the user is doing (<c>SHQueryUserNotificationState</c>).</summary>
public enum UserNotificationState
{
    Unknown = 0,
    /// <summary>Locked, a screensaver is running, or the user is switching accounts.</summary>
    NotPresent = 1,
    /// <summary>A full-screen app is running (including a browser video in full screen).</summary>
    Busy = 2,
    /// <summary>A full-screen Direct3D app (games).</summary>
    RunningD3DFullScreen = 3,
    PresentationMode = 4,
    AcceptsNotifications = 5,
    /// <summary>Focus / quiet hours; nothing is necessarily full screen.</summary>
    QuietTime = 6,
    /// <summary>A full-screen Store app.</summary>
    App = 7,
}

/// <summary>Everything that decides whether idle mode should start now.</summary>
/// <param name="SinceInputMs">Milliseconds since the last keyboard or mouse input (system-wide).</param>
/// <param name="SinceBaselineMs">Milliseconds since idle mode last ended, the PC woke up, was unlocked, etc.</param>
/// <param name="OtherAppKeepsDisplayOn">Another app asks Windows to keep the display on (a video playing in a window).</param>
public readonly record struct IdleInputs(
    bool Enabled, bool Active, uint SinceInputMs, uint SinceBaselineMs, int IdleMinutes,
    UserNotificationState Notification, bool SessionLocked, bool OwnWindowFullscreen, bool DialogOpen, bool OtherAppKeepsDisplayOn);

/// <summary>Everything that decides whether idle mode should end now.</summary>
/// <param name="InputTickChanged">Windows saw new input since the previous check (a key, click, wheel or mouse move).</param>
/// <param name="CursorDx">How far the cursor has moved from where it was when idle mode started, in pixels.</param>
/// <param name="CursorMovedSinceLastPoll">The cursor moved since the previous check (so that input was a mouse move).</param>
public readonly record struct ExitInputs(double SinceStartSec, bool InputTickChanged, int CursorDx, int CursorDy, bool CursorMovedSinceLastPoll);

/// <summary>The rules for idle mode, kept free of Windows calls so they can be tested.</summary>
public static class IdleDecider
{
    /// <summary>Ignore input this soon after starting (the click on "Try it now", the window appearing).</summary>
    public const double GraceSeconds = 1.0;

    /// <summary>The cursor must move at least this far to count (a bumped desk or optical mouse jitter doesn't).</summary>
    public const int MoveThresholdPx = 12;

    /// <summary>
    /// Milliseconds between two <c>GetTickCount</c> values, correct across the 49.7-day wrap-around. An input
    /// time slightly after "now" (read in between, or a clock that runs a little ahead) counts as 0, not as ~49 days.
    /// </summary>
    public static uint IdleMilliseconds(uint nowTick, uint lastInputTick)
    {
        uint d = unchecked(nowTick - lastInputTick);
        return d > int.MaxValue ? 0 : d;
    }

    public static bool ShouldStart(in IdleInputs i)
    {
        if (!i.Enabled || i.Active) return false;
        uint idle = Math.Min(i.SinceInputMs, i.SinceBaselineMs);
        if (idle < (uint)i.IdleMinutes * 60_000u) return false;
        bool userFree = i.Notification is UserNotificationState.AcceptsNotifications or UserNotificationState.QuietTime
            or UserNotificationState.Unknown;
        return userFree && !i.SessionLocked && !i.OwnWindowFullscreen && !i.DialogOpen && !i.OtherAppKeepsDisplayOn;
    }

    public static bool ShouldExit(in ExitInputs e)
    {
        if (e.SinceStartSec < GraceSeconds) return false;
        long d2 = (long)e.CursorDx * e.CursorDx + (long)e.CursorDy * e.CursorDy;
        if (d2 > (long)MoveThresholdPx * MoveThresholdPx) return true;
        // New input without the cursor moving: a key press, click or wheel.
        return e.InputTickChanged && !e.CursorMovedSinceLastPoll;
    }
}
