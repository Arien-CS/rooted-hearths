import {
  newEventDraft, prepareCalendarEvent, resolveCalendarTime
} from './calendar-event-draft';

describe('calendar event draft', () => {
  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  const draft = () => ({ ...newEventDraft('2027-03-14'), title: ' Fictional event ' });

  it('prefills the selected date and converts local timed values to UTC', () => {
    const result = prepareCalendarEvent(draft(), zone);
    expect(result.error).toBeNull();
    expect(result.request).toEqual({
      title: 'Fictional event', description: null, location: null, isAllDay: false,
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
      title: 'Fictional event', description: null, location: null, isAllDay: true,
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
});
