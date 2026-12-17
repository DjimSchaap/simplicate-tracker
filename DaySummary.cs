using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SimplicateTracker
{
    internal static class DaySummary
    {
        internal static int ActiveMinutes(DateTime date, RunningTimer activeTimer, DateTimeOffset now)
        {
            var interval = ActiveInterval(date, activeTimer?.StartedAt, now);
            return interval.HasValue ? (int)(interval.Value.End - interval.Value.Start).TotalMinutes : 0;
        }

        private static (DateTimeOffset Start, DateTimeOffset End)? ActiveInterval(DateTime date, DateTimeOffset? started, DateTimeOffset now)
        {
            if (!started.HasValue || started.Value >= now)
                return null;

            var day = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
            DateTimeOffset midnight = TimeZoneInfo.ConvertTimeToUtc(day, TrackerClock.Amsterdam);
            DateTimeOffset tomorrow = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1), TrackerClock.Amsterdam);
            var start = started.Value > midnight ? started.Value : midnight;
            var end = now < tomorrow ? now : tomorrow;
            return start < end ? (start, end) : null;
        }

        internal static HourEntry ActiveRange(DateTime date, RunningTimer activeTimer, DateTimeOffset now)
        {
            var interval = ActiveInterval(date, activeTimer?.CalendarStart, now);
            if (!interval.HasValue)
                return null;

            var zone = TrackerClock.Amsterdam;
            var from = TimeZoneInfo.ConvertTime(interval.Value.Start, zone);
            var to = TimeZoneInfo.ConvertTime(interval.Value.End, zone);
            var start = FloorMinute(from.DateTime);
            var end = CeilingMinute(to.DateTime);
            // A timer crossing the autumn clock change occupies both copies of the repeated hour.
            if (from.Offset > to.Offset)
            {
                if (zone.IsAmbiguousTime(from.DateTime))
                    start = from.Date.AddHours(from.Hour);
                if (zone.IsAmbiguousTime(to.DateTime))
                    end = to.Date.AddHours(to.Hour + 1);
            }

            const string format = "yyyy-MM-dd HH:mm:ss";
            return new HourEntry
            {
                WorkDate = date.Date,
                IsTimeDefined = true,
                Minutes = (int)(end - start).TotalMinutes,
                StartDate = start.ToString(format, CultureInfo.InvariantCulture),
                EndDate = end.ToString(format, CultureInfo.InvariantCulture)
            };
        }

        internal static List<(DateTime Start, DateTime End)> Gaps(DateTime date, IEnumerable<HourEntry> entries,
            RunningTimer activeTimer, DateTimeOffset now)
        {
            var day = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
            var tomorrow = day.AddDays(1);
            var active = ActiveRange(day, activeTimer, now);
            if (active != null)
                entries = entries.Append(active);

            var ranges = new List<(DateTime Start, DateTime End)>();
            foreach (var entry in entries)
            {
                if (!entry.IsTimeDefined || !SimplicateApi.TryCalendarTimestamp(entry.StartDate, out var start) ||
                    !SimplicateApi.TryCalendarTimestamp(entry.EndDate, out var end) ||
                    start >= end || start >= tomorrow || end <= day)
                    continue;

                // The editor accepts whole minutes. Keep partial minutes inside the occupied range.
                ranges.Add((start < day ? day : FloorMinute(start), end > tomorrow ? tomorrow : CeilingMinute(end)));
            }

            var gaps = new List<(DateTime Start, DateTime End)>();
            DateTime? coveredUntil = null;
            foreach (var range in ranges.OrderBy(item => item.Start))
            {
                if (coveredUntil.HasValue && range.Start > coveredUntil.Value)
                    gaps.Add((coveredUntil.Value, range.Start));
                if (!coveredUntil.HasValue || range.End > coveredUntil.Value)
                    coveredUntil = range.End;
            }
            return gaps;
        }

        private static DateTime FloorMinute(DateTime time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMinute));

        private static DateTime CeilingMinute(DateTime time)
        {
            long remainder = time.Ticks % TimeSpan.TicksPerMinute;
            return remainder == 0 ? time : time.AddTicks(TimeSpan.TicksPerMinute - remainder);
        }
    }
}
