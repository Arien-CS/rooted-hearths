import { CALENDAR_COLORS, calendarColor, calendarColorLabel, isCalendarColor } from './calendar-colors';

describe('calendar color palette', () => {
  it('offers unique named keys with a theme default', () => {
    expect(CALENDAR_COLORS[0].value).toBe('default');
    expect(new Set(CALENDAR_COLORS.map(color => color.value)).size).toBe(CALENDAR_COLORS.length);
    for (const color of CALENDAR_COLORS) {
      expect(isCalendarColor(color.value)).toBe(true);
      expect(calendarColor(color.value)).toBe(color.value);
      expect(calendarColorLabel(color.value)).toBe(color.label);
    }
  });

  it('rejects arbitrary style strings and falls back safely for unknown response colors', () => {
    for (const invalid of ['', 'Sage', '#ff0000', 'url(example.test)', ' rose ', null, undefined]) {
      expect(isCalendarColor(invalid)).toBe(false);
      expect(calendarColor(invalid)).toBe('default');
      expect(calendarColorLabel(invalid)).toBe('Theme default');
    }
  });
});
