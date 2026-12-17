using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SimplicateTracker
{
    internal sealed class ProjectBookingCatalog
    {
        private readonly List<Project> projects;
        private readonly ILookup<string, DatedOption> options;
        private readonly List<Timetable> timetable;

        internal ProjectBookingCatalog(IEnumerable<Project> projects, IEnumerable<DatedOption> options, IEnumerable<Timetable> timetable)
        {
            this.projects = projects.OrderBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            this.options = options.OrderBy(option => option.Booking.ServiceName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(option => option.Booking.TypeName, StringComparer.CurrentCultureIgnoreCase)
                .ToLookup(option => option.Booking.ProjectId, StringComparer.Ordinal);
            this.timetable = timetable.OrderBy(schedule => schedule.Period.First).ToList();
        }

        internal int? ScheduledMinutes(DateTime date)
        {
            var day = date.Date;
            var schedule = timetable.LastOrDefault(item => item.Period.Covers(day, day));
            if (schedule == null)
                return null;

            var week = ISOWeek.GetWeekOfYear(day) % 2 == 0 ? schedule.EvenWeek : schedule.OddWeek;
            // Simplicate day_1 is Monday, day_7 is Sunday.
            int index = day.DayOfWeek == DayOfWeek.Sunday ? 6 : (int)day.DayOfWeek - 1;
            return week?[index];
        }

        internal List<Project> Projects(DateTime firstDay, DateTime lastDay)
        {
            firstDay = firstDay.Date;
            lastDay = lastDay.Date;
            if (!HasSchedule(firstDay, lastDay))
            {
                return new List<Project>();
            }
            return projects.Where(project => options[project.Id].Any(option => option.Period.Covers(firstDay, lastDay))).ToList();
        }

        internal List<BookingOption> Options(string projectId, DateTime firstDay, DateTime lastDay)
        {
            firstDay = firstDay.Date;
            lastDay = lastDay.Date;
            if (!HasSchedule(firstDay, lastDay))
            {
                return new List<BookingOption>();
            }
            return options[projectId].Where(option => option.Period.Covers(firstDay, lastDay)).Select(option => option.Booking).ToList();
        }

        private bool HasSchedule(DateTime first, DateTime last)
        {
            if (first > last)
            {
                return false;
            }

            DateTime nextDay = first;
            foreach (var schedule in timetable)
            {
                var period = schedule.Period;
                if (period.Last < nextDay)
                {
                    continue;
                }
                if (period.First > nextDay)
                {
                    return false;
                }
                if (period.Last >= last)
                {
                    return true;
                }
                nextDay = period.Last.AddDays(1);
            }
            return false;
        }

        internal sealed record Timetable(BookingPeriod Period, int?[] EvenWeek, int?[] OddWeek);

        internal struct BookingPeriod
        {
            internal readonly DateTime First;
            internal readonly DateTime Last;

            internal BookingPeriod(DateTime first, DateTime last)
            {
                First = first;
                Last = last;
            }

            internal bool Covers(DateTime first, DateTime last)
            {
                return First <= first && Last >= last;
            }
        }

        internal sealed class DatedOption
        {
            internal readonly BookingOption Booking;
            internal readonly BookingPeriod Period;

            internal DatedOption(BookingOption booking, BookingPeriod period)
            {
                Booking = booking;
                Period = period;
            }
        }
    }
}
