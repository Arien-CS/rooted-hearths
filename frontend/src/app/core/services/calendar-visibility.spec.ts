import { canViewCalendarEvent, isCalendarVisibility } from './calendar-visibility';

describe('calendar visibility', () => {
  const creator = 'fictional-creator';
  const other = 'fictional-member';

  it('accepts only the two defined visibility keys', () => {
    expect(isCalendarVisibility('shared')).toBe(true);
    expect(isCalendarVisibility('private')).toBe(true);
    for (const invalid of [undefined, null, '', 'Private', ' shared ', 'public', true, {}]) {
      expect(isCalendarVisibility(invalid)).toBe(false);
      expect(canViewCalendarEvent({ visibility: invalid, createdByUserId: creator }, creator)).toBe(false);
    }
  });

  it('does not render a private event from another account or any event without a session', () => {
    const personal = { visibility: 'private', createdByUserId: creator };
    const shared = { visibility: 'shared', createdByUserId: creator };
    expect(canViewCalendarEvent(personal, creator)).toBe(true);
    expect(canViewCalendarEvent(personal, other)).toBe(false);
    expect(canViewCalendarEvent(personal, null)).toBe(false);
    expect(canViewCalendarEvent(shared, other)).toBe(true);
    expect(canViewCalendarEvent(shared, null)).toBe(false);
    expect(canViewCalendarEvent(shared, '')).toBe(false);
  });
});
