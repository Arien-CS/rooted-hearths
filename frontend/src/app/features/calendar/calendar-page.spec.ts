import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { vi } from 'vitest';
import { CalendarPage } from './calendar-page';
import { CalendarEvent, CalendarRange, CalendarService } from '../../core/services/calendar.service';
import { AuthService } from '../../core/services/auth.service';
import { HouseholdService } from '../../core/services/household.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';
import { localDateKey, monthRange, nextDate, shiftMonth } from './calendar-dates';

describe('CalendarPage', () => {
  let fixture: ComponentFixture<CalendarPage>;
  const household = { id: 'selected-household', name: 'Selected household', role: 'Member' as const };
  const other = { id: 'other-household', name: 'Other household', role: 'Owner' as const };
  const userId = 'example-user';
  const getSession = vi.fn();
  const getHouseholds = vi.fn();
  const getSelection = vi.fn();
  const saveSelection = vi.fn();
  const clearSelection = vi.fn();
  const list = vi.fn();
  const create = vi.fn();
  const edit = vi.fn();
  const navigateByUrl = vi.fn();

  function currentEvent(overrides: Partial<CalendarEvent> = {}): CalendarEvent {
    const now = new Date();
    return {
      id: 'event-1', householdId: household.id, title: 'Fictional shared event',
      description: 'Fictional description', location: 'Fictional location', isAllDay: true,
      startsAtUtc: null, endsAtUtc: null, timeZoneId: null,
      startDate: localDateKey(now), endDateExclusive: localDateKey(nextDate(now)),
      createdByUserId: userId, createdAtUtc: now.toISOString(), updatedAtUtc: now.toISOString(),
      revision: 1, deletedAtUtc: null, ...overrides
    };
  }

  beforeEach(async () => {
    vi.resetAllMocks();
    getSession.mockReturnValue(of({ userId }));
    getHouseholds.mockReturnValue(of([other, household]));
    getSelection.mockReturnValue(household.id);
    list.mockReturnValue(of([currentEvent()]));
    create.mockReturnValue(of(currentEvent()));
    edit.mockReturnValue(of(currentEvent({ revision: 2 })));
    navigateByUrl.mockResolvedValue(true);
    await TestBed.configureTestingModule({
      imports: [CalendarPage],
      providers: [
        { provide: AuthService, useValue: { getSession } },
        { provide: HouseholdService, useValue: { getHouseholds } },
        { provide: HouseholdSelectionService, useValue: { getSelection, saveSelection, clearSelection } },
        { provide: CalendarService, useValue: { list, create, edit } },
        { provide: Router, useValue: { navigateByUrl } }
      ]
    }).compileComponents();
  });

  function render(): void {
    fixture = TestBed.createComponent(CalendarPage);
    fixture.detectChanges();
  }

  function click(selector: string): void {
    (fixture.nativeElement.querySelector(selector) as HTMLButtonElement).click();
    fixture.detectChanges();
  }

  it('loads the remembered household only after validating the session and accessible list', () => {
    render();
    expect(getSession).toHaveBeenCalledTimes(1);
    expect(getHouseholds).toHaveBeenCalledTimes(1);
    expect(getSelection).toHaveBeenCalledWith(userId);
    expect(list).toHaveBeenCalledWith(household.id, monthRange(new Date()));
    expect(fixture.nativeElement.textContent).toContain(household.name);
    expect(fixture.nativeElement.textContent).not.toContain(other.name);
    expect(fixture.nativeElement.querySelector('.selected-day-events').textContent)
      .toContain('Fictional shared event');
  });

  it('shows the agenda without issuing another request', () => {
    render();
    click('.agenda-view');
    expect(fixture.nativeElement.querySelector('.month-agenda').textContent).toContain('Fictional shared event');
    expect(fixture.nativeElement.querySelector('.month-grid')).toBeNull();
    expect(list).toHaveBeenCalledTimes(1);
    click('.month-view');
    expect(fixture.nativeElement.querySelector('.month-grid')).not.toBeNull();
  });

  it('clears old events while navigating and fetches the next visible month', () => {
    render();
    const next = new Subject<CalendarEvent[]>();
    list.mockReturnValue(next);
    click('.month-next');
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(shiftMonth(new Date(), 1)));
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.textContent).toContain('Loading events');
    click('.month-next');
    expect(list).toHaveBeenCalledTimes(2);
    next.next([]);
    next.complete();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('No events on this day');
  });

  it('does not display another household\'s events or deleted events even if returned', () => {
    list.mockReturnValue(of([
      currentEvent(),
      currentEvent({ id: 'foreign', householdId: other.id, title: 'Foreign private event' }),
      currentEvent({ id: 'deleted', deletedAtUtc: new Date().toISOString(), title: 'Deleted private event' })
    ]));
    render();
    expect(fixture.nativeElement.textContent).not.toContain('Foreign private event');
    expect(fixture.nativeElement.textContent).not.toContain('Deleted private event');
  });

  it('does not load an inaccessible remembered selection', () => {
    getSelection.mockReturnValue('revoked-household');
    render();
    expect(list).toHaveBeenCalledWith(other.id, expect.any(Object));
    expect(saveSelection).toHaveBeenCalledWith(userId, other.id);
  });

  it('does not query any events when there is no accessible household', () => {
    getHouseholds.mockReturnValue(of([]));
    render();
    expect(list).not.toHaveBeenCalled();
    expect(clearSelection).toHaveBeenCalledWith(userId);
    expect(fixture.nativeElement.textContent).toContain('Choose or create a household');
  });

  it('removes private data and remembered selection when access is revoked on refresh', () => {
    render();
    list.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    click('.calendar-refresh');
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.textContent).toContain('no longer have access');
    expect(clearSelection).toHaveBeenCalledWith(userId);
    expect(fixture.nativeElement.querySelector('.month-grid')).toBeNull();
  });

  it('redirects to login without loading households after session loss', () => {
    getSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    render();
    expect(getHouseholds).not.toHaveBeenCalled();
    expect(list).not.toHaveBeenCalled();
    expect(navigateByUrl).toHaveBeenCalledWith('/login');
  });

  it('shows a recoverable error rather than a misleading empty calendar on fetch failure', () => {
    list.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 })));
    render();
    expect(fixture.nativeElement.textContent).toContain('Unable to load the calendar');
    expect(fixture.nativeElement.textContent).not.toContain('No events on this day');
    click('.calendar-refresh');
    expect(fixture.nativeElement.textContent).toContain('Fictional shared event');
  });

  it('waits for the session and accessible households before using the selection', () => {
    const pending = new Subject<{ userId: string }>();
    getSession.mockReturnValue(pending);
    render();
    expect(getSelection).not.toHaveBeenCalled();
    expect(list).not.toHaveBeenCalled();
    pending.next({ userId });
    pending.complete();
    fixture.detectChanges();
    expect(list).toHaveBeenCalledWith(household.id, expect.any(Object) as CalendarRange);
  });
  function setInput(selector: string, value: string): void {
    const field = fixture.nativeElement.querySelector(selector) as HTMLInputElement;
    field.value = value;
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function submitEvent(): void {
    fixture.nativeElement.querySelector('app-calendar-event-editor form')
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    fixture.detectChanges();
  }

  it('prefills the selected calendar day, validates title and creates a timed event', () => {
    render();
    const first = fixture.nativeElement.querySelector('.calendar-day') as HTMLButtonElement;
    first.click();
    fixture.detectChanges();
    click('.create-event');
    const day = monthRange(new Date()).startDate;
    expect(fixture.nativeElement.querySelector('#event-start-date').value).toBe(day);
    expect(fixture.nativeElement.querySelector('#event-end-date').value).toBe(day);
    submitEvent();
    expect(create).not.toHaveBeenCalled();
    setInput('#event-title', 'New meeting');
    const saved = currentEvent({
      title: 'New meeting', isAllDay: false,
      startsAtUtc: new Date(day + 'T09:00').toISOString(),
      endsAtUtc: new Date(day + 'T10:00').toISOString(),
      timeZoneId: Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC',
      startDate: null, endDateExclusive: null
    });
    create.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(create).toHaveBeenCalledWith(household.id, expect.objectContaining({
      title: 'New meeting', expectedRevision: null, isAllDay: false,
      startsAtUtc: saved.startsAtUtc, endsAtUtc: saved.endsAtUtc,
      startDate: null, endDateExclusive: null
    }));
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Event created.');
    expect(fixture.nativeElement.querySelector('.selected-day-events').textContent).toContain('New meeting');
    expect(list).toHaveBeenCalledTimes(2);
  });

  it('creates a date-only all-day event and blocks duplicate submissions while pending', () => {
    render();
    click('.create-event');
    click('#event-all-day');
    setInput('#event-title', 'Fictional holiday');
    setInput('#event-start-date', '2027-12-31');
    setInput('#event-end-date', '2027-12-31');
    const pending = new Subject<CalendarEvent>();
    create.mockReturnValue(pending);
    submitEvent();
    submitEvent();
    expect(create).toHaveBeenCalledTimes(1);
    expect(create).toHaveBeenCalledWith(household.id, expect.objectContaining({
      title: 'Fictional holiday', isAllDay: true, startDate: '2027-12-31',
      endDateExclusive: '2028-01-01', startsAtUtc: null, endsAtUtc: null, timeZoneId: null
    }));
    expect(fixture.nativeElement.querySelector('.editor-cancel').disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('.month-next').disabled).toBe(true);
    const saved = currentEvent({ title: 'Fictional holiday',
      startDate: '2027-12-31', endDateExclusive: '2028-01-01' });
    list.mockReturnValue(of([saved]));
    pending.next(saved);
    pending.complete();
    fixture.detectChanges();
    expect(list).toHaveBeenLastCalledWith(household.id, expect.objectContaining({
      startDate: '2027-12-01', endDateExclusive: '2028-01-01'
    }));
    expect(fixture.nativeElement.querySelector('.selected-day-events').textContent).toContain('Fictional holiday');
  });

  it('preserves the form on a known validation failure', () => {
    render();
    click('.create-event');
    setInput('#event-title', 'Original draft');
    create.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 400 })));
    submitEvent();
    expect(fixture.nativeElement.textContent).toContain('event details were rejected');
    expect(fixture.nativeElement.querySelector('#event-title').value).toBe('Original draft');
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(false);
  });

  it('blocks retries after an uncertain save until the calendar is reviewed', () => {
    render();
    click('.create-event');
    setInput('#event-title', 'Original draft');
    create.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    submitEvent();
    expect(fixture.nativeElement.textContent).toContain('save could not be confirmed');
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(true);
    submitEvent();
    expect(create).toHaveBeenCalledTimes(1);
    click('.editor-cancel');
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(list).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.textContent).toContain('Check this calendar');
  });

  it('clears private calendar content and the editor on a denied creation', () => {
    render();
    click('.create-event');
    setInput('#event-title', 'Private draft');
    create.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    submitEvent();
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.textContent).not.toContain('Private draft');
    expect(clearSelection).toHaveBeenCalledWith(userId);
  });

  it('cancels a draft without issuing a request', () => {
    render();
    click('.create-event');
    setInput('#event-title', 'Canceled draft');
    click('.editor-cancel');
    expect(create).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(fixture.nativeElement.querySelector('.month-next').disabled).toBe(false);
  });


  it('prefills event details and sends the original revision to the edit operation', () => {
    const original = currentEvent({ revision: 3 });
    list.mockReturnValue(of([original]));
    render();
    click('.selected-day-events .edit-event');
    expect(fixture.nativeElement.querySelector('#event-editor-title').textContent).toContain('Edit event');
    expect(fixture.nativeElement.querySelector('#event-title').value).toBe(original.title);
    expect(fixture.nativeElement.querySelector('#event-description').value).toBe(original.description);
    expect(fixture.nativeElement.querySelector('#event-location').value).toBe(original.location);
    expect(fixture.nativeElement.querySelector('#event-all-day').checked).toBe(true);
    expect(fixture.nativeElement.querySelector('#event-start-date').value).toBe(original.startDate);
    expect(fixture.nativeElement.querySelector('#event-end-date').value).toBe(original.startDate);
    setInput('#event-title', 'Updated event');
    const saved = { ...original, title: 'Updated event', revision: 4 };
    edit.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(edit).toHaveBeenCalledWith(household.id, original.id, expect.objectContaining({
      title: saved.title, expectedRevision: 3, startDate: original.startDate,
      endDateExclusive: original.endDateExclusive, isAllDay: true
    }));
    expect(create).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Event updated.');
    expect(fixture.nativeElement.querySelector('.selected-day-events').textContent).toContain(saved.title);
    expect(list).toHaveBeenCalledTimes(2);
  });

  it('edits from the agenda and prevents double submission while moving an event to another month', () => {
    render();
    click('.agenda-view');
    click('.month-agenda .edit-event');
    setInput('#event-start-date', '2028-02-28');
    setInput('#event-end-date', '2028-02-29');
    const pending = new Subject<CalendarEvent>();
    edit.mockReturnValue(pending);
    submitEvent();
    submitEvent();
    expect(edit).toHaveBeenCalledTimes(1);
    expect(edit).toHaveBeenCalledWith(household.id, 'event-1', expect.objectContaining({
      expectedRevision: 1, startDate: '2028-02-28', endDateExclusive: '2028-03-01'
    }));
    expect(fixture.nativeElement.querySelector('.editor-cancel').disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('.calendar-refresh').disabled).toBe(true);
    const saved = currentEvent({ revision: 2, startDate: '2028-02-28', endDateExclusive: '2028-03-01' });
    list.mockReturnValue(of([saved]));
    pending.next(saved);
    pending.complete();
    fixture.detectChanges();
    expect(list).toHaveBeenLastCalledWith(household.id, expect.objectContaining({
      startDate: '2028-02-01', endDateExclusive: '2028-03-01'
    }));
    expect(fixture.nativeElement.querySelector('.month-agenda')).not.toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Event updated.');
  });

  it('requires reviewing a newer snapshot before retrying an edit after a revision conflict', () => {
    render();
    click('.edit-event');
    setInput('#event-title', 'Stale local draft');
    edit.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    submitEvent();
    expect(fixture.nativeElement.textContent).toContain('This event changed');
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(true);
    submitEvent();
    expect(edit).toHaveBeenCalledTimes(1);
    const newer = currentEvent({ revision: 2, title: 'Another member updated this' });
    list.mockReturnValue(of([newer]));
    click('.editor-cancel');
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(list).toHaveBeenCalledTimes(2);
    click('.edit-event');
    expect(fixture.nativeElement.querySelector('#event-title').value).toBe(newer.title);
    edit.mockReturnValue(of({ ...newer, revision: 3, title: 'Revised after review' }));
    setInput('#event-title', 'Revised after review');
    submitEvent();
    expect(edit).toHaveBeenLastCalledWith(household.id, newer.id, expect.objectContaining({
      expectedRevision: 2, title: 'Revised after review'
    }));
  });

  it('preserves the edit draft on validation and rate limit failures', () => {
    render();
    click('.edit-event');
    setInput('#event-title', 'Keep this edit');
    edit.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 400 })))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 429 })));
    submitEvent();
    expect(fixture.nativeElement.textContent).toContain('event details were rejected');
    expect(fixture.nativeElement.querySelector('#event-title').value).toBe('Keep this edit');
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(false);
    submitEvent();
    expect(fixture.nativeElement.textContent).toContain('Too many requests');
    expect(fixture.nativeElement.querySelector('#event-title').value).toBe('Keep this edit');
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(false);
  });

  it('clears private event and editor content when the edit target is no longer accessible', () => {
    render();
    click('.edit-event');
    setInput('#event-title', 'Private edited title');
    edit.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    submitEvent();
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('Private edited title');
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.textContent).toContain('no longer available');
    expect(create).not.toHaveBeenCalled();
    // A deleted event is not necessarily a revoked household. Refresh
    // rechecks membership before loading any calendar content.
    expect(clearSelection).not.toHaveBeenCalled();
    list.mockReturnValue(of([]));
    click('.calendar-refresh');
    expect(getHouseholds).toHaveBeenCalledTimes(2);
    expect(list).toHaveBeenLastCalledWith(household.id, expect.any(Object));
    expect(fixture.nativeElement.textContent).toContain('No events on this day');
  });

  it('blocks retries when an edit response has the wrong identity or unchanged revision', () => {
    render();
    click('.edit-event');
    edit.mockReturnValue(of(currentEvent({ id: 'wrong-event', revision: 2 })));
    submitEvent();
    expect(fixture.nativeElement.textContent).toContain('save could not be confirmed');
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(true);
    expect(list).toHaveBeenCalledTimes(1);
    submitEvent();
    expect(edit).toHaveBeenCalledTimes(1);
    click('.editor-cancel');
    click('.edit-event');
    edit.mockReturnValue(of(currentEvent({ revision: 1 })));
    submitEvent();
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(true);
    expect(edit).toHaveBeenCalledTimes(2);
  });

  it('cancels an edit without creating or changing any event', () => {
    render();
    click('.edit-event');
    setInput('#event-title', 'Canceled edit');
    click('.editor-cancel');
    expect(edit).not.toHaveBeenCalled();
    expect(create).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Fictional shared event');
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
  });


  it('clears the edit and redirects to login if the session expires during save', () => {
    render();
    click('.edit-event');
    setInput('#event-title', 'Private edit');
    edit.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    submitEvent();
    expect(navigateByUrl).toHaveBeenCalledWith('/login');
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.textContent).not.toContain('Private edit');
  });

  it('clears the calendar and selection when an edit receives a forbidden response', () => {
    render();
    click('.edit-event');
    edit.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    submitEvent();
    expect(fixture.nativeElement.querySelector('app-calendar-event-editor')).toBeNull();
    expect(fixture.nativeElement.querySelector('.month-grid')).toBeNull();
    expect(clearSelection).toHaveBeenCalledWith(userId);
  });

});
