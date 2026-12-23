import type { CalendarEvent } from '../../core/services/calendar.service';

export type CalendarDeletionAction = 'delete' | 'restore';

export function matchesCalendarView(event: CalendarEvent, householdId: string, deleted: boolean): boolean {
  return event.householdId === householdId && (deleted
    ? typeof event.deletedAtUtc === 'string' && Number.isFinite(Date.parse(event.deletedAtUtc))
    : event.deletedAtUtc === null);
}

export function canChangeDeletion(
  event: CalendarEvent, householdId: string, action: CalendarDeletionAction
): boolean {
  return matchesCalendarView(event, householdId, action === 'restore')
    && Number.isSafeInteger(event.revision) && event.revision >= 1;
}

/** Validate identity, revision and the requested state before reporting success.
 * The actual contents of either view still come from a fresh authorized list. */
export function confirmsDeletionChange(
  original: CalendarEvent, saved: CalendarEvent, action: CalendarDeletionAction
): boolean {
  return saved.id === original.id
    && saved.visibility === original.visibility
    && saved.createdByUserId === original.createdByUserId
    && matchesCalendarView(saved, original.householdId, action === 'delete')
    && Number.isSafeInteger(saved.revision) && saved.revision > original.revision;
}
