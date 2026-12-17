import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { vi } from 'vitest';

import { Dashboard } from './dashboard';
import { AuthService } from '../../core/services/auth.service';
import { HouseholdService } from '../../core/services/household.service';

describe('Dashboard', () => {
  let fixture: ComponentFixture<Dashboard>;

  const getHouseholds = vi.fn();
  const createHousehold = vi.fn();
  const renameHousehold = vi.fn();
  const logout = vi.fn();
  const navigateByUrl = vi.fn();

  const household = {
    id: 'test-household-id',
    name: 'Test Household',
    role: 'Owner'
  };

  beforeEach(async () => {
    getHouseholds.mockReset();
    createHousehold.mockReset();
    renameHousehold.mockReset();
    logout.mockReset();
    navigateByUrl.mockReset();

    getHouseholds.mockReturnValue(of([]));
    createHousehold.mockReturnValue(of(household));
    logout.mockReturnValue(of(undefined));
    navigateByUrl.mockResolvedValue(true);

    await TestBed.configureTestingModule({
      imports: [Dashboard],
      providers: [
        {
          provide: HouseholdService,
          useValue: {
            getHouseholds,
            createHousehold,
            renameHousehold
          }
        },
        {
          provide: AuthService,
          useValue: { logout }
        },
        {
          provide: Router,
          useValue: { navigateByUrl }
        }
      ]
    }).compileComponents();

    fixture = TestBed.createComponent(Dashboard);
    fixture.detectChanges();
  });

  function submitForm(): Event {
    const event = new Event('submit', {
      bubbles: true,
      cancelable: true
    });

    fixture.nativeElement
      .querySelector('form')
      .dispatchEvent(event);

    fixture.detectChanges();

    return event;
  }

  it('should display an empty household list', () => {
    expect(fixture.nativeElement.textContent)
      .toContain("You don't belong to any households yet.");
  });

  it('should reject an empty household name', () => {
    submitForm();

    expect(createHousehold).not.toHaveBeenCalled();
  });

  it('should create a household without refreshing the page', () => {
    const input: HTMLInputElement =
      fixture.nativeElement.querySelector('#household-name');

    input.value = 'Test Household';
    input.dispatchEvent(new Event('input'));

    fixture.detectChanges();

    const event = submitForm();

    expect(event.defaultPrevented).toBe(true);

    expect(createHousehold)
      .toHaveBeenCalledWith('Test Household');

    expect(fixture.nativeElement.textContent)
      .toContain('Test Household');

    expect(fixture.nativeElement.textContent)
      .toContain('Owner');
  });
  it('should display an error for duplicate household names', () => {
    createHousehold.mockReturnValue(
      throwError(() => new HttpErrorResponse({
        status: 409
      }))
    );

    const input: HTMLInputElement =
      fixture.nativeElement.querySelector('#household-name');

    input.value = 'Test Household';
    input.dispatchEvent(new Event('input'));

    fixture.detectChanges();

    submitForm();

    expect(fixture.nativeElement.textContent)
      .toContain(
        'You already belong to a household with this name.'
      );
  });

  it('should allow an owner to rename a household', () => {
    fixture.destroy();

    getHouseholds.mockReturnValue(of([household]));

    renameHousehold.mockReturnValue(
      of({
        ...household,
        name: 'Renamed Household'
      })
    );

    fixture = TestBed.createComponent(Dashboard);
    fixture.detectChanges();

    const input: HTMLInputElement =
      fixture.nativeElement.querySelector('#rename-household');

    expect(input.value).toBe(household.name);

    input.value = 'Renamed Household';
    input.dispatchEvent(new Event('input'));

    fixture.detectChanges();

    const event = new Event('submit', {
      bubbles: true,
      cancelable: true
    });

    fixture.nativeElement
      .querySelector('.rename-form')
      .dispatchEvent(event);

    fixture.detectChanges();

    expect(event.defaultPrevented).toBe(true);

    expect(renameHousehold).toHaveBeenCalledWith(
      household.id,
      'Renamed Household'
    );

    expect(fixture.nativeElement.textContent)
      .toContain('Renamed Household');
  });


  it('should hide rename controls from regular members', () => {
    fixture.destroy();

    getHouseholds.mockReturnValue(
      of([{
        ...household,
        role: 'Member'
      }])
    );

    fixture = TestBed.createComponent(Dashboard);
    fixture.detectChanges();

    expect(
      fixture.nativeElement.querySelector('.rename-form')
    ).toBeNull();

    expect(renameHousehold).not.toHaveBeenCalled();
  });


  it('should show rename controls to administrators', () => {
    fixture.destroy();

    getHouseholds.mockReturnValue(
      of([{
        ...household,
        role: 'Administrator'
      }])
    );

    fixture = TestBed.createComponent(Dashboard);
    fixture.detectChanges();

    expect(
      fixture.nativeElement.querySelector('.rename-form')
    ).not.toBeNull();
  });
});