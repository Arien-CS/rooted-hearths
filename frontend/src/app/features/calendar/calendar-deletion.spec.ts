import type { CalendarEvent } from '../../core/services/calendar.service';
import { canChangeDeletion, confirmsDeletionChange, matchesCalendarView } from './calendar-deletion';

describe('calendar deletion state', () => {
  const deletedAt = '2027-01-01T00:00:00Z';
  const original: CalendarEvent = {
    id: 'fictional-event', householdId: 'home-1', title: 'Fictional event',
    description: null, location: null, color: 'sage', visibility: 'shared', isAllDay: true,
    startsAtUtc: null, endsAtUtc: null, timeZoneId: null,
    startDate: '2027-01-05', endDateExclusive: '2027-01-06',
    createdByUserId: 'example-user', createdAtUtc: deletedAt, updatedAtUtc: deletedAt,
    revision: 1, deletedAtUtc: null
  };
  const deleted = { ...original, revision: 2, deletedAtUtc: deletedAt };

  it('separates active and recoverable events and rejects other households in both views', () => {
    expect(matchesCalendarView(original, 'home-1', false)).toBe(true);
    expect(matchesCalendarView(deleted, 'home-1', true)).toBe(true);
    expect(matchesCalendarView(deleted, 'home-1', false)).toBe(false);
    expect(matchesCalendarView(original, 'home-1', true)).toBe(false);
    expect(matchesCalendarView(deleted, 'home-2', true)).toBe(false);
    expect(matchesCalendarView(original, 'home-2', false)).toBe(false);
    expect(matchesCalendarView({ ...deleted, deletedAtUtc: 'invalid' }, 'home-1', true)).toBe(false);
  });

  it('requires a positive safe revision and the matching original state', () => {
    expect(canChangeDeletion(original, 'home-1', 'delete')).toBe(true);
    expect(canChangeDeletion(deleted, 'home-1', 'restore')).toBe(true);
    expect(canChangeDeletion(deleted, 'home-1', 'delete')).toBe(false);
    expect(canChangeDeletion(original, 'home-1', 'restore')).toBe(false);
    expect(canChangeDeletion(deleted, 'home-2', 'restore')).toBe(false);
    expect(canChangeDeletion({ ...original, revision: 0 }, 'home-1', 'delete')).toBe(false);
    expect(canChangeDeletion({ ...original, revision: Number.MAX_SAFE_INTEGER + 1 }, 'home-1', 'delete')).toBe(false);
  });

  it('confirms only a matching event with an increased safe revision and the requested state', () => {
    expect(confirmsDeletionChange(original, deleted, 'delete')).toBe(true);
    expect(confirmsDeletionChange(deleted, { ...original, revision: 3 }, 'restore')).toBe(true);
    expect(confirmsDeletionChange(original, { ...deleted, id: 'other' }, 'delete')).toBe(false);
    expect(confirmsDeletionChange(original, { ...deleted, householdId: 'home-2' }, 'delete')).toBe(false);
    expect(confirmsDeletionChange(original, { ...deleted, revision: 1 }, 'delete')).toBe(false);
    expect(confirmsDeletionChange(original, { ...deleted, revision: Number.MAX_SAFE_INTEGER + 1 }, 'delete')).toBe(false);
    expect(confirmsDeletionChange(original, { ...original, revision: 2 }, 'delete')).toBe(false);
    expect(confirmsDeletionChange(deleted, { ...deleted, revision: 3 }, 'restore')).toBe(false);
  });

  it('never accepts a deletion or recovery response that changes visibility or creator', () => {
    const privateEvent: CalendarEvent = { ...original, visibility: 'private' };
    const privateDeleted: CalendarEvent = { ...deleted, visibility: 'private' };
    expect(confirmsDeletionChange(privateEvent, privateDeleted, 'delete')).toBe(true);
    expect(confirmsDeletionChange(privateEvent, deleted, 'delete')).toBe(false);
    expect(confirmsDeletionChange(privateDeleted, { ...original, revision: 3 }, 'restore')).toBe(false);
    expect(confirmsDeletionChange(privateDeleted,
      { ...privateEvent, revision: 3, createdByUserId: 'different-user' }, 'restore')).toBe(false);
  });

});
