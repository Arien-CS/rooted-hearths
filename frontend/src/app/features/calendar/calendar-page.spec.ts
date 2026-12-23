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
    navigateByUrl.mockResolvedValue(true);
    await TestBed.configureTestingModule({
      imports: [CalendarPage],
      providers: [
        { provide: AuthService, useValue: { getSession } },
        { provide: HouseholdService, useValue: { getHouseholds } },
        { provide: HouseholdSelectionService, useValue: { getSelection, saveSelection, clearSelection } },
        { provide: CalendarService, useValue: { list } },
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
});
