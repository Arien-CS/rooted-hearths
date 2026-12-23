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
import { localDateKey, monthRange, nextDate, periodRange, shiftDate, shiftMonth, weekStart } from './calendar-dates';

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
  const deleteEvent = vi.fn();
  const restoreEvent = vi.fn();
  const navigateByUrl = vi.fn();

  function currentEvent(overrides: Partial<CalendarEvent> = {}): CalendarEvent {
    const now = new Date();
    return {
      id: 'event-1', householdId: household.id, title: 'Fictional shared event',
      description: 'Fictional description', location: 'Fictional location', color: 'default', visibility: 'shared', isAllDay: true,
      startsAtUtc: null, endsAtUtc: null, timeZoneId: null,
      startDate: localDateKey(now), endDateExclusive: localDateKey(nextDate(now)),
      createdByUserId: userId, createdAtUtc: now.toISOString(), updatedAtUtc: now.toISOString(),
      revision: 1, deletedAtUtc: null, ...overrides
    };
  }

  function deletedEvent(overrides: Partial<CalendarEvent> = {}): CalendarEvent {
    return currentEvent({
      title: 'Recoverable event', revision: 2, deletedAtUtc: new Date().toISOString(), ...overrides
    });
  }

  beforeEach(async () => {
    vi.resetAllMocks();
    getSession.mockReturnValue(of({ userId }));
    getHouseholds.mockReturnValue(of([other, household]));
    getSelection.mockReturnValue(household.id);
    list.mockReturnValue(of([currentEvent()]));
    create.mockReturnValue(of(currentEvent()));
    edit.mockReturnValue(of(currentEvent({ revision: 2 })));
    deleteEvent.mockReturnValue(of(deletedEvent()));
    restoreEvent.mockReturnValue(of(currentEvent({ revision: 3 })));
    navigateByUrl.mockResolvedValue(true);
    await TestBed.configureTestingModule({
      imports: [CalendarPage],
      providers: [
        { provide: AuthService, useValue: { getSession } },
        { provide: HouseholdService, useValue: { getHouseholds } },
        { provide: HouseholdSelectionService, useValue: { getSelection, saveSelection, clearSelection } },
        { provide: CalendarService, useValue: { list, create, edit, delete: deleteEvent, restore: restoreEvent } },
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


  it('confirms deletion and reloads the active month without showing the deleted event', () => {
    render();
    click('.selected-day-events .delete-event');
    expect(deleteEvent).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('everyone in the household');
    expect(fixture.nativeElement.querySelector('.calendar-refresh').disabled).toBe(true);
    const pending = new Subject<CalendarEvent>();
    deleteEvent.mockReturnValue(pending);
    click('.confirm-deletion-change');
    click('.confirm-deletion-change');
    expect(deleteEvent).toHaveBeenCalledTimes(1);
    expect(deleteEvent).toHaveBeenCalledWith(household.id, 'event-1', 1);
    expect(fixture.nativeElement.querySelector('.cancel-deletion-change').disabled).toBe(true);
    list.mockReturnValue(of([]));
    pending.next(deletedEvent());
    pending.complete();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Event deleted.');
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.querySelector('.event-confirmation')).toBeNull();
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()));
  });

  it('cancels a deletion from the agenda without modifying any event', () => {
    render();
    click('.agenda-view');
    click('.month-agenda .delete-event');
    click('.cancel-deletion-change');
    expect(deleteEvent).not.toHaveBeenCalled();
    expect(restoreEvent).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('.event-confirmation')).toBeNull();
    expect(fixture.nativeElement.querySelector('.month-agenda .delete-event')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.month-next').disabled).toBe(false);
  });

  it('queries deleted events only and restores an item with its post-deletion revision', () => {
    render();
    click('.agenda-view');
    const removed = deletedEvent({ revision: 7 });
    list.mockReturnValue(of([
      removed, currentEvent({ id: 'active', title: 'Unexpected active event' }),
      deletedEvent({ id: 'foreign', householdId: other.id, title: 'Other household private deletion' })
    ]));
    click('.deleted-events-toggle');
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()), true);
    expect(fixture.nativeElement.querySelector('.month-grid')).toBeNull();
    expect(fixture.nativeElement.querySelector('.month-agenda')).toBeNull();
    expect(fixture.nativeElement.querySelector('.create-event')).toBeNull();
    expect(fixture.nativeElement.querySelector('.edit-event')).toBeNull();
    expect(fixture.nativeElement.querySelector('.deleted-event-list').textContent).toContain(removed.title);
    expect(fixture.nativeElement.textContent).not.toContain('Unexpected active event');
    expect(fixture.nativeElement.textContent).not.toContain('Other household private deletion');
    click('.restore-event');
    expect(restoreEvent).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Restore this event');
    const restored = { ...removed, revision: 8, deletedAtUtc: null };
    restoreEvent.mockReturnValue(of(restored));
    list.mockReturnValue(of([]));
    click('.confirm-deletion-change');
    expect(restoreEvent).toHaveBeenCalledWith(household.id, removed.id, 7);
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()), true);
    expect(fixture.nativeElement.textContent).toContain('Event restored.');
    expect(fixture.nativeElement.textContent).toContain('No deleted events scheduled in this month');
    list.mockReturnValue(of([restored]));
    click('.deleted-events-toggle');
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()));
    expect(fixture.nativeElement.querySelector('.month-agenda').textContent).toContain(removed.title);
  });

  it('uses event schedule month navigation in recovery and clears stale rows during fetches', () => {
    render();
    list.mockReturnValue(of([deletedEvent()]));
    click('.deleted-events-toggle');
    const pending = new Subject<CalendarEvent[]>();
    list.mockReturnValue(pending);
    click('.month-previous');
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(shiftMonth(new Date(), -1)), true);
    expect(fixture.nativeElement.textContent).not.toContain('Recoverable event');
    expect(fixture.nativeElement.textContent).toContain('Loading deleted events');
    expect(fixture.nativeElement.querySelector('.deleted-events-toggle').disabled).toBe(true);
    pending.next([]);
    pending.complete();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('No deleted events scheduled in this month');
  });

  it('does not show an empty recovery list when loading it fails', () => {
    render();
    list.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    click('.deleted-events-toggle');
    expect(fixture.nativeElement.textContent).toContain('Unable to load deleted events');
    expect(fixture.nativeElement.textContent).not.toContain('No deleted events scheduled');
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    list.mockReturnValue(of([deletedEvent()]));
    click('.calendar-refresh');
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()), true);
    expect(fixture.nativeElement.textContent).toContain('Recoverable event');
  });

  it('requires a fresh calendar snapshot and confirmation after a deletion revision conflict', () => {
    render();
    click('.delete-event');
    deleteEvent.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    click('.confirm-deletion-change');
    expect(fixture.nativeElement.textContent).toContain('This event changed');
    expect(fixture.nativeElement.querySelector('.delete-event')).toBeNull();
    expect(fixture.nativeElement.querySelector('.confirm-deletion-change')).toBeNull();
    expect(deleteEvent).toHaveBeenCalledTimes(1);
    const updated = currentEvent({ revision: 4, title: 'Another member changed the event' });
    list.mockReturnValue(of([updated]));
    click('.calendar-refresh');
    expect(fixture.nativeElement.textContent).toContain(updated.title);
    click('.delete-event');
    expect(deleteEvent).toHaveBeenCalledTimes(1);
    deleteEvent.mockReturnValue(of(deletedEvent({ revision: 5 })));
    list.mockReturnValue(of([]));
    click('.confirm-deletion-change');
    expect(deleteEvent).toHaveBeenLastCalledWith(household.id, updated.id, 4);
  });

  it('clears the recovery list on unknown restore outcome and never retries automatically', () => {
    render();
    list.mockReturnValue(of([deletedEvent()]));
    click('.deleted-events-toggle');
    click('.restore-event');
    restoreEvent.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    click('.confirm-deletion-change');
    expect(restoreEvent).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.textContent).toContain('change could not be confirmed');
    expect(fixture.nativeElement.textContent).not.toContain('Recoverable event');
    expect(fixture.nativeElement.querySelector('.restore-event')).toBeNull();
    list.mockReturnValue(of([]));
    click('.calendar-refresh');
    expect(restoreEvent).toHaveBeenCalledTimes(1);
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()), true);
  });

  it('rejects a successful HTTP response with a mismatched identity or deletion state', () => {
    render();
    click('.delete-event');
    deleteEvent.mockReturnValue(of(deletedEvent({ householdId: other.id })));
    click('.confirm-deletion-change');
    expect(fixture.nativeElement.textContent).toContain('change could not be confirmed');
    expect(fixture.nativeElement.textContent).not.toContain('Event deleted.');
    expect(list).toHaveBeenCalledTimes(1);
    click('.calendar-refresh');
    click('.delete-event');
    deleteEvent.mockReturnValue(of(currentEvent({ revision: 2 })));
    click('.confirm-deletion-change');
    expect(fixture.nativeElement.textContent).toContain('change could not be confirmed');
    expect(fixture.nativeElement.textContent).not.toContain('Event deleted.');
  });

  it('keeps the confirmation available after a known rate limit without automatic retries', () => {
    render();
    click('.delete-event');
    deleteEvent.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 429 })));
    click('.confirm-deletion-change');
    expect(fixture.nativeElement.textContent).toContain('Too many requests');
    expect(fixture.nativeElement.querySelector('.confirm-deletion-change').disabled).toBe(false);
    expect(deleteEvent).toHaveBeenCalledTimes(1);
    click('.cancel-deletion-change');
    expect(fixture.nativeElement.querySelector('.event-confirmation')).toBeNull();
  });

  it('clears private recovery content when the restore target is missing', () => {
    render();
    list.mockReturnValue(of([deletedEvent()]));
    click('.deleted-events-toggle');
    click('.restore-event');
    restoreEvent.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    click('.confirm-deletion-change');
    expect(fixture.nativeElement.textContent).not.toContain('Recoverable event');
    expect(fixture.nativeElement.querySelector('.deleted-event-list')).toBeNull();
    expect(fixture.nativeElement.querySelector('.event-confirmation')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('no longer available');
    expect(clearSelection).not.toHaveBeenCalled();
    list.mockReturnValue(of([]));
    click('.calendar-refresh');
    expect(getHouseholds).toHaveBeenCalledTimes(2);
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()), true);
  });

  it('clears the private recovery list when its fetch is forbidden', () => {
    render();
    list.mockReturnValue(of([deletedEvent()]));
    click('.deleted-events-toggle');
    list.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    click('.calendar-refresh');
    expect(fixture.nativeElement.textContent).not.toContain('Recoverable event');
    expect(fixture.nativeElement.querySelector('.deleted-event-list')).toBeNull();
    expect(clearSelection).toHaveBeenCalledWith(userId);
  });

  it('redirects to login and clears private calendar data on session loss during deletion', () => {
    render();
    click('.delete-event');
    deleteEvent.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    click('.confirm-deletion-change');
    expect(navigateByUrl).toHaveBeenCalledWith('/login');
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.querySelector('.event-confirmation')).toBeNull();
  });


  it('switches to a bounded one-day range and separates all-day and timed events', () => {
    const today = localDateKey(new Date());
    const timed = currentEvent({ id: 'timed', title: 'Timed appointment', isAllDay: false,
      startDate: null, endDateExclusive: null,
      startsAtUtc: new Date(today + 'T09:00').toISOString(),
      endsAtUtc: new Date(today + 'T10:00').toISOString(), timeZoneId: 'UTC' });
    render();
    list.mockReturnValue(of([currentEvent(), timed]));
    click('.day-view');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(), 'day'));
    expect(fixture.nativeElement.querySelector('.day-schedule .schedule-all-day').textContent)
      .toContain('Fictional shared event');
    expect(fixture.nativeElement.querySelector('.day-schedule .schedule-timed').textContent)
      .toContain('Timed appointment');
    expect(fixture.nativeElement.querySelector('.month-grid')).toBeNull();
    expect(fixture.nativeElement.querySelector('.month-next').getAttribute('aria-label')).toBe('Next day');
    click('.month-next');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(shiftDate(new Date(), 1), 'day'));
    expect(fixture.nativeElement.textContent).toContain('No events on this day');
    click('.calendar-today');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(), 'day'));
  });

  it('loads a seven-day week around the selected date and moves one week at a time', () => {
    render();
    click('.week-view');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(), 'week'));
    expect(fixture.nativeElement.querySelectorAll('.week-schedule .schedule-day')).toHaveLength(7);
    expect(fixture.nativeElement.querySelector('.month-next').getAttribute('aria-label')).toBe('Next week');
    expect(fixture.nativeElement.querySelector('.week-schedule').textContent).toContain('Fictional shared event');
    click('.month-next');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(shiftDate(new Date(), 7), 'week'));
    click('.month-previous');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(), 'week'));
  });

  it('uses the selected month day as the anchor for the day and week views', () => {
    render();
    click('.calendar-day');
    const selected = monthRange(new Date()).startDate;
    click('.day-view');
    expect(list).toHaveBeenLastCalledWith(household.id, expect.objectContaining({ startDate: selected }));
    click('.week-view');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(selected + 'T12:00'), 'week'));
    click('.month-view');
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()));
    expect(fixture.nativeElement.querySelector('.calendar-day.selected .day-number').textContent.trim()).toBe('1');
    const calls = list.mock.calls.length;
    click('.agenda-view');
    expect(list).toHaveBeenCalledTimes(calls);
  });

  it('creates an event for a particular week day and keeps the weekly view after save', () => {
    render();
    click('.week-view');
    const firstDay = localDateKey(weekStart(new Date()));
    click('.week-schedule .add-day-event');
    expect(fixture.nativeElement.querySelector('#event-start-date').value).toBe(firstDay);
    click('#event-all-day');
    setInput('#event-title', 'Weekly addition');
    const saved = currentEvent({
      title: 'Weekly addition', startDate: firstDay,
      endDateExclusive: localDateKey(nextDate(weekStart(new Date())))
    });
    create.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(create).toHaveBeenCalledWith(household.id, expect.objectContaining({ startDate: firstDay }));
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(), 'week'));
    expect(fixture.nativeElement.querySelector('.week-schedule').textContent).toContain(saved.title);
  });

  it('displays a multi-day event on each overlapping day but opens only one deletion confirmation', () => {
    render();
    const start = weekStart(new Date());
    const item = currentEvent({ startDate: localDateKey(start), endDateExclusive: localDateKey(shiftDate(start, 3)) });
    list.mockReturnValue(of([item]));
    click('.week-view');
    expect(fixture.nativeElement.querySelectorAll('.week-schedule .delete-event')).toHaveLength(3);
    const secondDay = localDateKey(shiftDate(start, 1));
    click('.schedule-day[data-day="' + secondDay + '"] .delete-event');
    expect(fixture.nativeElement.querySelectorAll('.event-confirmation')).toHaveLength(1);
    expect(fixture.nativeElement.querySelector('.schedule-day[data-day="' + secondDay + '"] .event-confirmation')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.week-schedule .delete-event').disabled).toBe(true);
    const removed = { ...item, deletedAtUtc: new Date().toISOString(), revision: item.revision + 1 };
    deleteEvent.mockReturnValue(of(removed));
    list.mockReturnValue(of([]));
    click('.confirm-deletion-change');
    expect(deleteEvent).toHaveBeenCalledTimes(1);
    expect(deleteEvent).toHaveBeenCalledWith(household.id, item.id, item.revision);
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(), 'week'));
    expect(fixture.nativeElement.querySelectorAll('.week-schedule .delete-event')).toHaveLength(0);
  });

  it('uses the scheduled month in recovery and restores the previously selected calendar view', () => {
    render();
    click('.day-view');
    list.mockReturnValue(of([deletedEvent()]));
    click('.deleted-events-toggle');
    expect(list).toHaveBeenLastCalledWith(household.id, monthRange(new Date()), true);
    expect(fixture.nativeElement.querySelector('.day-schedule')).toBeNull();
    list.mockReturnValue(of([currentEvent()]));
    click('.deleted-events-toggle');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(), 'day'));
    expect(fixture.nativeElement.querySelector('.day-schedule')).not.toBeNull();
  });

  it('offers smaller ranges after a saturated month and fetches the week on selection', () => {
    list.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 422 })));
    render();
    expect(fixture.nativeElement.textContent).toContain('Try a smaller day or week view');
    expect(fixture.nativeElement.querySelector('.month-grid')).toBeNull();
    click('.week-view');
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(), 'week'));
    expect(fixture.nativeElement.textContent).toContain('Fictional shared event');
  });

  it('clears the previous month while loading a week and refuses concurrent navigation', () => {
    render();
    const pending = new Subject<CalendarEvent[]>();
    list.mockReturnValue(pending);
    click('.week-view');
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.querySelector('.day-view').disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('.month-next').disabled).toBe(true);
    click('.day-view');
    expect(list).toHaveBeenCalledTimes(2);
    pending.next([currentEvent({ householdId: other.id, title: 'Other household private event' }),
      currentEvent({ deletedAtUtc: new Date().toISOString(), title: 'Deleted private event' })]);
    pending.complete();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('Other household private event');
    expect(fixture.nativeElement.textContent).not.toContain('Deleted private event');
  });

  it('clears the selected household and private content if a new day-view fetch is denied', () => {
    render();
    list.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    click('.day-view');
    expect(fixture.nativeElement.textContent).not.toContain('Fictional shared event');
    expect(fixture.nativeElement.querySelector('.day-schedule')).toBeNull();
    expect(clearSelection).toHaveBeenCalledWith(userId);
  });

  it('preserves the day view when an edited event moves to a different date', () => {
    render();
    click('.day-view');
    click('.day-schedule .edit-event');
    const targetDay = '2028-02-29';
    setInput('#event-start-date', targetDay);
    setInput('#event-end-date', targetDay);
    const saved = currentEvent({ startDate: targetDay, endDateExclusive: '2028-03-01', revision: 2 });
    edit.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(list).toHaveBeenLastCalledWith(household.id, periodRange(new Date(targetDay + 'T12:00'), 'day'));
    expect(fixture.nativeElement.querySelector('.day-schedule .schedule-day').getAttribute('data-day')).toBe(targetDay);
    expect(fixture.nativeElement.textContent).toContain('Event updated.');
  });


  function selectColor(value: string): void {
    const field = fixture.nativeElement.querySelector('#event-color') as HTMLSelectElement;
    field.value = value;
    field.dispatchEvent(new Event('change', { bubbles: true }));
    fixture.detectChanges();
  }

  it('creates an event with a selected palette color and renders its color name and accent', () => {
    render();
    click('.create-event');
    expect(fixture.nativeElement.querySelector('#event-color').value).toBe('default');
    selectColor('rose');
    expect(fixture.nativeElement.querySelector('#event-color').getAttribute('data-calendar-color')).toBe('rose');
    click('#event-all-day');
    setInput('#event-title', 'Rose event');
    const saved = currentEvent({ color: 'rose', title: 'Rose event' });
    create.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(create).toHaveBeenCalledWith(household.id, expect.objectContaining({ color: 'rose' }));
    const card = fixture.nativeElement.querySelector('.selected-day-events .calendar-event');
    expect(card.getAttribute('data-calendar-color')).toBe('rose');
    expect(card.querySelector('.event-color-label').textContent).toContain('Dusty rose');
    expect(fixture.nativeElement.querySelector('.event-preview').getAttribute('data-calendar-color')).toBe('rose');
  });

  it('prefills the stored color and uses the existing revision for a color change', () => {
    const original = currentEvent({ color: 'sage', revision: 3 });
    list.mockReturnValue(of([original]));
    render();
    click('.edit-event');
    expect(fixture.nativeElement.querySelector('#event-color').value).toBe('sage');
    selectColor('teal');
    const saved = { ...original, color: 'teal' as const, revision: 4 };
    edit.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(edit).toHaveBeenCalledWith(household.id, original.id, expect.objectContaining({
      color: 'teal', expectedRevision: 3, startDate: original.startDate,
      endDateExclusive: original.endDateExclusive
    }));
    expect(fixture.nativeElement.querySelector('.selected-day-events .event-color-label').textContent)
      .toContain('Teal');
  });

  it('displays the same named event color in month, agenda, day, week and recovery views', () => {
    list.mockReturnValue(of([currentEvent({ color: 'violet' })]));
    render();
    for (const selector of ['.selected-day-events', '.month-agenda', '.day-schedule', '.week-schedule']) {
      if (selector === '.month-agenda') click('.agenda-view');
      if (selector === '.day-schedule') click('.day-view');
      if (selector === '.week-schedule') click('.week-view');
      const card = fixture.nativeElement.querySelector(selector + ' .calendar-event');
      expect(card.getAttribute('data-calendar-color')).toBe('violet');
      expect(card.querySelector('.event-color-label').textContent).toContain('Violet');
    }
    list.mockReturnValue(of([deletedEvent({ color: 'violet' })]));
    click('.deleted-events-toggle');
    const recovered = fixture.nativeElement.querySelector('.deleted-event-list .calendar-event');
    expect(recovered.getAttribute('data-calendar-color')).toBe('violet');
    expect(recovered.querySelector('.event-color-label').textContent).toContain('Violet');
  });

  it('does not submit a color outside the palette', () => {
    render();
    click('.create-event');
    setInput('#event-title', 'Invalid color');
    selectColor('#ff0000');
    submitEvent();
    expect(create).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Select a valid event color');
  });


  it('requires review when the save response does not confirm the requested color', () => {
    render();
    click('.edit-event');
    selectColor('rose');
    edit.mockReturnValue(of(currentEvent({ revision: 2, color: 'default' })));
    submitEvent();
    expect(fixture.nativeElement.textContent).toContain('save could not be confirmed');
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(true);
    expect(list).toHaveBeenCalledTimes(1);
  });


  function selectVisibility(value: string): void {
    const field = fixture.nativeElement.querySelector('#event-visibility') as HTMLSelectElement;
    field.value = value;
    field.dispatchEvent(new Event('change', { bubbles: true }));
    fixture.detectChanges();
  }

  it('creates a private event explicitly, sends the visibility, and labels it in all views', () => {
    render();
    click('.create-event');
    expect(fixture.nativeElement.querySelector('#event-visibility').value).toBe('shared');
    selectVisibility('private');
    expect(fixture.nativeElement.querySelector('#visibility-help').textContent).toContain('Only you');
    click('#event-all-day');
    setInput('#event-title', 'Fictional personal event');
    const saved = currentEvent({ visibility: 'private', title: 'Fictional personal event' });
    create.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(create).toHaveBeenCalledWith(household.id, expect.objectContaining({ visibility: 'private' }));
    expect(fixture.nativeElement.querySelector('.event-preview').textContent).toContain('Private:');
    for (const selector of ['.selected-day-events', '.month-agenda', '.day-schedule', '.week-schedule']) {
      if (selector === '.month-agenda') click('.agenda-view');
      if (selector === '.day-schedule') click('.day-view');
      if (selector === '.week-schedule') click('.week-view');
      expect(fixture.nativeElement.querySelector(selector + ' .event-visibility-label').textContent).toBe('Private');
    }
    list.mockReturnValue(of([deletedEvent({ visibility: 'private' })]));
    click('.deleted-events-toggle');
    expect(fixture.nativeElement.querySelector('.deleted-event-list .event-visibility-label').textContent).toBe('Private');
    click('.restore-event');
    expect(fixture.nativeElement.querySelector('.event-confirmation').textContent)
      .toContain('remain visible only to you');
  });

  it('keeps another member’s private events and unknown visibility out of all rendered data', () => {
    const personal = currentEvent({ id: 'mine', title: 'My private event', visibility: 'private' });
    const otherPrivate = currentEvent({
      id: 'someone-else', title: 'Unexpected private title', visibility: 'private', createdByUserId: 'another-user'
    });
    const malformed = currentEvent({ id: 'invalid', title: 'Unexpected invalid title', visibility: undefined! });
    list.mockReturnValue(of([currentEvent(), personal, otherPrivate, malformed]));
    render();
    expect(fixture.nativeElement.textContent).toContain('My private event');
    expect(fixture.nativeElement.textContent).not.toContain('Unexpected private title');
    expect(fixture.nativeElement.textContent).not.toContain('Unexpected invalid title');
    click('.agenda-view');
    expect(fixture.nativeElement.querySelectorAll('.month-agenda .calendar-event')).toHaveLength(2);
    list.mockReturnValue(of([
      deletedEvent({ id: personal.id, title: personal.title, visibility: 'private' }),
      deletedEvent({ id: otherPrivate.id, title: otherPrivate.title, visibility: 'private', createdByUserId: 'another-user' })
    ]));
    click('.deleted-events-toggle');
    expect(fixture.nativeElement.querySelectorAll('.deleted-event-list .calendar-event')).toHaveLength(1);
    expect(fixture.nativeElement.textContent).not.toContain('Unexpected private title');
  });

  it('prefills private visibility and lets the creator explicitly share an existing event', () => {
    const original = currentEvent({ visibility: 'private', revision: 3 });
    list.mockReturnValue(of([original]));
    render();
    click('.edit-event');
    expect(fixture.nativeElement.querySelector('#event-visibility').value).toBe('private');
    expect(fixture.nativeElement.querySelector('#event-visibility').disabled).toBe(false);
    selectVisibility('shared');
    const saved = currentEvent({ visibility: 'shared', revision: 4 });
    edit.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(edit).toHaveBeenCalledWith(household.id, original.id,
      expect.objectContaining({ visibility: 'shared', expectedRevision: 3 }));
    expect(fixture.nativeElement.querySelector('.event-visibility-label').textContent).toBe('Shared');
  });

  it('locks visibility for another creator’s shared event without blocking ordinary edits', () => {
    const original = currentEvent({ createdByUserId: 'another-member' });
    list.mockReturnValue(of([original]));
    render();
    click('.edit-event');
    expect(fixture.nativeElement.querySelector('#event-visibility').disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('#visibility-help').textContent).toContain('Only the creator');
    setInput('#event-title', 'Shared update');
    const saved = { ...original, title: 'Shared update', revision: 2 };
    edit.mockReturnValue(of(saved));
    list.mockReturnValue(of([saved]));
    submitEvent();
    expect(edit).toHaveBeenCalledWith(household.id, original.id,
      expect.objectContaining({ title: 'Shared update', visibility: 'shared', expectedRevision: 1 }));
    expect(fixture.nativeElement.textContent).toContain('Event updated.');
  });

  it('requires review if a save response does not confirm privacy', () => {
    render();
    click('.edit-event');
    selectVisibility('private');
    edit.mockReturnValue(of(currentEvent({ visibility: 'shared', revision: 2 })));
    submitEvent();
    expect(fixture.nativeElement.textContent).toContain('save could not be confirmed');
    expect(fixture.nativeElement.querySelector('.event-save').disabled).toBe(true);
    expect(list).toHaveBeenCalledTimes(1);
  });

});
