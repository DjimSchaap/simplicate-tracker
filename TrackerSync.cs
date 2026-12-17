using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SimplicateTracker
{
    public enum SyncCheckResult
    {
        Saved,
        NotFound,
        NeedsCorrection,
        MultipleMatches
    }

    public sealed class TrackerSync
    {
        private readonly TrackerStore store;
        private readonly TrackerState state;
        private readonly SimplicateApi api;

        public TrackerSync(TrackerStore store, TrackerState state, SimplicateApi api)
        {
            this.store = store;
            this.state = state;
            this.api = api;
        }

        public async Task SaveAsync(PendingEntry pending, RunningTimer following = null)
        {
            if (!pending.HasBooking)
                throw new InvalidOperationException("Assign a project and hour type before syncing this entry.");
            if (NeedsCheck(pending))
                throw new InvalidOperationException("Check Simplicate for the original save before trying again.");

            List<HourEntry> existing = await api.GetHoursAsync(state.Settings.EmployeeId, pending.WorkDate);
            var blockers = existing.Concat(PendingCalendarEntries(state, pending.WorkDate, pending));
            if (pending.EnteredManually)
            {
                var active = DaySummary.ActiveRange(pending.WorkDate, state.ActiveTimer, DateTimeOffset.UtcNow);
                if (active != null)
                    blockers = blockers.Append(active);
                if (TrackerRounding.Overlaps(ToHourEntry(pending), blockers))
                    throw new InvalidOperationException("This time overlaps another entry. Edit its start or end before syncing.");
            }
            HourEntry rounded = null;
            if (state.RoundToFiveMinutes)
            {
                rounded = TrackerRounding.RoundEntry(ToHourEntry(pending), blockers);
                if (rounded == null)
                {
                    const string message = "This time overlaps another entry. Edit its start or end before syncing.";
                    SetStatus(pending, "Rejected", message, pending.BaselineIds);
                    throw new InvalidOperationException(message);
                }
            }
            SetStatus(pending, "Checking", null, existing.Select(hour => hour.Id).ToList(), rounded, following);
            await PostAsync(pending);
        }

        public async Task<SyncCheckResult> CheckAsync(PendingEntry pending)
        {
            if (!NeedsCheck(pending))
                throw new InvalidOperationException("This entry has no unconfirmed save to check.");

            List<HourEntry> existing = await api.GetHoursAsync(state.Settings.EmployeeId, pending.WorkDate);
            var baseline = new HashSet<string>(pending.BaselineIds ?? new List<string>(), StringComparer.Ordinal);
            var candidates = existing.Where(hour => !string.IsNullOrEmpty(hour.Id) &&
                !baseline.Contains(hour.Id) && SameBooking(hour, pending)).ToList();
            int matches = candidates.Count(hour => MatchesTime(hour, pending));

            if (matches == 1)
            {
                Remove(pending, existing);
                return SyncCheckResult.Saved;
            }

            SyncCheckResult result;
            string message;
            if (matches > 1)
            {
                result = SyncCheckResult.MultipleMatches;
                message = "More than one matching entry appeared in Simplicate.";
            }
            else if (candidates.Count != 0)
            {
                result = SyncCheckResult.NeedsCorrection;
                message = "A new Simplicate entry has a different duration or time. Edit the saved entry before checking again.";
            }
            else
            {
                result = SyncCheckResult.NotFound;
                message = "No matching new entry appeared in Simplicate.";
            }
            SetStatus(pending, "Ambiguous", message, pending.BaselineIds);
            return result;
        }

        public async Task<SyncCheckResult> RetryAfterCheckAsync(PendingEntry pending)
        {
            SyncCheckResult result = await CheckAsync(pending);
            if (result != SyncCheckResult.NotFound)
                return result;

            if ((state.RoundToFiveMinutes || pending.EnteredManually) && ToHourEntry(pending).IsTimeDefined)
            {
                List<HourEntry> existing = await api.GetHoursAsync(state.Settings.EmployeeId, pending.WorkDate);
                var blockers = existing.Concat(PendingCalendarEntries(state, pending.WorkDate, pending));
                var active = DaySummary.ActiveRange(pending.WorkDate, state.ActiveTimer, DateTimeOffset.UtcNow);
                if (pending.EnteredManually && active != null)
                    blockers = blockers.Append(active);
                if (TrackerRounding.Overlaps(ToHourEntry(pending), blockers))
                    throw new InvalidOperationException("Another entry now overlaps this time. Check the original save before retrying.");
            }

            SetStatus(pending, "Checking", null, pending.BaselineIds);
            await PostAsync(pending);
            return SyncCheckResult.Saved;
        }

        public static bool NeedsCheck(PendingEntry pending)
        {
            return pending.Status == "Checking" || pending.Status == "Ambiguous";
        }

        public static HourEntry ToHourEntry(PendingEntry pending)
        {
            return new HourEntry
            {
                ProjectId = pending.ProjectId,
                ProjectName = pending.ProjectName,
                ServiceId = pending.ServiceId,
                ServiceName = pending.ServiceName,
                TypeId = pending.TypeId,
                TypeName = pending.TypeName,
                Note = pending.Note,
                Minutes = pending.Minutes,
                WorkDate = pending.WorkDate,
                IsTimeDefined = !string.IsNullOrEmpty(pending.StartDate) && !string.IsNullOrEmpty(pending.EndDate),
                StartDate = pending.StartDate,
                EndDate = pending.EndDate
            };
        }

        internal static IEnumerable<HourEntry> PendingCalendarEntries(TrackerState state, DateTime date, PendingEntry excluded = null)
        {
            return state.Pending.Where(entry => entry != excluded && entry.WorkDate == date).Select(ToHourEntry);
        }

        private async Task PostAsync(PendingEntry pending)
        {
            try
            {
                await api.CreateHoursAsync(state.Settings.EmployeeId, ToHourEntry(pending));
            }
            catch (SimplicateApiException error)
            {
                SetStatus(pending, error.WriteMayHaveSucceeded ? "Ambiguous" : "Rejected", error.Message, pending.BaselineIds);
                throw;
            }

            SyncCheckResult result = await CheckAsync(pending);
            if (result != SyncCheckResult.Saved)
                throw new InvalidOperationException(pending.Error);
        }

        private void SetStatus(PendingEntry pending, string status, string error, List<string> baseline,
            HourEntry rounded = null, RunningTimer following = null)
        {
            var priorBoundary = following?.CalendarStartUtcTicks;
            string oldStatus = pending.Status;
            string oldError = pending.Error;
            List<string> oldBaseline = pending.BaselineIds;
            string oldStart = pending.StartDate;
            string oldEnd = pending.EndDate;
            int oldMinutes = pending.Minutes;
            pending.Status = status;
            pending.Error = error;
            pending.BaselineIds = baseline;
            if (rounded != null)
            {
                pending.StartDate = rounded.StartDate;
                pending.EndDate = rounded.EndDate;
                pending.Minutes = rounded.Minutes;
                following?.FollowEntry(rounded.EndDate);
            }

            try
            {
                store.Save(state);
            }
            catch
            {
                if (following != null)
                    following.CalendarStartUtcTicks = priorBoundary;
                pending.Status = oldStatus;
                pending.Error = oldError;
                pending.BaselineIds = oldBaseline;
                pending.StartDate = oldStart;
                pending.EndDate = oldEnd;
                pending.Minutes = oldMinutes;
                throw;
            }
        }

        private void Remove(PendingEntry pending, List<HourEntry> saved)
        {
            int index = state.Pending.IndexOf(pending);
            var priorDescriptions = state.Descriptions;
            state.Pending.RemoveAt(index);
            try
            {
                state.RememberDay(pending.WorkDate, saved);
                store.Save(state);
            }
            catch
            {
                state.Descriptions = priorDescriptions;
                state.Pending.Insert(index, pending);
                throw;
            }
        }

        private static bool SameBooking(HourEntry hour, PendingEntry pending)
        {
            return hour.WorkDate == pending.WorkDate && hour.ProjectId == pending.ProjectId &&
                hour.ServiceId == pending.ServiceId && hour.TypeId == pending.TypeId &&
                CleanNote(hour.Note) == CleanNote(pending.Note);
        }

        private static bool MatchesTime(HourEntry hour, PendingEntry pending)
        {
            if (hour.Minutes != pending.Minutes)
                return false;
            if (string.IsNullOrEmpty(pending.StartDate))
                return true;
            return hour.IsTimeDefined && SimplicateApi.SameClockTime(hour.StartDate, pending.StartDate) &&
                SimplicateApi.SameClockTime(hour.EndDate, pending.EndDate);
        }

        private static string CleanNote(string note)
        {
            return (note ?? string.Empty).Replace("\r\n", "\n").Trim();
        }
    }
}
