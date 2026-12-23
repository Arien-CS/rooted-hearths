import type { CalendarEvent } from '../../core/services/calendar.service';
import {
  draftFromEvent, newEventDraft, prepareCalendarEvent, resolveCalendarTime
} from './calendar-event-draft';

describe('calendar event draft', () => {
  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  const draft = () => ({ ...newEventDraft('2027-03-14'), title: ' Fictional event ' });

  it('prefills the selected date and converts local timed values to UTC', () => {
    const result = prepareCalendarEvent(draft(), zone);
    expect(result.error).toBeNull();
    expect(result.request).toEqual({
      title: 'Fictional event', description: null, location: null, color: 'default', visibility: 'shared', isAllDay: false,
      startsAtUtc: new Date(2027, 2, 14, 9).toISOString(),
      endsAtUtc: new Date(2027, 2, 14, 10).toISOString(),
      timeZoneId: zone, startDate: null, endDateExclusive: null, expectedRevision: null
    });
  });

  it('keeps inclusive all-day dates independent of time zone and clears timed fields', () => {
    const result = prepareCalendarEvent({
      ...draft(), isAllDay: true, startDate: '2027-12-31', endDate: '2027-12-31'
    }, 'not-relevant-for-all-day');
    expect(result.request).toEqual({
      title: 'Fictional event', description: null, location: null, color: 'default', visibility: 'shared', isAllDay: true,
      startsAtUtc: null, endsAtUtc: null, timeZoneId: null,
      startDate: '2027-12-31', endDateExclusive: '2028-01-01', expectedRevision: null
    });
  });

  it('supports a multi-day all-day event spanning leap day', () => {
    const result = prepareCalendarEvent({ ...draft(), isAllDay: true,
      startDate: '2028-02-28', endDate: '2028-02-29'
    }, zone);
    expect(result.request?.endDateExclusive).toBe('2028-03-01');
  });

  it('rejects a blank title, oversized text and invalid dates', () => {
    expect(prepareCalendarEvent({ ...draft(), title: '  ' }, zone).request).toBeNull();
    expect(prepareCalendarEvent({ ...draft(), title: 'x'.repeat(161) }, zone).request).toBeNull();
    expect(prepareCalendarEvent({ ...draft(), description: 'x'.repeat(4001) }, zone).request).toBeNull();
    expect(prepareCalendarEvent({ ...draft(), startDate: '2027-02-30' }, zone).request).toBeNull();
    expect(prepareCalendarEvent({ ...draft(), location: 'bad\0location' }, zone).request).toBeNull();
  });

  it('rejects invalid time order and a changed device zone', () => {
    expect(prepareCalendarEvent({ ...draft(), endTime: '08:00' }, zone).request).toBeNull();
    expect(prepareCalendarEvent({ ...draft(), endTime: '09:00' }, zone).request).toBeNull();
    expect(prepareCalendarEvent(draft(), 'not-current-zone').request).toBeNull();
    expect(resolveCalendarTime('2027-03-14', '25:00')).toBeNull();
    expect(resolveCalendarTime('2027-02-30', '09:00')).toBeNull();
  });

  it('supports an overnight timed event with a following end date', () => {
    const result = prepareCalendarEvent({
      ...draft(), startTime: '23:00', endDate: '2027-03-15', endTime: '01:00'
    }, zone);
    expect(result.request?.endsAtUtc).toBe(new Date(2027, 2, 15, 1).toISOString());
  });

  function savedEvent(overrides: Partial<CalendarEvent> = {}): CalendarEvent {
    return {
      id: 'event-1', householdId: 'household-1', title: 'Original event',
      description: null, location: null, color: 'sage', visibility: 'shared', isAllDay: false,
      startsAtUtc: '2027-04-15T14:15:37.123456Z',
      endsAtUtc: '2027-04-15T15:30:18.654321Z', timeZoneId: 'America/Denver',
      startDate: null, endDateExclusive: null,
      createdByUserId: 'example-user', createdAtUtc: '2027-01-01T00:00:00Z',
      updatedAtUtc: '2027-01-01T00:00:00Z', revision: 4, deletedAtUtc: null,
      ...overrides
    };
  }

  it('prefills an existing timed event in the device zone and preserves its exact times on a text edit', () => {
    const event = savedEvent();
    const initial = draftFromEvent(event)!;
    const local = new Date(event.startsAtUtc!);
    expect(initial.startTime).toBe(
      String(local.getHours()).padStart(2, '0') + ':' + String(local.getMinutes()).padStart(2, '0'));
    const result = prepareCalendarEvent({ ...initial, title: 'Renamed' }, zone, event);
    expect(result.request).toEqual({
      title: 'Renamed', description: null, location: null, color: 'sage', visibility: 'shared', isAllDay: false,
      startsAtUtc: event.startsAtUtc, endsAtUtc: event.endsAtUtc,
      timeZoneId: event.timeZoneId, startDate: null, endDateExclusive: null, expectedRevision: 4
    });
  });

  it('preserves the unchanged endpoint when rescheduling and records the current zone', () => {
    const event = savedEvent();
    const initial = draftFromEvent(event)!;
    const result = prepareCalendarEvent({
      ...initial, endDate: '2027-04-17', endTime: '12:00'
    }, zone, event);
    expect(result.request?.startsAtUtc).toBe(event.startsAtUtc);
    expect(result.request?.endsAtUtc).toBe(new Date('2027-04-17T12:00').toISOString());
    expect(result.request?.timeZoneId).toBe(zone);
    expect(result.request?.expectedRevision).toBe(4);
  });

  it('prefills an all-day event with the inclusive last date and preserves its range', () => {
    const event = savedEvent({
      isAllDay: true, startsAtUtc: null, endsAtUtc: null, timeZoneId: null,
      startDate: '2028-02-28', endDateExclusive: '2028-03-01'
    });
    const initial = draftFromEvent(event)!;
    expect(initial.endDate).toBe('2028-02-29');
    expect(prepareCalendarEvent({ ...initial, title: 'Edited' }, zone, event).request)
      .toMatchObject({ startDate: event.startDate, endDateExclusive: event.endDateExclusive,
        expectedRevision: 4, startsAtUtc: null, endsAtUtc: null, timeZoneId: null });
  });

  it('can change event kind while retaining its revision', () => {
    const event = savedEvent();
    const initial = draftFromEvent(event)!;
    const result = prepareCalendarEvent({ ...initial, isAllDay: true }, zone, event);
    expect(result.request).toMatchObject({
      isAllDay: true, expectedRevision: 4, startsAtUtc: null, endsAtUtc: null, timeZoneId: null
    });
  });

  it('refuses to edit an unsafe revision, deleted event or invalid date range', () => {
    expect(draftFromEvent(savedEvent({ revision: Number.MAX_SAFE_INTEGER + 1 }))).toBeNull();
    expect(draftFromEvent(savedEvent({ deletedAtUtc: '2027-01-01T00:00:00Z' }))).toBeNull();
    expect(draftFromEvent(savedEvent({ endsAtUtc: 'invalid' }))).toBeNull();
    expect(prepareCalendarEvent(draft(), zone, savedEvent({ revision: 0 })).request).toBeNull();
  });


  it('prefills a saved color and sends a color-only edit without modifying times', () => {
    const event = savedEvent({ color: 'violet' });
    const initial = draftFromEvent(event)!;
    expect(initial.color).toBe('violet');
    const result = prepareCalendarEvent({ ...initial, color: 'teal' }, zone, event);
    expect(result.request).toMatchObject({
      color: 'teal', expectedRevision: event.revision, startsAtUtc: event.startsAtUtc,
      endsAtUtc: event.endsAtUtc, timeZoneId: event.timeZoneId
    });
  });

  it('allows resetting to the theme default and rejects arbitrary colors', () => {
    const event = savedEvent({ color: 'rose' });
    const initial = draftFromEvent(event)!;
    expect(prepareCalendarEvent({ ...initial, color: 'default' }, zone, event).request?.color).toBe('default');
    expect(prepareCalendarEvent({ ...initial, color: '#ff0000' }, zone, event).request).toBeNull();
    expect(prepareCalendarEvent({ ...draft(), color: 'teal' }, zone).request?.color).toBe('teal');
  });


  it('defaults to shared, prefills private visibility and preserves exact times when changing visibility', () => {
    expect(newEventDraft('2027-03-14').visibility).toBe('shared');
    const event = savedEvent({ visibility: 'private' });
    const initial = draftFromEvent(event)!;
    expect(initial.visibility).toBe('private');
    expect(prepareCalendarEvent({ ...initial, title: 'Edited' }, zone, event).request)
      .toMatchObject({ visibility: 'private', expectedRevision: event.revision });
    expect(prepareCalendarEvent({ ...initial, visibility: 'shared' }, zone, event).request)
      .toMatchObject({ visibility: 'shared', startsAtUtc: event.startsAtUtc,
        endsAtUtc: event.endsAtUtc, timeZoneId: event.timeZoneId, expectedRevision: event.revision });
  });

  it('rejects invalid visibility instead of falling back to shared', () => {
    expect(prepareCalendarEvent({ ...draft(), visibility: 'public' }, zone).request).toBeNull();
    expect(draftFromEvent({ ...savedEvent(), visibility: undefined! })).toBeNull();
  });

});
