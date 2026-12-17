using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace SimplicateTracker
{
    [DataContract]
    public sealed class TrackerState
    {
        [DataMember] public ConnectionSettings Settings { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool RoundToFiveMinutes { get; set; }
        [DataMember(EmitDefaultValue = false)] public string Appearance { get; set; }
        [DataMember(EmitDefaultValue = false)] public decimal? DailyTargetHours { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool HideWeekend { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool TimerCollapsed { get; set; }
        [DataMember] public RunningTimer ActiveTimer { get; set; }
        [DataMember(EmitDefaultValue = false)] public RunningTimer InterruptedTimer { get; set; }
        [DataMember(EmitDefaultValue = false)] internal List<FavouriteBooking> Favourites { get; set; }
        [DataMember(EmitDefaultValue = false)] internal List<HourTypeChoice> HourTypes { get; set; }
        [DataMember(IsRequired = true)] public List<PendingEntry> Pending { get; set; }
        [DataMember(EmitDefaultValue = false)] internal List<RecentDescription> Descriptions { get; set; }

        public TrackerState()
        {
            Pending = new List<PendingEntry>();
        }

        internal BookingOption RememberedOption(string projectId, IEnumerable<BookingOption> available)
        {
            var choice = HourTypes?.FirstOrDefault(item => item.Matches(Settings, projectId));
            if (choice == null)
                return null;
            return available.FirstOrDefault(option => option.ProjectId == projectId &&
                option.ServiceId == choice.ServiceId && option.TypeId == choice.TypeId);
        }

        internal void RememberOption(string projectId, string serviceId, string typeId)
        {
            if (Settings == null || string.IsNullOrEmpty(projectId) || string.IsNullOrEmpty(serviceId) || string.IsNullOrEmpty(typeId))
                return;

            var choice = new HourTypeChoice(Settings.Tenant, Settings.EmployeeId, projectId, serviceId, typeId);
            if (HourTypes?.Contains(choice) == true)
                return;
            HourTypes = (HourTypes ?? []).Where(item => !item.Matches(Settings, projectId)).Append(choice).ToList();
        }

        internal IReadOnlyList<string> DescriptionsFor(string projectId)
        {
            if (Settings == null || string.IsNullOrEmpty(projectId))
                return Array.Empty<string>();

            var saved = (Descriptions ?? []).Where(item => item.BelongsTo(Settings) && item.ProjectId == projectId);
            var local = Pending.Where(entry => entry.ProjectId == projectId)
                .Select(TrackerSync.ToHourEntry)
                .Where(RecentDescription.CanRemember)
                .Select(hour => RecentDescription.From(Settings, hour));
            return RecentDescription.Latest(saved.Concat(local)).Select(item => item.Text).ToArray();
        }

        internal bool RememberDay(DateTime date, IEnumerable<HourEntry> hours)
        {
            // Replace this day's entries so a correction doesn't leave the old text in the picker.
            var previous = Descriptions ?? [];
            var otherDays = previous.Where(item => !item.BelongsTo(Settings) || new DateTime(item.StartTicks).Date != date.Date);
            var today = hours.Where(RecentDescription.CanRemember).Select(hour => RecentDescription.From(Settings, hour));
            var updated = otherDays.Concat(today)
                .GroupBy(item => (item.Tenant, item.EmployeeId, item.ProjectId))
                .SelectMany(group => RecentDescription.Latest(group)).ToList();
            if (previous.Count == updated.Count && previous.ToHashSet().SetEquals(updated))
                return false;
            Descriptions = updated;
            return true;
        }
    }

    [DataContract]
    internal sealed record HourTypeChoice(
        [property: DataMember] string Tenant,
        [property: DataMember] string EmployeeId,
        [property: DataMember] string ProjectId,
        [property: DataMember] string ServiceId,
        [property: DataMember] string TypeId)
    {
        internal bool Matches(ConnectionSettings settings, string projectId) =>
            settings != null && Tenant == settings.Tenant && EmployeeId == settings.EmployeeId && ProjectId == projectId;
    }

    [DataContract]
    internal sealed record FavouriteBooking(
        [property: DataMember] HourTypeChoice Choice,
        [property: DataMember] string ProjectName,
        [property: DataMember] string ServiceName,
        [property: DataMember] string TypeName,
        [property: DataMember] string Note);

    [DataContract]
    internal sealed record RecentDescription(
        [property: DataMember] string Tenant,
        [property: DataMember] string EmployeeId,
        [property: DataMember] string ProjectId,
        [property: DataMember] long StartTicks,
        [property: DataMember] string Text)
    {
        internal bool BelongsTo(ConnectionSettings settings) =>
            Tenant == settings.Tenant && EmployeeId == settings.EmployeeId;

        internal static bool CanRemember(HourEntry hour) =>
            !hour.IsLeave && !string.IsNullOrWhiteSpace(hour.ProjectId) &&
            !string.IsNullOrWhiteSpace(hour.Note) && hour.Note.Length <= 1000;

        internal static RecentDescription From(ConnectionSettings settings, HourEntry hour)
        {
            var time = SimplicateApi.TryCalendarTimestamp(hour.StartDate, out var start) ? start : hour.WorkDate;
            return new RecentDescription(settings.Tenant, settings.EmployeeId, hour.ProjectId, time.Ticks, hour.Note);
        }

        internal static IEnumerable<RecentDescription> Latest(IEnumerable<RecentDescription> descriptions) =>
            descriptions.OrderByDescending(item => item.StartTicks)
                .DistinctBy(item => SimplicateApi.NormalizeNote(item.Text).Trim(), StringComparer.OrdinalIgnoreCase)
                .Take(5);
    }

    [DataContract]
    public sealed class ConnectionSettings
    {
        [DataMember] public string Tenant { get; set; }
        [DataMember] public string Key { get; set; }
        [DataMember] public string Secret { get; set; }
        [DataMember] public string EmployeeId { get; set; }
        [DataMember] public string EmployeeName { get; set; }
    }

    [DataContract]
    public sealed class RunningTimer
    {
        public DateTimeOffset StartedAt { get; set; }
        internal RunningTimer Copy() => (RunningTimer)MemberwiseClone();
        // The displayed elapsed time always uses StartedAt. Consecutive bookings share
        // the end minute actually written to Simplicate, including five-minute rounding.
        [DataMember(EmitDefaultValue = false)] internal long? CalendarStartUtcTicks { get; set; }
        internal DateTimeOffset CalendarStart => CalendarStartUtcTicks.HasValue
            ? new DateTimeOffset(CalendarStartUtcTicks.Value, TimeSpan.Zero) : StartedAt;

        internal void FollowEntry(string endDate)
        {
            if (!SimplicateApi.TryCalendarTimestamp(endDate, out var end) ||
                TrackerClock.Amsterdam.IsInvalidTime(end) || TrackerClock.Amsterdam.IsAmbiguousTime(end))
                return;
            CalendarStartUtcTicks = TimeZoneInfo.ConvertTimeToUtc(end, TrackerClock.Amsterdam).Ticks;
        }
        internal bool HasBooking => !string.IsNullOrWhiteSpace(ProjectId) &&
            !string.IsNullOrWhiteSpace(ServiceId) && !string.IsNullOrWhiteSpace(TypeId);

        [DataMember(Name = "StartedAt", IsRequired = true)]
        private string StartedAtValue
        {
            get { return StartedAt.ToString("o", CultureInfo.InvariantCulture); }
            set { StartedAt = DateTimeOffset.ParseExact(value, "o", CultureInfo.InvariantCulture); }
        }

        [DataMember] public string ProjectId { get; set; }
        [DataMember] public string ProjectName { get; set; }
        [DataMember] public string ServiceId { get; set; }
        [DataMember] public string ServiceName { get; set; }
        [DataMember] public string TypeId { get; set; }
        [DataMember] public string TypeName { get; set; }
        [DataMember] public string Note { get; set; }
    }

    [DataContract]
    public sealed class PendingEntry
    {
        internal bool HasBooking => !string.IsNullOrWhiteSpace(ProjectId) &&
            !string.IsNullOrWhiteSpace(ServiceId) && !string.IsNullOrWhiteSpace(TypeId);
        [DataMember(EmitDefaultValue = false)] public bool EnteredManually { get; set; }
        [DataMember] public string LocalId { get; set; }
        [DataMember] public string ProjectId { get; set; }
        [DataMember] public string ProjectName { get; set; }
        [DataMember] public string ServiceId { get; set; }
        [DataMember] public string ServiceName { get; set; }
        [DataMember] public string TypeId { get; set; }
        [DataMember] public string TypeName { get; set; }
        [DataMember] public string Note { get; set; }
        [DataMember] public int Minutes { get; set; }
        [DataMember(EmitDefaultValue = false)] public string StartDate { get; set; }
        [DataMember(EmitDefaultValue = false)] public string EndDate { get; set; }
        [DataMember] public string Status { get; set; }
        [DataMember] public string Error { get; set; }
        [DataMember] public List<string> BaselineIds { get; set; }

        public DateTime WorkDate { get; set; }

        [DataMember(Name = "WorkDate", IsRequired = true)]
        private string WorkDateValue
        {
            get { return WorkDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
            set { WorkDate = DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture); }
        }

        public PendingEntry()
        {
            Status = "Pending";
            BaselineIds = new List<string>();
        }
    }

    public sealed class TrackerStore
    {
        private readonly string directory;
        private readonly string path;

        public TrackerStore(string directory)
        {
            this.directory = directory;
            path = Path.Combine(directory, "state.dat");
        }

        public TrackerState Load()
        {
            byte[] encrypted;
            try
            {
                encrypted = File.ReadAllBytes(path);
            }
            catch (FileNotFoundException)
            {
                return new TrackerState();
            }
            catch (DirectoryNotFoundException)
            {
                return new TrackerState();
            }

            byte[] data;
            if (OperatingSystem.IsWindows())
                data = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            else if (OperatingSystem.IsMacOS())
                data = MacStateProtection.Unprotect(encrypted);
            else
                throw new PlatformNotSupportedException("Secure storage requires Windows or macOS.");
            try
            {
                using (var stream = new MemoryStream(data))
                {
                    var serializer = new DataContractJsonSerializer(typeof(TrackerState));
                    var state = (TrackerState)serializer.ReadObject(stream);
                    if (state == null || state.Pending == null)
                    {
                        throw new SerializationException("The tracker state file has no pending entries list.");
                    }
                    return state;
                }
            }
            finally
            {
                Array.Clear(data, 0, data.Length);
            }
        }

        public void Save(TrackerState state)
        {
            byte[] encrypted;
            using (var stream = new MemoryStream())
            {
                var serializer = new DataContractJsonSerializer(typeof(TrackerState));
                serializer.WriteObject(stream, state);
                byte[] data = stream.ToArray();
                try
                {
                    if (OperatingSystem.IsWindows())
                        encrypted = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
                    else if (OperatingSystem.IsMacOS())
                        encrypted = MacStateProtection.Protect(data, allowKeyCreation: !File.Exists(path));
                    else
                        throw new PlatformNotSupportedException("Secure storage requires Windows or macOS.");
                }
                finally
                {
                    Array.Clear(data, 0, data.Length);
                }
            }

            Directory.CreateDirectory(directory);
            string stagingPath = Path.Combine(directory, Path.GetRandomFileName());
            bool stagingCreated = false;
            try
            {
                using (var stream = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stagingCreated = true;
                    stream.Write(encrypted, 0, encrypted.Length);
                    stream.Flush(true);
                }

                if (File.Exists(path))
                {
                    File.Replace(stagingPath, path, null);
                }
                else
                {
                    File.Move(stagingPath, path);
                }
            }
            finally
            {
                if (stagingCreated)
                {
                    File.Delete(stagingPath);
                }
            }
        }
    }

    public static class TrackerClock
    {
        internal static readonly TimeZoneInfo Amsterdam = TimeZoneInfo.FindSystemTimeZoneById(
            OperatingSystem.IsWindows() ? "W. Europe Standard Time" : "Europe/Amsterdam");

        public static DateTime Today(DateTimeOffset now)
        {
            return TimeZoneInfo.ConvertTime(now, Amsterdam).Date;
        }

        public static List<PendingEntry> Split(RunningTimer timer, DateTimeOffset stoppedAt)
        {
            var entries = new List<PendingEntry>();
            DateTimeOffset startedAt = timer.CalendarStart;
            if (stoppedAt > timer.StartedAt && stoppedAt <= startedAt)
                stoppedAt = startedAt.AddMinutes(1);
            TimeSpan elapsed = stoppedAt - startedAt;
            if (elapsed < TimeSpan.Zero)
            {
                throw new InvalidOperationException("The computer's clock is earlier than the timer start.");
            }
            if (elapsed == TimeSpan.Zero)
            {
                return entries;
            }
            if (RoundMinutes(elapsed) == 0)
            {
                DateTime workDate = Today(startedAt.AddTicks(elapsed.Ticks / 2));
                DateTimeOffset midnight = CalendarMidnight(workDate);
                DateTimeOffset firstMoment = startedAt < midnight ? midnight : startedAt;
                entries.Add(CreateEntry(timer, workDate, firstMoment, stoppedAt, 1));
                return entries;
            }

            DateTimeOffset segmentStart = startedAt;
            int previousMinutes = 0;
            while (segmentStart < stoppedAt)
            {
                DateTime workDate = Today(segmentStart);
                DateTimeOffset nextMidnight = CalendarMidnight(workDate.AddDays(1));
                DateTimeOffset segmentEnd = nextMidnight < stoppedAt ? nextMidnight : stoppedAt;
                int cumulativeMinutes = RoundMinutes(segmentEnd - startedAt);
                int minutes = cumulativeMinutes - previousMinutes;
                if (minutes > 0)
                {
                    entries.Add(CreateEntry(timer, workDate, segmentStart, segmentEnd, minutes));
                }
                previousMinutes = cumulativeMinutes;
                segmentStart = segmentEnd;
            }

            return entries;
        }

        private static int RoundMinutes(TimeSpan elapsed)
        {
            return (int)Math.Round(elapsed.Ticks / (decimal)TimeSpan.TicksPerMinute, MidpointRounding.AwayFromZero);
        }

        private static DateTimeOffset CalendarMidnight(DateTime workDate)
        {
            return TimeZoneInfo.ConvertTimeToUtc(workDate, Amsterdam);
        }

        private static PendingEntry CreateEntry(RunningTimer timer, DateTime workDate, DateTimeOffset segmentStart, DateTimeOffset segmentEnd, int minutes)
        {
            var entry = new PendingEntry
            {
                LocalId = Guid.NewGuid().ToString("N"),
                WorkDate = workDate,
                Minutes = minutes,
                ProjectId = timer.ProjectId,
                ProjectName = timer.ProjectName,
                ServiceId = timer.ServiceId,
                ServiceName = timer.ServiceName,
                TypeId = timer.TypeId,
                TypeName = timer.TypeName,
                Note = timer.Note
            };

            DateTimeOffset localStart = TimeZoneInfo.ConvertTime(segmentStart, Amsterdam);
            DateTimeOffset startAtMinute = localStart.AddTicks(-(localStart.Ticks % TimeSpan.TicksPerMinute));
            DateTimeOffset localEnd = TimeZoneInfo.ConvertTime(startAtMinute.AddMinutes(minutes), Amsterdam);

            // A duration-only entry preserves elapsed time when the local clock changes during the segment.
            if (TimeZoneInfo.ConvertTime(segmentEnd, Amsterdam).Offset == localStart.Offset &&
                localEnd.DateTime - startAtMinute.DateTime == TimeSpan.FromMinutes(minutes))
            {
                const string format = "yyyy-MM-dd HH:mm:ss";
                entry.StartDate = startAtMinute.ToString(format, CultureInfo.InvariantCulture);
                entry.EndDate = localEnd.ToString(format, CultureInfo.InvariantCulture);
            }

            return entry;
        }
    }
}
