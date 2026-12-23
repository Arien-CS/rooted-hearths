import type { CalendarEvent, CalendarEventRequest } from '../../core/services/calendar.service';
import { calendarColor, isCalendarColor } from '../../core/services/calendar-colors';
import { isCalendarVisibility } from '../../core/services/calendar-visibility';

export interface CalendarEventDraft {
  title: string;
  description: string;
  location: string;
  color: string;
  visibility: string;
  isAllDay: boolean;
  startDate: string;
  endDate: string;
  startTime: string;
  endTime: string;
}

export type DraftResult =
  | { request: CalendarEventRequest; error: null }
  | { request: null; error: string };

function civilDate(value: string): Date | null {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return null;
  const [year, month, day] = value.split('-').map(Number);
  if (year === undefined || month === undefined || day === undefined || year < 1) return null;
  const date = new Date(0);
  date.setUTCFullYear(year, month - 1, day);
  date.setUTCHours(0, 0, 0, 0);
  if (date.getUTCFullYear() !== year || date.getUTCMonth() !== month - 1
      || date.getUTCDate() !== day || value === '0001-01-01' || value === '9999-12-31') {
    return null;
  }
  return date;
}

function nextCivilDate(date: Date): string | null {
  const next = new Date(date.getTime());
  next.setUTCDate(next.getUTCDate() + 1);
  const value = next.toISOString().slice(0, 10);
  return civilDate(value) ? value : null;
}

function wallTime(date: Date): string {
  const two = (number: number) => String(number).padStart(2, '0');
  return `${String(date.getFullYear()).padStart(4, '0')}-${two(date.getMonth() + 1)}-${two(date.getDate())}T${two(date.getHours())}:${two(date.getMinutes())}`;
}

/** Device-local wall time must resolve exactly once; never silently shift a
 * nonexistent DST time or select one of two repeated clock times. */
export function resolveCalendarTime(day: string, time: string): Date | null {
  if (!civilDate(day) || !/^(?:[01]\d|2[0-3]):[0-5]\d$/.test(time)) return null;
  const key = `${day}T${time}`;
  const candidate = new Date(key);
  if (!Number.isFinite(candidate.getTime()) || wallTime(candidate) !== key) return null;

  // Compare nearby device offset transitions. Repeated wall times have a
  // second instant with the other offset, including non-hour DST changes.
  const offset = candidate.getTimezoneOffset();
  for (const hours of [-48, -24, -12, 12, 24, 48]) {
    const nearby = new Date(candidate.getTime() + hours * 3_600_000);
    const difference = nearby.getTimezoneOffset() - offset;
    if (difference !== 0) {
      const alternative = new Date(candidate.getTime() + difference * 60_000);
      if (wallTime(alternative) === key) return null;
    }
  }
  return candidate;
}

export function newEventDraft(day: string): CalendarEventDraft {
  return {
    title: '', description: '', location: '', color: 'default', visibility: 'shared', isAllDay: false,
    startDate: day, endDate: day, startTime: '09:00', endTime: '10:00'
  };
}

/** Convert the server snapshot to the editable device-local form.
 * Keep the snapshot itself for revision and exact timestamp preservation. */
export function draftFromEvent(event: CalendarEvent): CalendarEventDraft | null {
  if (!Number.isSafeInteger(event.revision) || event.revision < 1 || event.deletedAtUtc !== null
      || !isCalendarVisibility(event.visibility)) {
    return null;
  }
  const common = {
    title: event.title, description: event.description ?? '', location: event.location ?? '',
    color: calendarColor(event.color), visibility: event.visibility, isAllDay: event.isAllDay
  };
  if (event.isAllDay) {
    const first = civilDate(event.startDate ?? '');
    const exclusive = civilDate(event.endDateExclusive ?? '');
    if (!first || !exclusive || exclusive <= first) return null;
    exclusive.setUTCDate(exclusive.getUTCDate() - 1);
    return { ...newEventDraft(event.startDate!), ...common,
      endDate: exclusive.toISOString().slice(0, 10) };
  }

  const start = new Date(event.startsAtUtc ?? '');
  const end = new Date(event.endsAtUtc ?? '');
  if (!event.timeZoneId || !Number.isFinite(start.getTime()) || !Number.isFinite(end.getTime())
      || end < start) return null;
  const startWall = wallTime(start);
  const endWall = wallTime(end);
  const startDate = startWall.slice(0, 10);
  const endDate = endWall.slice(0, 10);
  if (!civilDate(startDate) || !civilDate(endDate)) return null;
  return { ...common, startDate, endDate, startTime: startWall.slice(11), endTime: endWall.slice(11) };
}

export function prepareCalendarEvent(
  draft: CalendarEventDraft, zone: string, original: CalendarEvent | null = null
): DraftResult {
  const fail = (error: string): DraftResult => ({ request: null, error });
  const title = draft.title.trim();
  const description = draft.description.trim();
  const location = draft.location.trim();
  if (!title || title.length > 160) return fail('Enter an event title (1–160 characters).');
  if (description.length > 4000 || location.length > 300) {
    return fail('Use at most 4000 characters for the description and 300 for the location.');
  }
  if ([title, description, location].some(value => value.includes('\0'))) {
    return fail('Event text contains an invalid character.');
  }

  const initial = original ? draftFromEvent(original) : null;
  if (original && !initial) return fail('This event cannot be edited. Refresh the calendar.');

  if (!isCalendarColor(draft.color)) return fail('Select a valid event color.');
  if (!isCalendarVisibility(draft.visibility)) return fail('Select valid event visibility.');

  const first = civilDate(draft.startDate);
  const last = civilDate(draft.endDate);
  if (!first || !last || last < first) {
    return fail('Select valid start and end dates, with the end on or after the start.');
  }

  const common = {
    title, description: description || null, location: location || null,
    color: draft.color, visibility: draft.visibility, isAllDay: draft.isAllDay, expectedRevision: original?.revision ?? null
  };

  if (draft.isAllDay) {
    const endDateExclusive = nextCivilDate(last);
    if (!endDateExclusive) return fail('The all-day end date is out of range.');
    return {
      request: { ...common, startsAtUtc: null, endsAtUtc: null, timeZoneId: null,
        startDate: draft.startDate, endDateExclusive },
      error: null
    };
  }

  const currentZone = Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  if (zone !== currentZone) return fail('Your device time zone changed. Close and reopen the editor.');
  // Preserve exact server instants, including seconds, microseconds and
  // already-resolved repeated DST times, for unchanged endpoints.
  const sameStart = initial !== null && !initial.isAllDay
    && initial.startDate === draft.startDate && initial.startTime === draft.startTime;
  const sameEnd = initial !== null && !initial.isAllDay
    && initial.endDate === draft.endDate && initial.endTime === draft.endTime;
  if (original && sameStart && sameEnd) {
    return {
      request: { ...common, startsAtUtc: original.startsAtUtc, endsAtUtc: original.endsAtUtc,
        timeZoneId: original.timeZoneId, startDate: null, endDateExclusive: null },
      error: null
    };
  }
  const start = sameStart && original
    ? new Date(original.startsAtUtc!) : resolveCalendarTime(draft.startDate, draft.startTime);
  const end = sameEnd && original
    ? new Date(original.endsAtUtc!) : resolveCalendarTime(draft.endDate, draft.endTime);
  if (!start || !end) {
    return fail('Choose valid start and end times. Times skipped or repeated during a clock change are not supported yet.');
  }
  if (end <= start) return fail('The end time must be after the start time.');
  return {
    request: { ...common, startsAtUtc: sameStart && original ? original.startsAtUtc : start.toISOString(),
      endsAtUtc: sameEnd && original ? original.endsAtUtc : end.toISOString(),
      timeZoneId: currentZone, startDate: null, endDateExclusive: null },
    error: null
  };
}
