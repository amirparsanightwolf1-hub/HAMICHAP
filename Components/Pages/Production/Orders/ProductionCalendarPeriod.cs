using System.Globalization;

namespace HamiChap_MES_ERP.Components.Pages.Production.Orders;

public sealed class ProductionCalendarPeriod
{
    internal static readonly PersianCalendar Persian = new();

    public enum CalendarView { Month, Week, Day }

    public CalendarView View { get; set; }
    public DateTime Date { get; set; } = DateTime.Today;

    public IReadOnlyList<DateTime> MonthDates => WeekStartingOn(
        new DateTime(Persian.GetYear(Date), Persian.GetMonth(Date), 1, Persian), 42);

    public IReadOnlyList<DateTime> VisibleDates => View == CalendarView.Day
        ? new[] { Date.Date }
        : WeekStartingOn(Date, 7);

    public string Title => View switch
    {
        CalendarView.Month => $"{Persian.GetYear(Date):0000}/{Persian.GetMonth(Date):00}",
        CalendarView.Week => $"{FormatDate(VisibleDates[0])} – {FormatDate(VisibleDates[^1])}",
        _ => FormatDate(Date)
    };

    public void Move(int direction)
    {
        Date = View switch
        {
            CalendarView.Month => Persian.AddMonths(Date, direction),
            CalendarView.Week => Date.AddDays(7 * direction),
            _ => Date.AddDays(direction)
        };
    }

    private static DateTime[] WeekStartingOn(DateTime date, int count)
    {
        var offset = ((int)date.DayOfWeek + 1) % 7;
        var saturday = date.Date.AddDays(-offset);
        return Enumerable.Range(0, count).Select(day => saturday.AddDays(day)).ToArray();
    }

    public static string FormatDate(DateTime date) =>
        $"{Persian.GetYear(date):0000}/{Persian.GetMonth(date):00}/{Persian.GetDayOfMonth(date):00}";

    public static string ShiftClass(int hour) =>
        hour < 8 || hour >= 22 ? "night" :
        hour >= 17 ? "overtime" :
        hour == 13 ? "break" : "work";
}
