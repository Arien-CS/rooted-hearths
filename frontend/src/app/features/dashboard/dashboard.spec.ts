import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { vi } from 'vitest';

import { Dashboard } from './dashboard';
import { AuthService } from '../../core/services/auth.service';
import { HouseholdService, HouseholdSummary } from '../../core/services/household.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';

describe('Dashboard', () => {
  let fixture: ComponentFixture<Dashboard>;

  const userId = 'dashboard-user-id';
  const firstHousehold: HouseholdSummary = {
    id: 'first-household-id',
    name: 'First Household',
    role: 'Owner'
  };
  const secondHousehold: HouseholdSummary = {
    id: 'second-household-id',
    name: 'Second Household',
    role: 'Member'
  };

  const getSession = vi.fn();
  const getHouseholds = vi.fn();
  const logout = vi.fn();
  const getSelection = vi.fn();
  const saveSelection = vi.fn();
  const clearSelection = vi.fn();
  const navigateByUrl = vi.fn();

  beforeEach(async () => {
    getSession.mockReset();
    getHouseholds.mockReset();
    logout.mockReset();
    getSelection.mockReset();
    saveSelection.mockReset();
    clearSelection.mockReset();
    navigateByUrl.mockReset();

    getSession.mockReturnValue(of({ userId }));
    getHouseholds.mockReturnValue(of([firstHousehold, secondHousehold]));
    logout.mockReturnValue(of(undefined));
    getSelection.mockReturnValue(null);
    navigateByUrl.mockResolvedValue(true);

    await TestBed.configureTestingModule({
      imports: [Dashboard],
      providers: [
        { provide: AuthService, useValue: { getSession, logout } },
        { provide: HouseholdService, useValue: { getHouseholds } },
        {
          provide: HouseholdSelectionService,
          useValue: { getSelection, saveSelection, clearSelection }
        },
        { provide: Router, useValue: { navigateByUrl } }
      ]
    }).compileComponents();
  });

  function render(): void {
    fixture = TestBed.createComponent(Dashboard);
    fixture.detectChanges();
  }

  function click(selector: string): void {
    fixture.nativeElement.querySelector(selector).click();
    fixture.detectChanges();
  }

  it('should navigate to the household management page', () => {
    render();
    click('.manage-households');

    expect(navigateByUrl).toHaveBeenCalledWith('/households');
  });

  it('should show the remembered accessible household and its role', () => {
    getSelection.mockReturnValue(secondHousehold.id);
    render();

    expect(getSelection).toHaveBeenCalledWith(userId);
    expect(fixture.nativeElement.querySelector('.selected-household').textContent)
      .toContain(secondHousehold.name);
    expect(fixture.nativeElement.querySelector('.selected-household').textContent)
      .toContain(secondHousehold.role);
    expect(fixture.nativeElement.querySelectorAll('.household-option')).toHaveLength(0);
  });

  it('should select and save the first household when no selection was remembered', () => {
    render();

    expect(saveSelection).toHaveBeenCalledWith(userId, firstHousehold.id);
    expect(fixture.nativeElement.querySelector('.selected-household').textContent)
      .toContain(firstHousehold.name);
  });

  it('should replace an inaccessible saved household with an accessible one', () => {
    getSelection.mockReturnValue('revoked-household-id');
    render();

    expect(saveSelection).toHaveBeenCalledWith(userId, firstHousehold.id);
    expect(fixture.nativeElement.querySelector('.selected-household').textContent)
      .toContain(firstHousehold.name);
  });

  it('should show only the active household and direct switching to management', () => {
    render();
    saveSelection.mockClear();

    expect(fixture.nativeElement.querySelectorAll('.household-option')).toHaveLength(0);
    expect(fixture.nativeElement.textContent).not.toContain(secondHousehold.name);
    expect(fixture.nativeElement.textContent).not.toContain('Switch household');
    expect(fixture.nativeElement.querySelector('.sign-out')).toBeTruthy();

    click('.manage-households');

    expect(navigateByUrl).toHaveBeenCalledWith('/households');
    expect(saveSelection).not.toHaveBeenCalled();
  });

  it('should clear a remembered selection when the user has no accessible households', () => {
    getSelection.mockReturnValue(firstHousehold.id);
    getHouseholds.mockReturnValue(of([]));
    render();

    expect(clearSelection).toHaveBeenCalledWith(userId);
    expect(fixture.nativeElement.querySelector('.selected-household')).toBeNull();
    expect(fixture.nativeElement.textContent)
      .toContain("You don't belong to any households yet.");
    expect(fixture.nativeElement.querySelector('.manage-households')).toBeTruthy();
  });

  it('should wait for an authenticated session before loading households', () => {
    const session = new Subject<{ userId: string }>();
    getSession.mockReturnValue(session);
    render();

    expect(getHouseholds).not.toHaveBeenCalled();
    expect(getSelection).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Loading households...');

    session.next({ userId });
    session.complete();
    fixture.detectChanges();

    expect(getHouseholds).toHaveBeenCalled();
    expect(getSelection).toHaveBeenCalledWith(userId);
  });

  it('should redirect to login without loading households on an unauthorized session', () => {
    getSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    render();

    expect(getHouseholds).not.toHaveBeenCalled();
    expect(getSelection).not.toHaveBeenCalled();
    expect(navigateByUrl).toHaveBeenCalledWith('/login');
    expect(fixture.nativeElement.querySelector('.selected-household')).toBeNull();
  });

  it('should redirect to login if household access is unauthorized', () => {
    getHouseholds.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    render();

    expect(getSelection).not.toHaveBeenCalled();
    expect(navigateByUrl).toHaveBeenCalledWith('/login');
    expect(fixture.nativeElement.querySelector('.selected-household')).toBeNull();
  });

  it('should distinguish a failed list request from no households and allow retry', () => {
    getHouseholds.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 500 }))
    );
    render();

    expect(fixture.nativeElement.textContent).toContain('Unable to complete the request.');
    expect(fixture.nativeElement.textContent)
      .not.toContain("You don't belong to any households yet.");
    expect(clearSelection).not.toHaveBeenCalled();

    click('.retry-load');

    expect(getHouseholds).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.querySelector('.selected-household').textContent)
      .toContain(firstHousehold.name);
  });

  it('should clear the account preference after successful sign out and navigate to login', () => {
    render();
    click('.sign-out');

    expect(logout).toHaveBeenCalled();
    expect(clearSelection).toHaveBeenCalledWith(userId);
    expect(navigateByUrl).toHaveBeenCalledWith('/login');
    expect(fixture.nativeElement.querySelector('.selected-household')).toBeNull();
  });

  it('should preserve the current household when sign out fails', () => {
    logout.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    render();
    click('.sign-out');

    expect(clearSelection).not.toHaveBeenCalled();
    expect(navigateByUrl).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('.selected-household').textContent)
      .toContain(firstHousehold.name);
    expect(fixture.nativeElement.textContent).toContain('Unable to complete the request.');
  });
  it('opens the calendar for the active household', () => {
    render();
    click('.calendar-shortcut');
    expect(navigateByUrl).toHaveBeenCalledWith('/calendar');
  });

  it('hides the calendar shortcut without an accessible household', () => {
    getHouseholds.mockReturnValue(of([]));
    render();
    expect(fixture.nativeElement.querySelector('.calendar-shortcut')).toBeNull();
  });

});
