using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SimplicateTracker
{
    internal sealed class RoundingChange
    {
        internal HourEntry Original { get; private set; }
        internal HourEntry Rounded { get; private set; }

        internal RoundingChange(HourEntry original, HourEntry rounded)
        {
            Original = original;
            Rounded = rounded;
        }
    }

    internal static class TrackerRounding
    {
        private const long GridTicks = 5 * TimeSpan.TicksPerMinute;
        private const string ClockFormat = "yyyy-MM-dd HH:mm:ss";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal static HourEntry RoundEntry(HourEntry entry, IEnumerable<HourEntry> blockers)
        {
            Range original;
            if (!TryRange(entry, out original) || !FitsWorkDate(original) || entry.Minutes <= 0 ||
                (!entry.IsEditable && !string.IsNullOrEmpty(entry.Id)))
            {
                return entry;
            }

            var occupied = OtherRanges(entry, blockers).ToList();
            Range closest = ClosestAvailableRange(original, occupied);
            if (closest != null)
            {
                return closest.Start == original.Start && closest.End == original.End
                    ? entry : CopyWithRange(closest);
            }

            return occupied.Any(blocker => Intersects(original, blocker)) ? null : entry;
        }

        internal static bool Overlaps(HourEntry entry, IEnumerable<HourEntry> blockers)
        {
            Range target;
            return TryRange(entry, out target) && OtherRanges(entry, blockers).Any(blocker => Intersects(target, blocker));
        }

        internal static List<RoundingChange> PlanDay(IEnumerable<HourEntry> entries)
        {
            var occupied = Ranges(entries).OrderBy(range => range.Start).ToList();
            var changes = RepairOverlaps(occupied);
            var adjustable = occupied.Where(range => CanRound(range) &&
                !occupied.Any(other => other != range && Intersects(range, other))).OrderBy(range => range.Start).ToList();
            if (adjustable.Count != 0)
            {
                var fixedRanges = occupied.Except(adjustable).ToList();
                changes.AddRange(SafeOrder(ChooseRanges(adjustable, fixedRanges), occupied));
            }
            return changes;
        }

        private static bool CanRound(Range range)
        {
            return range.Entry.IsEditable && range.Entry.Minutes > 0 && FitsWorkDate(range) &&
                (range.Start.Ticks % GridTicks != 0 || range.End.Ticks % GridTicks != 0);
        }

        private static List<RoundingChange> RepairOverlaps(List<Range> occupied)
        {
            var changes = new List<RoundingChange>();
            for (int index = 0; index < occupied.Count; index++)
            {
                Range original = occupied[index];
                if (!CanRound(original))
                {
                    continue;
                }

                var others = occupied.Where(range => range != original);
                if (!others.Any(range => Intersects(original, range)))
                {
                    continue;
                }

                // A repair must clear the current calendar before any later correction is sent.
                Range available = ClosestAvailableRange(original, others);
                if (available != null)
                {
                    occupied[index] = available;
                    changes.Add(new RoundingChange(original.Entry, CopyWithRange(available)));
                }
            }
            return changes;
        }

        private static List<Range> ChooseRanges(List<Range> adjustable, List<Range> fixedRanges)
        {
            // Keep the best plan ending at each possible interval. The next interval only needs its end time.
            List<Choice> previous = null;
            foreach (Range current in adjustable)
            {
                var options = GridRanges(current)
                    .Where(range => !fixedRanges.Any(blocker => Intersects(range, blocker)))
                    .Concat(new[] { current });
                var next = new List<Choice>();
                foreach (Range range in options)
                {
                    Choice prior = previous == null ? null : Best(previous.Where(choice => choice.Range.End <= range.Start));
                    if (previous == null || prior != null)
                    {
                        next.Add(new Choice(current, range, prior));
                    }
                }
                previous = next;
            }

            var changes = new List<Range>();
            for (Choice choice = Best(previous); choice != null; choice = choice.Previous)
            {
                if (choice.Changed)
                {
                    changes.Add(choice.Range);
                }
            }
            changes.Reverse();
            return changes;
        }

        private static Choice Best(IEnumerable<Choice> choices)
        {
            return choices.OrderByDescending(choice => choice.RoundedCount).ThenBy(choice => choice.TotalMovement).FirstOrDefault();
        }

        private static List<RoundingChange> SafeOrder(List<Range> pending, List<Range> occupied)
        {
            var changes = new List<RoundingChange>();
            while (pending.Count > 0)
            {
                int next = pending.FindIndex(candidate => !occupied.Any(other =>
                    other.Entry != candidate.Entry && Intersects(candidate, other)));
                if (next < 0)
                {
                    break;
                }

                Range ready = pending[next];
                occupied[occupied.FindIndex(range => range.Entry == ready.Entry)] = ready;
                changes.Add(new RoundingChange(ready.Entry, CopyWithRange(ready)));
                pending.RemoveAt(next);
            }
            return changes;
        }

        private static Range ClosestAvailableRange(Range original, IEnumerable<Range> occupied)
        {
            return GridRanges(original)
                .Where(candidate => !occupied.Any(blocker => Intersects(candidate, blocker)))
                .OrderBy(candidate => Movement(original, candidate))
                .FirstOrDefault();
        }

        private static IEnumerable<Range> GridRanges(Range original)
        {
            foreach (DateTime start in SurroundingGrid(original.Start))
            {
                foreach (DateTime end in SurroundingGrid(original.End))
                {
                    if (start < end)
                    {
                        yield return new Range(original.Entry, start, end);
                    }
                }
            }
        }

        private static IEnumerable<DateTime> SurroundingGrid(DateTime value)
        {
            long remainder = value.Ticks % GridTicks;
            yield return value.AddTicks(-remainder);
            if (remainder != 0)
            {
                yield return value.AddTicks(GridTicks - remainder);
            }
        }

        private static long Movement(Range original, Range candidate)
        {
            return Math.Abs((candidate.Start - original.Start).Ticks) + Math.Abs((candidate.End - original.End).Ticks);
        }

        private static bool Intersects(Range left, Range right)
        {
            return left.Start < right.End && right.Start < left.End;
        }

        private static bool FitsWorkDate(Range range)
        {
            DateTime date = range.Entry.WorkDate.Date;
            return date != DateTime.MaxValue.Date && range.Start.Date == date && range.End <= date.AddDays(1);
        }

        private static IEnumerable<Range> OtherRanges(HourEntry entry, IEnumerable<HourEntry> blockers)
        {
            return Ranges(blockers).Where(range => range.Entry != entry &&
                (string.IsNullOrEmpty(entry.Id) || !string.Equals(entry.Id, range.Entry.Id, StringComparison.Ordinal)));
        }

        private static IEnumerable<Range> Ranges(IEnumerable<HourEntry> entries)
        {
            foreach (HourEntry entry in entries)
            {
                Range range;
                if (TryRange(entry, out range))
                {
                    yield return range;
                }
            }
        }

        private static bool TryRange(HourEntry entry, out Range range)
        {
            range = null;
            DateTime start;
            DateTime end;
            if (entry == null || entry.IsLeave || !entry.IsTimeDefined || !SimplicateApi.TryCalendarTimestamp(entry.StartDate, out start) ||
                !SimplicateApi.TryCalendarTimestamp(entry.EndDate, out end) || start >= end)
            {
                return false;
            }

            range = new Range(entry, start, end);
            return true;
        }

        private static HourEntry CopyWithRange(Range range)
        {
            HourEntry original = range.Entry;
            return new HourEntry
            {
                Id = original.Id,
                ProjectId = original.ProjectId,
                ProjectName = original.ProjectName,
                ServiceId = original.ServiceId,
                ServiceName = original.ServiceName,
                TypeId = original.TypeId,
                TypeName = original.TypeName,
                Note = original.Note,
                Source = original.Source,
                WorkDate = original.WorkDate,
                Minutes = (int)(range.End - range.Start).TotalMinutes,
                IsEditable = original.IsEditable,
                IsLeave = original.IsLeave,
                EditReason = original.EditReason,
                IsTimeDefined = original.IsTimeDefined,
                StartDate = range.Start.ToString(ClockFormat, Invariant),
                EndDate = range.End.ToString(ClockFormat, Invariant)
            };
        }

        private sealed class Range
        {
            internal readonly HourEntry Entry;
            internal readonly DateTime Start;
            internal readonly DateTime End;

            internal Range(HourEntry entry, DateTime start, DateTime end)
            {
                Entry = entry;
                Start = start;
                End = end;
            }
        }

        private sealed class Choice
        {
            internal readonly Range Range;
            internal readonly Choice Previous;
            internal readonly bool Changed;
            internal readonly int RoundedCount;
            internal readonly long TotalMovement;

            internal Choice(Range original, Range range, Choice previous)
            {
                Range = range;
                Previous = previous;
                Changed = original != range;
                RoundedCount = (previous == null ? 0 : previous.RoundedCount) + (Changed ? 1 : 0);
                TotalMovement = (previous == null ? 0 : previous.TotalMovement) + Movement(original, range);
            }
        }
    }
}
