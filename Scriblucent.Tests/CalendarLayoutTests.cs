using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Controls;

namespace Scriblucent.Tests;

public class CalendarLayoutTests
{
    private sealed class MeasuredChoice : FrameworkElement
    {
        internal int Count;
        protected override Size MeasureOverride(Size available) { Count++; return new Size(140, 32); }
    }

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception error) { failure = error; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Calendar layout check timed out.");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
