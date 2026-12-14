using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private readonly Button roundDay = Theme.Button("Round day to 5 min", false);

        private async Task<HourEntry> RoundCorrectionAsync(HourEntry correction)
        {
            List<HourEntry> saved = await api.GetHoursAsync(state.Settings.EmployeeId, correction.WorkDate);
            HourEntry rounded = TrackerRounding.RoundEntry(correction, saved.Where(entry => entry.Id != correction.Id)
                .Concat(TrackerSync.PendingCalendarEntries(state, correction.WorkDate)));
            if (rounded == null)
                throw new InvalidOperationException("This time overlaps another entry. Choose a different start or end time.");
            return rounded;
        }

        private async Task RoundDayAsync()
        {
            if (api == null)
                return;

            SetStatus("Checking the selected day for rounding…");
            await LoadDayAsync();
            DateTime date = workDate.Value.Date;
            var pending = state.Pending.Where(entry => entry.WorkDate == date).ToDictionary(entry => "local:" + entry.LocalId);
            var localHours = pending.Select(item =>
            {
                HourEntry entry = TrackerSync.ToHourEntry(item.Value);
                entry.Id = item.Key;
                entry.IsEditable = !TrackerSync.NeedsCheck(item.Value);
                return entry;
            });
            List<RoundingChange> plan = TrackerRounding.PlanDay(remote.Concat(localHours));
            if (plan.Count == 0)
            {
                SetStatus("No entries can be rounded to five minutes on this day.");
                return;
            }

            int count = plan.Select(change => change.Original.Id).Distinct().Count();
            DialogResult answer = MessageBox.Show(this,
                "Round " + count + (count == 1 ? " entry on " : " entries on ") + date.ToString("ddd, d MMM yyyy") +
                " to the nearest 5 minutes? Changes to saved entries will be applied in Simplicate.",
                "Round selected day", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                SetReadyStatus();
                return;
            }

            SetStatus("Rounding entries on the selected day…");
            var adjusted = new HashSet<string>();
            string error = null;
            try
            {
                foreach (RoundingChange change in plan)
                {
                    PendingEntry draft;
                    if (pending.TryGetValue(change.Original.Id, out draft))
                    {
                        List<HourEntry> saved = await api.GetHoursAsync(state.Settings.EmployeeId, date);
                        if (TrackerRounding.Overlaps(change.Rounded, saved.Concat(TrackerSync.PendingCalendarEntries(state, date, draft))))
                            throw new InvalidOperationException("An entry changed and now overlaps the proposed time.");
                        EditPending(draft, change.Rounded);
                    }
                    else
                    {
                        await SaveCorrectionAsync(change.Rounded, change.Original, true);
                    }
                    adjusted.Add(change.Original.Id);
                }
            }
            catch (Exception failure)
            {
                error = failure.Message;
            }

            string result = "Rounded " + adjusted.Count + (adjusted.Count == 1 ? " entry." : " entries.");
            try
            {
                await LoadDayAsync();
            }
            catch (Exception failure)
            {
                RenderEntries();
                if (error == null)
                    error = "The overview could not refresh. " + failure.Message;
            }

            SetStatus(error == null ? result : result + " " + error, error != null);
        }
    }
}
