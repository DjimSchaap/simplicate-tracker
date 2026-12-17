using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace SimplicateTracker
{
    public sealed partial class SimplicateApi
    {
        private const int ProjectServiceBatchSize = 75;
        private const int ProjectServiceFilterLength = 3500;

        internal async Task<ProjectBookingCatalog> GetProjectBookingCatalogAsync(string employeeId)
        {
            RequireId(employeeId, "Select a Simplicate employee.");
            var results = await Task.WhenAll(
                GetCollectionAsync("projects/project?select=id,name,project_number,employees.,teams."),
                GetCollectionAsync("hrm/timetable?q[employee.id]=" + Escape(employeeId) +
                    "&select=id,employee.,start_date,end_date,even_week.,odd_week.")
            ).ConfigureAwait(false);

            var projectRows = results[0].Where(row => Text(row, "id").Length > 0 && Text(row, "name").Length > 0).ToList();
            var timetable = ReadTimetable(results[1], employeeId).ToList();
            if (timetable.Count == 0 || projectRows.Count == 0)
            {
                return new ProjectBookingCatalog(new Project[0], new ProjectBookingCatalog.DatedOption[0], timetable);
            }

            var teamIds = new HashSet<string>(StringComparer.Ordinal);
            if (projectRows.Any(row => !MemberIds(row, "employees").Contains(employeeId) && MemberIds(row, "teams").Any()))
            {
                var teams = await GetCollectionAsync("hrm/team?select=id,employees.").ConfigureAwait(false);
                teamIds.UnionWith(teams.Where(team => MemberIds(team, "employees").Contains(employeeId)).Select(team => Text(team, "id")));
            }

            var projects = projectRows.Where(row => MayBookProject(row, employeeId, teamIds)).Select(ReadProject).ToList();
            var options = await GetProjectServiceOptionsAsync(projects.Select(project => project.Id)).ConfigureAwait(false);
            return new ProjectBookingCatalog(projects, options, timetable);
        }

        private async Task<List<ProjectBookingCatalog.DatedOption>> GetProjectServiceOptionsAsync(IEnumerable<string> projectIds)
        {
            const string fields = "id,name,project_id,track_hours,write_hours_start_date,write_hours_end_date,canonical_dates.,hour_types.";
            var options = new List<ProjectBookingCatalog.DatedOption>();
            foreach (List<string> batch in ProjectIdBatches(projectIds.Distinct(StringComparer.Ordinal)))
            {
                var ids = new HashSet<string>(batch, StringComparer.Ordinal);
                string query = "projects/service?q[project_id][in]=" + string.Join(",", batch.Select(Escape)) +
                    "&q[track_hours]=true&select=" + fields;
                var rows = await GetCollectionAsync(query).ConfigureAwait(false);
                options.AddRange(ReadDatedBookingOptions(rows.Where(row => ids.Contains(Text(row, "project_id")))));
            }
            return options;
        }

        private static IEnumerable<List<string>> ProjectIdBatches(IEnumerable<string> ids)
        {
            var batch = new List<string>();
            int length = 0;
            foreach (string id in ids)
            {
                if (id.Length > ProjectServiceFilterLength)
                {
                    throw UnreadableResponse();
                }
                int encodedLength = Escape(id).Length;
                if (encodedLength > ProjectServiceFilterLength)
                {
                    throw UnreadableResponse();
                }
                if (batch.Count == ProjectServiceBatchSize || (batch.Count > 0 && length + 1 + encodedLength > ProjectServiceFilterLength))
                {
                    yield return batch;
                    batch = new List<string>();
                    length = 0;
                }
                length += (batch.Count == 0 ? 0 : 1) + encodedLength;
                batch.Add(id);
            }
            if (batch.Count > 0)
            {
                yield return batch;
            }
        }

        private static bool MayBookProject(IDictionary<string, object> row, string employeeId, HashSet<string> teamIds)
        {
            return (HasNoMembers(Value(row, "employees")) && HasNoMembers(Value(row, "teams"))) ||
                MemberIds(row, "employees").Contains(employeeId) || MemberIds(row, "teams").Any(teamIds.Contains);
        }

        private static bool HasNoMembers(object value)
        {
            var members = value as IList;
            return value == null || (members != null && members.Count == 0);
        }

        private static IEnumerable<string> MemberIds(IDictionary<string, object> row, string key)
        {
            return Objects(Value(row, key)).Select(member => Text(member, "id")).Where(id => id.Length > 0);
        }

        private static Project ReadProject(IDictionary<string, object> row)
        {
            return new Project { Id = Text(row, "id"), Name = Text(row, "name"), Number = Text(row, "project_number") };
        }

        private static IEnumerable<ProjectBookingCatalog.Timetable> ReadTimetable(IEnumerable<IDictionary<string, object>> rows, string employeeId)
        {
            foreach (var row in rows)
            {
                string firstDay = Text(row, "start_date");
                ProjectBookingCatalog.BookingPeriod period;
                if (Text(Object(row, "employee"), "id") == employeeId && firstDay.Length != 0 &&
                    TryBookingPeriod(firstDay, Text(row, "end_date"), out period))
                {
                    var even = ReadWeekMinutes(Object(row, "even_week"));
                    var odd = ReadWeekMinutes(Object(row, "odd_week"));
                    yield return new ProjectBookingCatalog.Timetable(period, even, odd ?? even);
                }
            }
        }

        private static int?[] ReadWeekMinutes(IDictionary<string, object> week)
        {
            if (week == null || week.Count == 0)
                return null;

            var minutes = new int?[7];
            for (int day = 1; day <= 7; day++)
            {
                var hours = Text(Object(week, "day_" + day), "hours");
                if (decimal.TryParse(hours, NumberStyles.Float, Invariant, out var value) && value >= 0 && value <= 24)
                    minutes[day - 1] = (int)Math.Round(value * 60, MidpointRounding.AwayFromZero);
            }
            return minutes;
        }

        private static IEnumerable<ProjectBookingCatalog.DatedOption> ReadDatedBookingOptions(IEnumerable<IDictionary<string, object>> services)
        {
            foreach (var service in services)
            {
                var registrationDates = Object(Object(service, "canonical_dates"), "registration_time_frame");
                string firstDay = RegistrationBound(registrationDates, "start_date", service, "write_hours_start_date");
                string lastDay = RegistrationBound(registrationDates, "end_date", service, "write_hours_end_date");
                ProjectBookingCatalog.BookingPeriod period;
                if (!TryBookingPeriod(firstDay, lastDay, out period))
                {
                    continue;
                }
                foreach (BookingOption option in ReadServiceBookingOptions(service))
                {
                    yield return new ProjectBookingCatalog.DatedOption(option, period);
                }
            }
        }

        private static string RegistrationBound(IDictionary<string, object> dates, string bound, IDictionary<string, object> service, string legacyBound)
        {
            return dates != null && dates.ContainsKey(bound) ? Text(dates, bound) : Text(service, legacyBound);
        }

        private static bool TryBookingPeriod(string start, string end, out ProjectBookingCatalog.BookingPeriod period)
        {
            DateTime first = DateTime.MinValue.Date;
            DateTime last = DateTime.MaxValue.Date;
            bool valid = (start.Length == 0 || TryDate(start, out first)) &&
                (end.Length == 0 || TryDate(end, out last)) && first <= last;
            period = new ProjectBookingCatalog.BookingPeriod(first, last);
            return valid;
        }

        private static IEnumerable<BookingOption> ReadServiceBookingOptions(IDictionary<string, object> service)
        {
            string projectId = Text(service, "project_id");
            string serviceId = Text(service, "id");
            if (projectId.Length == 0 || serviceId.Length == 0 || !Flag(service, "track_hours"))
            {
                yield break;
            }
            string serviceName = Text(service, "name");
            foreach (var serviceType in Objects(Value(service, "hour_types")))
            {
                var type = Object(serviceType, "hourstype");
                string id = Text(type, "id");
                string kind = Text(type, "type");
                if (id.Length > 0 && !Flag(type, "blocked") && (kind.Length == 0 || kind == "normal"))
                {
                    yield return new BookingOption
                    {
                        ProjectId = projectId,
                        ServiceId = serviceId,
                        ServiceName = serviceName,
                        TypeId = id,
                        TypeName = Text(type, "label")
                    };
                }
            }
        }
    }
}
