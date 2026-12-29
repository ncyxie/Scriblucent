using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Localization;

namespace Scriblucent.Controls;

/// <summary>One day of <see cref="CalendarWeekStrip"/>: its weekday, and the day as the month draws it.</summary>
public sealed class CalendarWeekDay : Button
{
    public static readonly DependencyProperty WeekdayProperty = DependencyProperty.Register(nameof(Weekday), typeof(string), typeof(CalendarWeekDay));
    public static readonly DependencyProperty IsTodayProperty = DependencyProperty.Register(nameof(IsToday), typeof(bool), typeof(CalendarWeekDay));
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(nameof(IsSelected), typeof(bool), typeof(CalendarWeekDay));
    /// <summary>How long the mark under it is: more for more reminders, none for none.</summary>
    public static readonly DependencyProperty MarkWidthProperty = DependencyProperty.Register(nameof(MarkWidth), typeof(double), typeof(CalendarWeekDay));
    public string? Weekday { get => (string?)GetValue(WeekdayProperty); set => SetValue(WeekdayProperty, value); }
    public bool IsToday { get => (bool)GetValue(IsTodayProperty); set => SetValue(IsTodayProperty, value); }
    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
    public double MarkWidth { get => (double)GetValue(MarkWidthProperty); set => SetValue(MarkWidthProperty, value); }
    internal DateTime Date { get; set; }
}

/// <summary>The seven days around a date, with the month's sliding plate under the chosen one.</summary>
public sealed class CalendarWeekStrip : Canvas
{
    private const double PlateTop = 20, PlateSize = 32, Gap = 4;
    private double _step = Wide;
    private const double Wide = 46;
    /// <summary>From one day to the next in a card this wide; closer where what is planned needs the room.</summary>
    internal static double StepIn(double cardWidth) => cardWidth < 620 ? 36 : Wide;
    private readonly CalendarWeekDay[] _days = new CalendarWeekDay[7];
    private readonly SurfaceMaterialBorder _plate;
    private DateTime? _placedWeek;

    private static DependencyProperty Register<T>(string name, T start, FrameworkPropertyMetadataOptions options = FrameworkPropertyMetadataOptions.None)
        => DependencyProperty.Register(name, typeof(T), typeof(CalendarWeekStrip), new FrameworkPropertyMetadata(start, options, (strip, _) => ((CalendarWeekStrip)strip).Fill()));
    public static readonly DependencyProperty SelectedDateProperty = Register(nameof(SelectedDate), DateTime.Today, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty DisplayedDateProperty = Register(nameof(DisplayedDate), DateTime.Today);
    public static readonly DependencyProperty FirstDayOfWeekProperty = Register(nameof(FirstDayOfWeek), DayOfWeek.Sunday);
    public static readonly DependencyProperty DateCountsProperty = Register<IReadOnlyDictionary<DateTime, int>?>(nameof(DateCounts), null);
    public DateTime SelectedDate { get => (DateTime)GetValue(SelectedDateProperty); set => SetValue(SelectedDateProperty, value); }
    public DateTime DisplayedDate { get => (DateTime)GetValue(DisplayedDateProperty); set => SetValue(DisplayedDateProperty, value); }
    public DayOfWeek FirstDayOfWeek { get => (DayOfWeek)GetValue(FirstDayOfWeekProperty); set => SetValue(FirstDayOfWeekProperty, value); }
    public IReadOnlyDictionary<DateTime, int>? DateCounts { get => (IReadOnlyDictionary<DateTime, int>?)GetValue(DateCountsProperty); set => SetValue(DateCountsProperty, value); }

    internal void FitCard(double width)
    {
        if (_step == StepIn(width)) return;
        _step = StepIn(width); _placedWeek = null;
        Space(); Fill();
    }

    public CalendarWeekStrip()
    {
        Height = 56;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);
        _plate = new SurfaceMaterialBorder { Width = PlateSize, Height = PlateSize, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), IsHitTestVisible = false };
        SurfaceMaterial.SetKind(_plate, SurfaceMaterialKind.Tinted);
        _plate.SetResourceReference(Border.BackgroundProperty, "CalendarHoverBackground");
        _plate.SetResourceReference(Border.BorderBrushProperty, "AccentRimBrush");
        SetTop(_plate, PlateTop);
        Children.Add(_plate);
        for (var i = 0; i < _days.Length; i++)
        {
            var day = _days[i] = new CalendarWeekDay { Height = Height };
            day.SetResourceReference(StyleProperty, "CalendarWeekDayStyle");
            day.Click += (_, _) => SetCurrentValue(SelectedDateProperty, day.Date);
            Children.Add(day);
        }
        Space();
        Loaded += (_, _) => { _placedWeek = null; Fill(); };
        Unloaded += (_, _) => SurfaceMotion.Stop(_plate);
    }

    internal static DateTime WeekStart(DateTime date, DayOfWeek first) => date.Date.AddDays(-(((int)date.DayOfWeek - (int)first + 7) % 7));

    private void Space()
    {
        var day = _step - Gap;
        Width = _step * 7 - Gap;
        SetLeft(_plate, (day - PlateSize) / 2);
        for (var i = 0; i < _days.Length; i++) { _days[i].Width = day; SetLeft(_days[i], i * _step); }
    }

    private void Fill()
    {
        if (!IsLoaded) return;
        var start = WeekStart(DisplayedDate, FirstDayOfWeek);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        for (var i = 0; i < _days.Length; i++)
        {
            var day = _days[i]; var date = start.AddDays(i);
            var count = DateCounts?.GetValueOrDefault(date) ?? 0;
            day.Date = date; day.Content = date.Day;
            day.Weekday = culture.DateTimeFormat.GetAbbreviatedDayName(date.DayOfWeek);
            day.IsToday = date == DateTime.Today; day.IsSelected = date == SelectedDate;
            day.MarkWidth = 4 * Math.Min(4, count);
            var name = date.ToString("D", culture) + (count > 0 ? " \u00b7 " + LocalizationService.Count("CalendarReminderCount", count) : "");
            day.ToolTip = name; AutomationProperties.SetName(day, name);
        }
        var chosen = (SelectedDate - start).Days;
        if (chosen is < 0 or > 6) { SurfaceMotion.Stop(_plate); _plate.Visibility = Visibility.Hidden; _placedWeek = null; return; }
        _plate.Visibility = Visibility.Visible;
        // It rests on the whole pixel the day is laid out on: half a pixel apart, its edge and the keyboard's mark would be two outlines.
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX; var place = Math.Round(chosen * _step * scale) / scale;
        var move = UiMotion.ChannelTranslate(_plate, MotionChannel.Selection);
        SurfaceMotion.AnimateTracks(_plate, MotionChannel.Selection, [new(move, TranslateTransform.XProperty, place, true)], 220, UiMotion.InOutSine,
            instant: _placedWeek != start || UiMotion.SuppressChildEntrances);
        _placedWeek = start;
    }
}
