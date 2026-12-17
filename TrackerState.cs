using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        [DataMember] public RunningTimer ActiveTimer { get; set; }
        [DataMember(IsRequired = true)] public List<PendingEntry> Pending { get; set; }

        public TrackerState()
        {
            Pending = new List<PendingEntry>();
        }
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
            DateTimeOffset startedAt = timer.StartedAt;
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
