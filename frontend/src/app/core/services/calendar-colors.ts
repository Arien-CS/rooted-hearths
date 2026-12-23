// Store named keys rather than CSS strings. Themes can remap the swatches.
export const CALENDAR_COLORS = [
  { value: 'default', label: 'Theme default' },
  { value: 'blue', label: 'Blue' },
  { value: 'sage', label: 'Sage green' },
  { value: 'rose', label: 'Dusty rose' },
  { value: 'amber', label: 'Amber' },
  { value: 'violet', label: 'Violet' },
  { value: 'teal', label: 'Teal' }
] as const;

export type CalendarColor = typeof CALENDAR_COLORS[number]['value'];

export function isCalendarColor(value: unknown): value is CalendarColor {
  return CALENDAR_COLORS.some(color => color.value === value);
}

/** Unknown or missing server values are displayed with the theme default. */
export function calendarColor(value: unknown): CalendarColor {
  return isCalendarColor(value) ? value : 'default';
}

export function calendarColorLabel(value: unknown): string {
  const key = calendarColor(value);
  return CALENDAR_COLORS.find(color => color.value === key)?.label ?? 'Theme default';
}
