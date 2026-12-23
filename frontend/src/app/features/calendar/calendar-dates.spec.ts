import { CalendarEvent } from '../../core/services/calendar.service';
import {
  eventOnDay, eventTimeLabel, localDate, localDateKey, monthDays, monthRange, shiftMonth
} from './calendar-dates';

function event(overrides: Partial<CalendarEvent> = {}): CalendarEvent {
  return {
    id: 'example', householdId: 'example-household', title: 'Fictional appointment',
    description: null, location: null, isAllDay: true, startsAtUtc: null, endsAtUtc: null,
    timeZoneId: null, startDate: '2027-03-14', endDateExclusive: '2027-03-15',
    createdByUserId: 'example-user', createdAtUtc: '2027-01-01T00:00:00Z',
    updatedAtUtc: '2027-01-01T00:00:00Z', revision: 1, deletedAtUtc: null,
    ...overrides
  };
}

describe('calendar date helpers', () => {
  it('preserves all-day dates as local civil dates and exclusive end dates', () => {
    const item = event();
    expect(localDateKey(localDate('2027-03-14'))).toBe('2027-03-14');
    expect(eventOnDay(item, localDate('2027-03-13'))).toBe(false);
    expect(eventOnDay(item, localDate('2027-03-14'))).toBe(true);
    expect(eventOnDay(item, localDate('2027-03-15'))).toBe(false);
    expect(eventTimeLabel(item, '2027-03-14')).toBe('All day');
    expect(eventTimeLabel(item)).toContain('All day');
  });

  it('projects timed events into local day windows including overlap but excluding the end boundary', () => {
    const item = event({
      isAllDay: false, startDate: null, endDateExclusive: null, timeZoneId: 'UTC',
      startsAtUtc: new Date(2027, 2, 13, 23, 0).toISOString(),
      endsAtUtc: new Date(2027, 2, 15, 0, 0).toISOString()
    });
    expect(eventOnDay(item, localDate('2027-03-13'))).toBe(true);
    expect(eventOnDay(item, localDate('2027-03-14'))).toBe(true);
    expect(eventOnDay(item, localDate('2027-03-15'))).toBe(false);
    expect(eventTimeLabel(item, '2027-03-14')).toBe('Continues all day');
  });

  it('uses local month boundaries instead of adding a fixed number of UTC hours', () => {
    const range = monthRange(localDate('2027-03-14'));
    expect(range.startDate).toBe('2027-03-01');
    expect(range.endDateExclusive).toBe('2027-04-01');
    expect(range.startsAtUtc).toBe(new Date(2027, 2, 1).toISOString());
    expect(range.endsAtUtc).toBe(new Date(2027, 3, 1).toISOString());
  });

  it('handles leap years and year boundaries', () => {
    expect(monthDays(localDate('2028-02-01'), [])).toHaveLength(29);
    expect(monthDays(localDate('2027-02-01'), [])).toHaveLength(28);
    expect(localDateKey(shiftMonth(localDate('2027-12-31'), 1))).toBe('2028-01-01');
  });

  it('places a multi-day date-only event on each included day', () => {
    const item = event({ startDate: '2027-03-14', endDateExclusive: '2027-03-17' });
    const days = monthDays(localDate('2027-03-01'), [item]);
    expect(days.filter(day => day.events.length).map(day => day.key))
      .toEqual(['2027-03-14', '2027-03-15', '2027-03-16']);
  });
});
