using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SimplicateTracker
{
    public sealed class Project
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Number { get; set; }

        public override string ToString()
        {
            return string.IsNullOrEmpty(Number) ? Name : Name + " · " + Number;
        }
    }

    public sealed class BookingOption
    {
        public string ProjectId { get; set; }
        public string ServiceId { get; set; }
        public string ServiceName { get; set; }
        public string TypeId { get; set; }
        public string TypeName { get; set; }

        public override string ToString()
        {
            return ServiceName + " · " + TypeName;
        }
    }

    public sealed class Employee
    {
        public string Id { get; set; }
        public string Name { get; set; }

        public override string ToString()
        {
            return string.IsNullOrWhiteSpace(Name) ? Id : Name;
        }
    }

    public sealed class HourEntry
    {
        public string Id { get; set; }
        public string ProjectId { get; set; }
        public string ProjectName { get; set; }
        public string ServiceId { get; set; }
        public string ServiceName { get; set; }
        public string TypeId { get; set; }
        public string TypeName { get; set; }
        public string Note { get; set; }
        public string Source { get; set; }
        public DateTime WorkDate { get; set; }
        public int Minutes { get; set; }
        public bool IsLeave { get; set; }
        public bool IsAbsence { get; set; }
        public bool IsEditable { get; set; }
        public bool IsDeletable { get; set; }
        public string EditReason { get; set; }
        public bool IsTimeDefined { get; set; }
        public string StartDate { get; set; }
        public string EndDate { get; set; }

        internal bool CanChangeBooking => IsEditable && !IsLeave && !IsAbsence;

        internal bool SameBooking(HourEntry other) =>
            ProjectId == other.ProjectId && ServiceId == other.ServiceId && TypeId == other.TypeId;

        internal HourEntry Copy() => (HourEntry)MemberwiseClone();
    }

    public sealed class SimplicateApiException : Exception
    {
        public bool WriteMayHaveSucceeded { get; private set; }
        public int StatusCode { get; private set; }

        public SimplicateApiException(string message, int statusCode, bool writeMayHaveSucceeded)
            : base(message)
        {
            StatusCode = statusCode;
            WriteMayHaveSucceeded = writeMayHaveSucceeded;
        }
    }

    public sealed partial class SimplicateApi : IDisposable
    {
        private const string HoursPath = "hours/hours";
        private const string DateFormat = "yyyy-MM-dd";
        private const int PageSize = 100;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private const string TenantLabel = "[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?";
        private static readonly Regex ShortTenant = new Regex(@"\A" + TenantLabel + @"\z");
        private static readonly Regex TenantHost = new Regex(@"\A(?:https://)?(" + TenantLabel + @"\.simplicate\.(?:nl|app))/?\z");
        private static readonly Regex ApiDateTime = new Regex(@"\A(\d{4}-\d{2}-\d{2})([ T])\d{2}:\d{2}(:\d{2})?(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})?\z");
        private readonly HttpClient client;

        public SimplicateApi(string tenant, string apiKey, string apiSecret)
            : this(tenant, apiKey, apiSecret, null)
        {
        }

        public SimplicateApi(string tenant, string apiKey, string apiSecret, HttpMessageHandler handler)
        {
            string host = NormalizeTenant(tenant);
            if (!IsCredential(apiKey) || !IsCredential(apiSecret))
            {
                throw new ArgumentException("Enter a valid Simplicate API key and secret.");
            }

            client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            client.BaseAddress = new Uri("https://" + host + "/api/v2/", UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(25);
            client.DefaultRequestHeaders.Add("Authentication-Key", apiKey.Trim());
            client.DefaultRequestHeaders.Add("Authentication-Secret", apiSecret.Trim());
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        public static string NormalizeTenant(string value)
        {
            string tenant = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (ShortTenant.IsMatch(tenant))
            {
                return tenant + ".simplicate.nl";
            }

            Match match = TenantHost.Match(tenant);
            if (!match.Success)
            {
                throw new ArgumentException("Enter your Simplicate tenant, such as company.simplicate.nl or company.simplicate.app.");
            }

            return match.Groups[1].Value;
        }

        public async Task<List<Project>> GetProjectsAsync()
        {
            var rows = await GetCollectionAsync("projects/project?select=id,name,project_number").ConfigureAwait(false);
            return rows.Select(ReadProject).Where(project => project.Id.Length > 0 && project.Name.Length > 0)
              .OrderBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public async Task<List<BookingOption>> GetBookingOptionsAsync(string projectId, DateTime workDate)
        {
            RequireId(projectId, "Select a Simplicate project.");
            string query = "projects/service?q[project_id]=" + Escape(projectId) +
                "&select=id,name,project_id,track_hours,write_hours_start_date,write_hours_end_date,hour_types.";
            var services = await GetCollectionAsync(query).ConfigureAwait(false);
            var options = new List<BookingOption>();

            foreach (var service in services)
            {
                DateTime firstDate;
                DateTime lastDate;
                if (Text(service, "project_id") != projectId ||
                    (TryDate(Text(service, "write_hours_start_date"), out firstDate) && workDate.Date < firstDate) ||
                    (TryDate(Text(service, "write_hours_end_date"), out lastDate) && workDate.Date > lastDate))
                {
                    continue;
                }

                options.AddRange(ReadServiceBookingOptions(service));
            }

            return options.OrderBy(option => option.ServiceName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(option => option.TypeName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public async Task<List<Employee>> GetEmployeesAsync()
        {
            var rows = await GetCollectionAsync("hrm/employee?select=id,name").ConfigureAwait(false);
            return rows.Select(row => new Employee { Id = Text(row, "id"), Name = Text(row, "name") })
                .Where(employee => employee.Id.Length > 0 && employee.Name.Length > 0)
                .OrderBy(employee => employee.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public Task<List<HourEntry>> GetHoursAsync(string employeeId, DateTime workDate) =>
            GetHoursForDaysAsync(employeeId, workDate.Date, 1);

        internal Task<List<HourEntry>> GetWeekHoursAsync(string employeeId, DateTime monday) =>
            GetHoursForDaysAsync(employeeId, monday.Date, 7);

        private async Task<List<HourEntry>> GetHoursForDaysAsync(string employeeId, DateTime firstDay, int dayCount)
        {
            RequireId(employeeId, "Select a Simplicate employee.");
            DateTime endExclusive = firstDay.AddDays(dayCount);
            string query = HoursPath + "?q[employee.id]=" + Escape(employeeId) +
                "&q[start_date][ge]=" + Escape(SqlTimestamp(firstDay)) +
                "&q[start_date][lt]=" + Escape(SqlTimestamp(endExclusive)) +
                "&select=id,source,start_date,end_date,is_time_defined,hours,duration_in_minutes,note,employee.,project.,projectservice.,type.,leave_id,absence_id,locked,is_editable,is_deletable";
            var rows = await GetCollectionAsync(query).ConfigureAwait(false);
            var hours = new List<HourEntry>();
            foreach (var row in rows)
            {
                DateTime actualDate;
                string start = Text(row, "start_date");
                if (Text(Object(row, "employee"), "id") != employeeId ||
                    !TryDate(start, out actualDate) || actualDate < firstDay || actualDate >= endExclusive)
                {
                    continue;
                }

                var project = Object(row, "project");
                var service = Object(row, "projectservice");
                var type = Object(row, "type");
                string category = Text(type, "type");
                bool isAbsence = !string.IsNullOrWhiteSpace(Value(row, "absence_id") as string) || category == "absence";
                bool isLeave = !isAbsence && (!string.IsNullOrWhiteSpace(Value(row, "leave_id") as string) || category == "leave");
                var editability = Object(row, "is_editable");
                var reason = Object(editability, "reason");
                bool isProjectHour = Text(project, "id").Length > 0 && Text(service, "id").Length > 0 && Text(type, "id").Length > 0;
                bool isEditable = isProjectHour && !Flag(row, "locked") && Flag(editability, "value");
                string editReason = Text(reason, "translated_message");
                if (editReason.Length == 0)
                {
                    editReason = Text(reason, "message");
                }

                hours.Add(new HourEntry
                {
                    Id = Text(row, "id"),
                    ProjectId = Text(project, "id"),
                    ProjectName = Text(project, "name"),
                    ServiceId = Text(service, "id"),
                    ServiceName = Text(service, "name"),
                    TypeId = Text(type, "id"),
                    TypeName = Text(type, "label"),
                    Note = Text(row, "note"),
                    Source = Text(row, "source"),
                    WorkDate = actualDate,
                    Minutes = Minutes(row),
                    IsLeave = isLeave,
                    IsAbsence = isAbsence,
                    IsEditable = isEditable,
                    IsDeletable = isProjectHour && !isLeave && !isAbsence && !Flag(row, "locked") &&
                        Flag(Object(row, "is_deletable"), "value"),
                    EditReason = !isEditable && editReason.Length == 0 ? "This entry cannot be edited in the tracker." : editReason,
                    IsTimeDefined = Flag(row, "is_time_defined"),
                    StartDate = start,
                    EndDate = Text(row, "end_date")
                });
            }

            return hours.OrderBy(hour => hour.StartDate, StringComparer.Ordinal).ToList();
        }

        public async Task CreateHoursAsync(string employeeId, HourEntry entry)
        {
            ValidateHours(employeeId, entry);
            RequireId(entry.ProjectId, "Select a Simplicate project.");
            RequireId(entry.ServiceId, "Select a Simplicate project service.");
            RequireId(entry.TypeId, "Select a Simplicate hour type.");

            var body = new Dictionary<string, object>
            {
                { "source", "timer" },
                { "employee_id", employeeId },
                { "project_id", entry.ProjectId },
                { "projectservice_id", entry.ServiceId },
                { "type_id", entry.TypeId },
                { "start_date", entry.IsTimeDefined ? entry.StartDate : entry.WorkDate.ToString(DateFormat, Invariant) },
                { "is_time_defined", entry.IsTimeDefined },
                { "hours", entry.Minutes / 60m },
                { "duration_in_minutes", entry.Minutes },
                { "note", entry.Note ?? string.Empty }
            };
            if (entry.IsTimeDefined)
                body.Add("end_date", entry.EndDate);

            await SendAsync(HttpMethod.Post, HoursPath, body).ConfigureAwait(false);
        }

        public async Task UpdateHoursAsync(string employeeId, HourEntry entry, HourEntry original = null, IEnumerable<HourEntry> calendarBlockers = null)
        {
            ValidateHours(employeeId, entry);
            RequireId(entry.Id, "Select a Simplicate hour entry.");
            var hours = await GetHoursAsync(employeeId, entry.WorkDate).ConfigureAwait(false);
            var current = hours.FirstOrDefault(hour => hour.Id == entry.Id);
            if (current == null || !current.IsEditable)
            {
                throw new SimplicateApiException("This entry is no longer editable on the selected day. Refresh the overview.", 0, false);
            }

            var changes = new Dictionary<string, object>();
            // The project, service and hour type form one selection. Time-only corrections can omit all three.
            bool hasBooking = entry.ProjectId != null || entry.ServiceId != null || entry.TypeId != null;
            if (hasBooking && !entry.SameBooking(current) && (original == null || !entry.SameBooking(original)))
            {
                if (!current.CanChangeBooking || original?.CanChangeBooking == false)
                    throw new SimplicateApiException("The booking on this entry cannot be changed.", 0, false);
                if (original != null && !current.SameBooking(original))
                    throw EditedElsewhere();
                RequireId(entry.ProjectId, "Select a Simplicate project.");
                RequireId(entry.ServiceId, "Select a Simplicate project service.");
                RequireId(entry.TypeId, "Select a Simplicate hour type.");
                changes.Add("project_id", entry.ProjectId);
                changes.Add("projectservice_id", entry.ServiceId);
                changes.Add("type_id", entry.TypeId);
            }

            string requestedNote = NormalizeNote(entry.Note);
            string currentNote = NormalizeNote(current.Note);
            if (requestedNote != currentNote && (original == null || requestedNote != NormalizeNote(original.Note)))
            {
                if (original != null && currentNote != NormalizeNote(original.Note))
                    throw EditedElsewhere();
                changes.Add("note", entry.Note ?? string.Empty);
            }

            bool changeTimes = original != null && entry.IsTimeDefined && !SameCalendarRange(original, entry);
            if (changeTimes)
            {
                string endDate = entry.EndDate;
                if (!original.IsTimeDefined && string.IsNullOrEmpty(endDate))
                    endDate = ChangedEndDate(entry.StartDate, entry.Minutes);

                bool alreadySaved = current.IsTimeDefined && current.Minutes == entry.Minutes &&
                    SameCalendarTimestamp(current.StartDate, entry.StartDate) && SameCalendarTimestamp(current.EndDate, endDate);
                if (!alreadySaved)
                {
                    if (current.Minutes != original.Minutes || !SameCalendarRange(current, original))
                        throw EditedElsewhere();

                    ValidateCalendarRange(entry, endDate);
                    if (calendarBlockers != null && TrackerRounding.Overlaps(entry, hours.Where(hour => hour.Id != entry.Id).Concat(calendarBlockers)))
                        throw new SimplicateApiException("Another entry overlaps that time. Refresh the overview before trying again.", 0, false);
                    changes.Add("is_time_defined", true);
                    changes.Add("start_date", entry.StartDate);
                    changes.Add("end_date", endDate);
                    changes.Add("hours", entry.Minutes / 60m);
                    changes.Add("duration_in_minutes", entry.Minutes);
                }
            }
            else if (current.Minutes != entry.Minutes && (original == null || entry.Minutes != original.Minutes))
            {
                if (original != null && (current.Minutes != original.Minutes || !SameCalendarRange(current, original)))
                    throw EditedElsewhere();
                changes.Add("hours", entry.Minutes / 60m);
                changes.Add("duration_in_minutes", entry.Minutes);
                if (current.IsTimeDefined)
                {
                    changes.Add("start_date", current.StartDate);
                    changes.Add("end_date", ChangedEndDate(current.StartDate, entry.Minutes));
                }
            }

            if (changes.Count > 0)
            {
                await SendAsync(HttpMethod.Put, HoursPath + "/" + Escape(entry.Id), changes).ConfigureAwait(false);
            }
        }

        internal async Task DeleteHoursAsync(string employeeId, HourEntry original)
        {
            RequireId(original.Id, "Select a saved time entry.");
            var hours = await GetHoursAsync(employeeId, original.WorkDate).ConfigureAwait(false);
            var current = hours.FirstOrDefault(entry => entry.Id == original.Id);
            if (!original.IsDeletable || current == null || !current.IsDeletable)
                throw new SimplicateApiException("This time entry is no longer available for deletion. Refresh the overview.", 0, false);

            if (!current.SameBooking(original) || current.Minutes != original.Minutes ||
                !SameCalendarRange(current, original) || NormalizeNote(current.Note) != NormalizeNote(original.Note))
                throw EditedElsewhere();

            await SendAsync(HttpMethod.Delete, HoursPath + "/" + Escape(original.Id), null).ConfigureAwait(false);
        }

        public void Dispose()
        {
            client.Dispose();
        }

        private async Task<List<IDictionary<string, object>>> GetCollectionAsync(string query)
        {
            var rows = new List<IDictionary<string, object>>();
            var pageStarts = new HashSet<string>(StringComparer.Ordinal);
            for (int offset = 0; ; offset += PageSize)
            {
                string pageQuery = query + "&sort=id&limit=" + PageSize.ToString(Invariant) + "&offset=" + offset.ToString(Invariant);
                var root = await SendAsync(HttpMethod.Get, pageQuery, null).ConfigureAwait(false);
                object rawRows = Value(root, "data");
                if (!(rawRows is IList))
                {
                    throw UnreadableResponse();
                }

                var page = Objects(rawRows).ToList();
                if (page.Count > 0 && !pageStarts.Add(Text(page[0], "id")))
                {
                    throw new SimplicateApiException("Simplicate repeated a results page. Refresh and try again.", 0, false);
                }

                rows.AddRange(page);
                if (page.Count < PageSize)
                {
                    return rows;
                }
            }
        }

        private async Task<IDictionary<string, object>> SendAsync(HttpMethod method, string path, Dictionary<string, object> body)
        {
            bool isWrite = method != HttpMethod.Get;
            using (var request = new HttpRequestMessage(method, path))
            {
                if (body != null)
                {
                    request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                }

                try
                {
                    using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            throw ResponseError((int)response.StatusCode, isWrite);
                        }

                        if (isWrite)
                        {
                            return null;
                        }

                        string content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        return ApiJson.ParseObject(content, 8 * 1024 * 1024);
                    }
                }
                catch (HttpRequestException)
                {
                    throw new SimplicateApiException("The tracker could not connect to Simplicate.", 0, isWrite);
                }
                catch (OperationCanceledException)
                {
                    throw new SimplicateApiException("The Simplicate request timed out. Check your connection.", 0, isWrite);
                }
                catch (JsonException)
                {
                    throw UnreadableResponse();
                }
                catch (ArgumentException)
                {
                    throw UnreadableResponse();
                }
                catch (InvalidOperationException)
                {
                    throw UnreadableResponse();
                }
            }
        }

        private static SimplicateApiException ResponseError(int statusCode, bool isWrite)
        {
            string message;
            switch (statusCode)
            {
                case 401:
                case 403:
                    message = "Simplicate denied access. Check the API key, its expiry date and the user's permissions.";
                    break;
                case 404:
                    message = "Simplicate could not find this item. Check the tenant and refresh your selections.";
                    break;
                case 429:
                    message = "Simplicate received too many requests. Wait briefly and try again.";
                    break;
                default:
                    if (statusCode >= 300 && statusCode < 400)
                    {
                        message = "Simplicate redirected the request. Enter the tenant hostname shown when you sign in.";
                    }
                    else if (statusCode == 408 || statusCode >= 500)
                    {
                        message = "Simplicate could not confirm the request (HTTP " + statusCode.ToString(Invariant) + ").";
                    }
                    else
                    {
                        message = "Simplicate rejected the request (HTTP " + statusCode.ToString(Invariant) + ").";
                        if (isWrite)
                        {
                            message += " Check the date, booking permissions and minimum time settings.";
                        }
                    }
                    break;
            }

            return new SimplicateApiException(message, statusCode, isWrite && (statusCode == 408 || statusCode >= 500));
        }

        private static SimplicateApiException UnreadableResponse()
        {
            return new SimplicateApiException("Simplicate returned an unexpected response. Check the tenant hostname and try again.", 0, false);
        }

        private static void ValidateHours(string employeeId, HourEntry entry)
        {
            RequireId(employeeId, "Select a Simplicate employee.");
            if (entry == null || entry.WorkDate.Date == DateTime.MinValue.Date || entry.Minutes < 1)
            {
                throw new SimplicateApiException("Enter a work date and at least one minute.", 0, false);
            }

            if (entry.Note != null && entry.Note.Length > 1000)
            {
                throw new SimplicateApiException("Keep the description to 1000 characters or fewer.", 0, false);
            }
        }

        private static void RequireId(string id, string message)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new SimplicateApiException(message, 0, false);
            }
        }

        internal static bool IsCredential(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value.Trim().All(character => character > ' ' && character < 127);
        }

        internal static string NormalizeNote(string value)
        {
            return (value ?? string.Empty).Replace("\r\n", "\n");
        }

        internal static bool SameClockTime(string left, string right)
        {
            const int minuteLength = 16;
            return string.Equals(left, right, StringComparison.Ordinal) ||
                (left != null && right != null && left.Length >= minuteLength && right.Length >= minuteLength &&
                left.Substring(0, minuteLength).Replace('T', ' ') == right.Substring(0, minuteLength).Replace('T', ' '));
        }

        internal static bool SameCalendarRange(HourEntry left, HourEntry right)
        {
            return left.IsTimeDefined == right.IsTimeDefined &&
                (!left.IsTimeDefined || (SameCalendarTimestamp(left.StartDate, right.StartDate) && SameCalendarTimestamp(left.EndDate, right.EndDate)));
        }

        private static bool SameCalendarTimestamp(string left, string right)
        {
            DateTime first;
            DateTime second;
            return string.Equals(left, right, StringComparison.Ordinal) ||
                (TryCalendarTimestamp(left, out first) && TryCalendarTimestamp(right, out second) && first == second);
        }

        private static void ValidateCalendarRange(HourEntry entry, string endDate)
        {
            DateTime start;
            DateTime end;
            if (!TryCalendarMinute(entry.StartDate, out start) || !TryCalendarMinute(endDate, out end) ||
                start.Date != entry.WorkDate.Date || end > entry.WorkDate.Date.AddDays(1) ||
                end - start != TimeSpan.FromMinutes(entry.Minutes))
                throw new SimplicateApiException("Enter a start and end time on the original work date.", 0, false);
        }

        internal static bool TryCalendarMinute(string value, out DateTime timestamp)
        {
            string minute = value != null && value.Length >= 16 ? value.Substring(0, 16).Replace('T', ' ') : string.Empty;
            return DateTime.TryParseExact(minute, "yyyy-MM-dd HH:mm", Invariant, DateTimeStyles.None, out timestamp);
        }

        internal static bool TryCalendarTimestamp(string value, out DateTime timestamp)
        {
            if (!TryCalendarMinute(value, out timestamp))
                return false;
            if (value.Length == 16 || value[16] != ':')
                return true;
            if (value.Length < 19)
                return false;

            int length = 19;
            if (value.Length > length && value[length] == '.')
            {
                length++;
                while (length < value.Length && length < 27 && value[length] >= '0' && value[length] <= '9')
                    length++;
            }

            const string clocks = "yyyy-MM-dd HH:mm:ss";
            string format = length > 19 ? clocks + ".FFFFFFF" : clocks;
            return DateTime.TryParseExact(value.Substring(0, length).Replace('T', ' '), format,
                Invariant, DateTimeStyles.None, out timestamp);
        }

        private static SimplicateApiException EditedElsewhere()
        {
            return new SimplicateApiException("This entry changed in Simplicate. Cancel editing and refresh before applying the correction.", 0, false);
        }

        private static string ChangedEndDate(string start, int minutes)
        {
            Match match = ApiDateTime.Match(start);
            if (!match.Success)
            {
                throw new SimplicateApiException("Simplicate gave this entry an unrecognized start time. Edit its duration in Simplicate.", 0, false);
            }

            string format = DateFormat + "'" + match.Groups[2].Value + "'HH:mm";
            if (match.Groups[3].Success)
            {
                format += ":ss";
            }

            if (match.Groups[4].Success)
            {
                format += "." + new string('f', match.Groups[4].Length - 1);
            }

            string zone = match.Groups[5].Value;
            DateTime timestamp;
            if (!DateTime.TryParseExact(start.Substring(0, start.Length - zone.Length), format, Invariant, DateTimeStyles.None, out timestamp))
            {
                throw new SimplicateApiException("Simplicate gave this entry an unrecognized start time. Edit its duration in Simplicate.", 0, false);
            }

            if (minutes > (timestamp.Date.AddDays(1) - timestamp).TotalMinutes)
            {
                throw new SimplicateApiException("This duration would add hours after midnight. Record those minutes on the following day.", 0, false);
            }

            return timestamp.AddMinutes(minutes).ToString(format, Invariant) + zone;
        }

        private static int Minutes(IDictionary<string, object> row)
        {
            int minutes;
            if (int.TryParse(Text(row, "duration_in_minutes"), NumberStyles.Integer, Invariant, out minutes) && minutes > 0)
            {
                return minutes;
            }

            decimal hours;
            if (decimal.TryParse(Text(row, "hours"), NumberStyles.Float, Invariant, out hours) && hours >= 0 && hours <= int.MaxValue / 60m)
            {
                return (int)Math.Round(hours * 60, MidpointRounding.AwayFromZero);
            }

            return 0;
        }

        private static bool TryDate(string value, out DateTime date)
        {
            return DateTime.TryParseExact(value.Length >= 10 ? value.Substring(0, 10) : value, DateFormat, Invariant, DateTimeStyles.None, out date);
        }

        private static string SqlTimestamp(DateTime date)
        {
            return date.ToString("yyyy-MM-dd HH:mm:ss", Invariant);
        }

        private static string Escape(string value)
        {
            return Uri.EscapeDataString(value);
        }

        private static object Value(IDictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) ? value : null;
        }

        private static string Text(IDictionary<string, object> data, string key)
        {
            return Convert.ToString(Value(data, key), Invariant) ?? string.Empty;
        }

        private static bool Flag(IDictionary<string, object> data, string key)
        {
            string value = Text(data, key);
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static IDictionary<string, object> Object(IDictionary<string, object> data, string key)
        {
            return Value(data, key) as IDictionary<string, object>;
        }

        private static IEnumerable<IDictionary<string, object>> Objects(object value)
        {
            var array = value as IList;
            return array == null ? Enumerable.Empty<IDictionary<string, object>>() : array.OfType<IDictionary<string, object>>();
        }
    }
}
