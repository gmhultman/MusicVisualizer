using MusicVisualizer.Services;

namespace MusicVisualizer.Tests;

public class IdleDeciderTests
{
    private const uint FiveMinutes = 5 * 60_000;

    /// <summary>Idle long enough, nothing in the way.</summary>
    private static readonly IdleInputs Ready = new(
        Enabled: true, Active: false, SinceInputMs: FiveMinutes, SinceBaselineMs: FiveMinutes, IdleMinutes: 5,
        Notification: UserNotificationState.AcceptsNotifications, SessionLocked: false, OwnWindowFullscreen: false,
        DialogOpen: false, OtherAppKeepsDisplayOn: false);

    [Fact]
    public void Starts_once_idle_for_the_chosen_time_and_not_a_moment_before()
    {
        Assert.True(IdleDecider.ShouldStart(Ready));
        Assert.False(IdleDecider.ShouldStart(Ready with { SinceInputMs = FiveMinutes - 1 }));
    }

    [Fact]
    public void Waits_the_full_time_again_after_the_baseline_resets_even_without_new_input()
    {
        // e.g. just woke from sleep: no input for hours, but the countdown restarted.
        Assert.False(IdleDecider.ShouldStart(Ready with { SinceInputMs = 3 * 60 * 60_000, SinceBaselineMs = 1000 }));
    }

    [Fact]
    public void Never_starts_when_switched_off_or_already_showing()
    {
        Assert.False(IdleDecider.ShouldStart(Ready with { Enabled = false }));
        Assert.False(IdleDecider.ShouldStart(Ready with { Active = true }));
    }

    [Theory]
    [InlineData(UserNotificationState.Busy)]                 // full-screen app or video
    [InlineData(UserNotificationState.RunningD3DFullScreen)] // a game
    [InlineData(UserNotificationState.PresentationMode)]
    [InlineData(UserNotificationState.App)]
    [InlineData(UserNotificationState.NotPresent)]           // locked or a screensaver running
    public void Stays_out_of_the_way_of_full_screen_things(UserNotificationState state)
    {
        Assert.False(IdleDecider.ShouldStart(Ready with { Notification = state }));
    }

    [Theory]
    [InlineData(UserNotificationState.QuietTime)]
    [InlineData(UserNotificationState.Unknown)]
    public void Quiet_hours_or_an_unknown_state_do_not_block_it(UserNotificationState state)
    {
        Assert.True(IdleDecider.ShouldStart(Ready with { Notification = state }));
    }

    [Fact]
    public void Each_other_blocker_stops_it()
    {
        Assert.False(IdleDecider.ShouldStart(Ready with { SessionLocked = true }));
        Assert.False(IdleDecider.ShouldStart(Ready with { OwnWindowFullscreen = true }));
        Assert.False(IdleDecider.ShouldStart(Ready with { DialogOpen = true }));
        Assert.False(IdleDecider.ShouldStart(Ready with { OtherAppKeepsDisplayOn = true })); // a video in a window
    }

    [Fact]
    public void Idle_time_survives_the_tick_count_wrapping_around()
    {
        Assert.Equal(11u, IdleDecider.IdleMilliseconds(5, uint.MaxValue - 5));
        Assert.Equal(1000u, IdleDecider.IdleMilliseconds(3000, 2000));
        // Input stamped a moment after "now" is fresh input, not 49 days of idling.
        Assert.Equal(0u, IdleDecider.IdleMilliseconds(2000, 2016));
    }

    [Fact]
    public void Ignores_everything_during_the_grace_period()
    {
        Assert.False(IdleDecider.ShouldExit(new ExitInputs(0.5, InputTickChanged: true, CursorDx: 500, CursorDy: 0, CursorMovedSinceLastPoll: true)));
    }

    [Fact]
    public void Ignores_a_small_mouse_jitter_but_exits_on_a_real_move()
    {
        Assert.False(IdleDecider.ShouldExit(new ExitInputs(5, InputTickChanged: true, CursorDx: 3, CursorDy: -2, CursorMovedSinceLastPoll: true)));
        Assert.True(IdleDecider.ShouldExit(new ExitInputs(5, InputTickChanged: true, CursorDx: 20, CursorDy: 0, CursorMovedSinceLastPoll: true)));
    }

    [Fact]
    public void Exits_on_a_key_click_or_wheel()
    {
        // New input but the cursor stayed put: not a mouse move.
        Assert.True(IdleDecider.ShouldExit(new ExitInputs(5, InputTickChanged: true, CursorDx: 0, CursorDy: 0, CursorMovedSinceLastPoll: false)));
        Assert.False(IdleDecider.ShouldExit(new ExitInputs(5, InputTickChanged: false, CursorDx: 0, CursorDy: 0, CursorMovedSinceLastPoll: false)));
    }
}
