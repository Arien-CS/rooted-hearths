export type CalendarVisibility = 'shared' | 'private';

export function isCalendarVisibility(value: unknown): value is CalendarVisibility {
  return value === 'shared' || value === 'private';
}

/** Defense in depth for rendering: the API is the authorization boundary. */
export function canViewCalendarEvent(
  event: { visibility: unknown; createdByUserId: string }, userId: string | null
): boolean {
  return userId !== null && userId.length > 0
    && (event.visibility === 'shared'
      || (event.visibility === 'private' && event.createdByUserId === userId));
}
