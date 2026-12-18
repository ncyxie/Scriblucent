using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Behaviors;

namespace Scriblucent.Tests;

public class ToolTipDurationTests
{
    /// <summary>WPF's own tooltip stay (int.MaxValue ms) stops a window's timers once one is overdue;
    /// the app's (an hour) does not, and every control takes it.</summary>
    [Fact]
    public void A_tooltips_stay_no_longer_stops_the_windows_timers()
    {
        bool? ranBesideWpfDefault = null, ranBesideAppDefault = null; int? duration = null; Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                ToolTipDuration.Apply();
                duration = ToolTipService.GetShowDuration(new Button());
                ranBesideWpfDefault = Ticks(int.MaxValue);
                ranBesideAppDefault = Ticks(ToolTipDuration.Milliseconds);
            }
            catch (Exception e) { error = e; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(error);
        Assert.Equal(ToolTipDuration.Milliseconds, duration);
        Assert.False(ranBesideWpfDefault); // the cause, as WPF has it: still there, or this test proves nothing
        Assert.True(ranBesideAppDefault);
    }

    /// <summary>A short timer is left overdue, then a long one starts (as a tooltip's does): does the
    /// short one still tick? Ordinary work ends the wait after 1.5 s either way.</summary>
    private static bool Ticks(int longMilliseconds)
    {
        var dispatcher = Dispatcher.CurrentDispatcher; var ticked = false; var frame = new DispatcherFrame();
        var soon = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1) };
        soon.Tick += (_, _) => { ticked = true; frame.Continue = false; };
        soon.Start();
        Thread.Sleep(30);
        var stay = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(longMilliseconds) };
        stay.Start();
        new Thread(() => { Thread.Sleep(1500); dispatcher.BeginInvoke(() => frame.Continue = false); }) { IsBackground = true }.Start();
        Dispatcher.PushFrame(frame);
        soon.Stop(); stay.Stop();
        return ticked;
    }
}
