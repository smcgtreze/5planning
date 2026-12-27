using System.Globalization;
using Planning.Contracts;

namespace Planning.Client;

internal static class FleetScheduleEditor
{
    internal static int SnapDelta(double deltaPixels)
    {
        const double pixelsPerQuarterHour = 20;
        return (int)(Math.Round(
            deltaPixels / pixelsPerQuarterHour,
            MidpointRounding.AwayFromZero) * 15);
    }

    internal static int SnapTimelineMinute(double x, double width)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));

        var minute = Math.Clamp(x / width * 1440, 0, 1440);
        return (int)(Math.Round(minute / 15, MidpointRounding.AwayFromZero) * 15);
    }

    internal static bool TryResize(
        PlanningAssignment assignment,
        bool resizeStart,
        int deltaMinutes,
        out string error)
    {
        if (!TryParseDateTime(assignment.StartTime, out var start) ||
            !TryParseDateTime(assignment.EndTime, out var end))
        {
            error = "The assignment has invalid schedule times and cannot be resized.";
            return false;
        }

        var resizedStart = resizeStart ? start.AddMinutes(deltaMinutes) : start;
        var resizedEnd = resizeStart ? end : end.AddMinutes(deltaMinutes);
        if (resizedEnd <= resizedStart)
        {
            error = "The assignment must have a positive duration.";
            return false;
        }

        assignment.StartTime = FormatDateTime(resizedStart);
        assignment.EndTime = FormatDateTime(resizedEnd);
        error = string.Empty;
        return true;
    }

    internal static bool TryShiftTimes(
        PlanningAssignment assignment,
        int deltaMinutes,
        out string error)
    {
        var delta = TimeSpan.FromMinutes(deltaMinutes);
        if (!TryShiftDateTime(assignment.StartTime, delta, out var startTime) ||
            !TryShiftDateTime(assignment.EndTime, delta, out var endTime))
        {
            error = "The assignment has invalid schedule times and cannot be moved.";
            return false;
        }

        assignment.StartTime = startTime;
        assignment.EndTime = endTime;
        foreach (var stop in assignment.Stops)
        {
            if (!TryShiftDateTime(stop.ArrivalTime, delta, out var arrivalTime) ||
                !TryShiftDateTime(stop.DepartureTime, delta, out var departureTime))
            {
                error = "A scheduled stop has an invalid time; the assignment was not moved.";
                return false;
            }

            stop.ArrivalTime = arrivalTime;
            stop.DepartureTime = departureTime;
        }

        foreach (var interruption in assignment.Interruptions)
        {
            if (!TryShiftDateTime(interruption.StartTime, delta, out var start) ||
                !TryShiftDateTime(interruption.EndTime, delta, out var end))
            {
                error = "An interruption has an invalid time; the assignment was not moved.";
                return false;
            }

            interruption.StartTime = start;
            interruption.EndTime = end;
        }

        foreach (var load in assignment.PassengerLoads)
        {
            if (!TryShiftDateTime(load.StartTime, delta, out var start) ||
                !TryShiftDateTime(load.EndTime, delta, out var end))
            {
                error = "A passenger-load interval has an invalid time; the assignment was not moved.";
                return false;
            }

            load.StartTime = start;
            load.EndTime = end;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryShiftDateTime(string value, TimeSpan delta, out string shifted)
    {
        if (string.IsNullOrEmpty(value))
        {
            shifted = value;
            return true;
        }

        if (!TryParseDateTime(value, out var parsed))
        {
            shifted = value;
            return false;
        }

        shifted = FormatDateTime(parsed.Add(delta));
        return true;
    }

    private static bool TryParseDateTime(string value, out DateTime parsed) =>
        DateTime.TryParseExact(
            value,
            "yyyy-MM-dd'T'HH:mm",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out parsed);

    private static string FormatDateTime(DateTime value) =>
        value.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
}
