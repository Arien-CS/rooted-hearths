import type { CalendarEvent, CalendarRange } from '../../core/services/calendar.service';

export type CalendarPeriod = 'day' | 'week' | 'month';
export type CalendarView = CalendarPeriod | 'agenda';

export interface CalendarDay {
  key: string;
  number: number;
  label: string;
  events: CalendarEvent[];
  allDayEvents: CalendarEvent[];
  timedEvents: CalendarEvent[];
}

export function localDateKey(date: Date): string {
  const year = String(date.getFullYear()).padStart(4, '0');
  const month = String(date.getMonth() + 1).padStart(2, '0');
  const day = String(date.getDate()).padStart(2, '0');
  return `${year}-${month}-${day}`;
}

// A calendar date is not an instant. Never parse YYYY-MM-DD with new Date(string),
// which interprets midnight UTC and can move an all-day event to a different date.
export function localDate(key: string): Date {
  const [year, month, day] = key.split('-').map(Number);
  if (year === undefined || month === undefined || day === undefined) {
    throw new Error('Invalid calendar date.');
  }
  const result = new Date(0);
  result.setFullYear(year, month - 1, day);
  result.setHours(0, 0, 0, 0);
  return result;
}

export function monthStart(date: Date): Date {
  return localDate(`${localDateKey(date).slice(0, 7)}-01`);
}

export function shiftMonth(date: Date, offset: number): Date {
  const result = monthStart(date);
  result.setMonth(result.getMonth() + offset);
  return result;
}

export function shiftDate(date: Date, days: number): Date {
  const result = new Date(date.getTime());
  result.setDate(result.getDate() + days);
  result.setHours(0, 0, 0, 0);
  return result;
}

export function nextDate(date: Date): Date {
  return shiftDate(date, 1);
}

export function weekStart(date: Date): Date {
  // Match the existing Sunday-first month grid.
  return shiftDate(date, -date.getDay());
}

export function periodStart(date: Date, period: CalendarPeriod): Date {
  if (period === 'month') return monthStart(date);
  if (period === 'week') return weekStart(date);
  return shiftDate(date, 0);
}

export function shiftPeriod(date: Date, period: CalendarPeriod, offset: number): Date {
  // For weeks, preserve the selected weekday across navigation.
  return period === 'month' ? shiftMonth(date, offset)
    : shiftDate(date, offset * (period === 'week' ? 7 : 1));
}

export function periodRange(date: Date, period: CalendarPeriod): CalendarRange {
  const start = periodStart(date, period);
  const end = shiftPeriod(start, period, 1);
  return {
    startDate: localDateKey(start), endDateExclusive: localDateKey(end),
    startsAtUtc: start.toISOString(), endsAtUtc: end.toISOString()
  };
}

export function monthRange(month: Date): CalendarRange {
  return periodRange(month, 'month');
}

export function periodLabel(date: Date, period: CalendarPeriod): string {
  if (period === 'month') return date.toLocaleDateString(undefined, { month: 'long', year: 'numeric' });
  if (period === 'day') {
    return date.toLocaleDateString(undefined, { weekday: 'short', month: 'short', day: 'numeric', year: 'numeric' });
  }
  const first = weekStart(date);
  const last = shiftDate(first, 6);
  const firstOptions: Intl.DateTimeFormatOptions = { month: 'short', day: 'numeric' };
  if (first.getFullYear() !== last.getFullYear()) firstOptions.year = 'numeric';
  const firstLabel = first.toLocaleDateString(undefined, firstOptions);
  const lastLabel = last.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
  return firstLabel + ' – ' + lastLabel;
}

export function eventOnDay(event: CalendarEvent, day: Date): boolean {
  const key = localDateKey(day);
  const tomorrow = nextDate(day);
  if (event.isAllDay) {
    return event.startDate !== null && event.endDateExclusive !== null
      && event.startDate <= key && event.endDateExclusive > key;
  }
  if (!event.startsAtUtc || !event.endsAtUtc) {
    return false;
  }
  return Date.parse(event.startsAtUtc) < tomorrow.getTime()
    && Date.parse(event.endsAtUtc) > day.getTime();
}

export function eventOrder(a: CalendarEvent, b: CalendarEvent): number {
  const aDay = a.isAllDay ? (a.startDate ?? '') : localDateKey(new Date(a.startsAtUtc ?? ''));
  const bDay = b.isAllDay ? (b.startDate ?? '') : localDateKey(new Date(b.startsAtUtc ?? ''));
  return aDay.localeCompare(bDay) || Number(b.isAllDay) - Number(a.isAllDay)
    || (a.isAllDay ? 0 : Date.parse(a.startsAtUtc ?? '') - Date.parse(b.startsAtUtc ?? ''))
    || a.title.localeCompare(b.title) || a.id.localeCompare(b.id);
}

export function periodDays(anchor: Date, period: CalendarPeriod, events: CalendarEvent[]): CalendarDay[] {
  const start = periodStart(anchor, period);
  const end = shiftPeriod(start, period, 1);
  const days: CalendarDay[] = [];
  for (let date = start; date < end; date = nextDate(date)) {
    const key = localDateKey(date);
    const overlapping = events.filter(event => eventOnDay(event, date)).sort(eventOrder);
    days.push({
      key, number: date.getDate(),
      label: date.toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' }),
      events: overlapping,
      allDayEvents: overlapping.filter(event => event.isAllDay),
      timedEvents: overlapping.filter(event => !event.isAllDay)
    });
  }
  return days;
}

export function monthDays(month: Date, events: CalendarEvent[]): CalendarDay[] {
  return periodDays(month, 'month', events);
}

export function eventTimeLabel(event: CalendarEvent, selectedDay?: string): string {
  if (event.isAllDay) {
    if (!event.startDate || !event.endDateExclusive) return 'All day';
    const start = localDate(event.startDate);
    if (localDateKey(nextDate(start)) === event.endDateExclusive) {
      return selectedDay ? 'All day' : `${start.toLocaleDateString(undefined, { month: 'short', day: 'numeric' })} · All day`;
    }
    const last = localDate(event.endDateExclusive);
    last.setDate(last.getDate() - 1);
    return `All day · ${start.toLocaleDateString(undefined, { month: 'short', day: 'numeric' })} – ${last.toLocaleDateString(undefined, { month: 'short', day: 'numeric' })}`;
  }
  if (!event.startsAtUtc || !event.endsAtUtc) return 'Time unavailable';
  const start = new Date(event.startsAtUtc);
  const end = new Date(event.endsAtUtc);
  const options: Intl.DateTimeFormatOptions = { hour: 'numeric', minute: '2-digit' };
  const format = (value: Date) => value.toLocaleTimeString(undefined, options);
  if (!selectedDay) {
    const date = (value: Date) => value.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
    return localDateKey(start) === localDateKey(end)
      ? `${date(start)} · ${format(start)} – ${format(end)}`
      : `${date(start)}, ${format(start)} – ${date(end)}, ${format(end)}`;
  }
  const day = localDate(selectedDay);
  const tomorrow = nextDate(day);
  const startsEarlier = start < day;
  const endsLater = end >= tomorrow;
  if (startsEarlier && endsLater) return 'Continues all day';
  if (startsEarlier) return `Continues until ${format(end)}`;
  if (endsLater) return `${format(start)} onwards`;
  return `${format(start)} – ${format(end)}`;
}
