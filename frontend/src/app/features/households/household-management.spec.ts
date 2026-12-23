import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { vi } from 'vitest';

import { HouseholdManagement } from './household-management';
import { AuthService } from '../../core/services/auth.service';
import { HouseholdService } from '../../core/services/household.service';
import { HouseholdInvitationService } from '../../core/services/household-invitation.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';

describe('HouseholdManagement', () => {
  let fixture: ComponentFixture<HouseholdManagement>;

  const getHouseholds = vi.fn();
  const listInvitations = vi.fn();
  const getMembers = vi.fn();
  const changeMemberRole = vi.fn();
  const removeMember = vi.fn();
  const leaveHousehold = vi.fn();
  const createHousehold = vi.fn();
  const renameHousehold = vi.fn();
  const getDeletedHouseholds = vi.fn();
  const deleteHousehold = vi.fn();
  const restoreHousehold = vi.fn();
  const getSession = vi.fn();
  const logout = vi.fn();
  const navigateByUrl = vi.fn();
  const getSelection = vi.fn();
  const saveSelection = vi.fn();
  const clearSelection = vi.fn();

  const userId = 'test-user-id';

  const household = {
    id: 'test-household-id',
    name: 'Test Household',
    role: 'Owner'
  };

  const secondHousehold = {
    id: 'second-household-id',
    name: 'Second Household',
    role: 'Member'
  };

  beforeEach(async () => {
    getHouseholds.mockReset();
    listInvitations.mockReset().mockReturnValue(of([]));
    getMembers.mockReset().mockReturnValue(of([]));
    changeMemberRole.mockReset().mockReturnValue(of(undefined));
    removeMember.mockReset().mockReturnValue(of(undefined));
    leaveHousehold.mockReset().mockReturnValue(of(undefined));
    createHousehold.mockReset();
    renameHousehold.mockReset();
    getDeletedHouseholds.mockReset();
    deleteHousehold.mockReset();
    restoreHousehold.mockReset();
    getSession.mockReset();
    logout.mockReset();
    navigateByUrl.mockReset();
    getSelection.mockReset();
    saveSelection.mockReset();
    clearSelection.mockReset();

    getHouseholds.mockReturnValue(of([]));
    createHousehold.mockReturnValue(of(household));
    getDeletedHouseholds.mockReturnValue(of([]));
    deleteHousehold.mockReturnValue(of(undefined));
    restoreHousehold.mockReturnValue(of(household));
    getSession.mockReturnValue(of({ userId }));
    logout.mockReturnValue(of(undefined));
    navigateByUrl.mockResolvedValue(true);
    getSelection.mockReturnValue(null);

    await TestBed.configureTestingModule({
      imports: [HouseholdManagement],
      providers: [
        {
          provide: HouseholdService,
          useValue: {
            getHouseholds,
            getMembers,
            changeMemberRole,
            removeMember,
            leaveHousehold,
            createHousehold,
            renameHousehold,
            getDeletedHouseholds,
            deleteHousehold,
            restoreHousehold
          }
        },
        {
          provide: HouseholdInvitationService,
          useValue: { list: listInvitations }
        },
        {
          provide: AuthService,
          useValue: { getSession, logout }
        },
        {
          provide: HouseholdSelectionService,
          useValue: { getSelection, saveSelection, clearSelection }
        },
        {
          provide: Router,
          useValue: { navigateByUrl }
        }
      ]
    }).compileComponents();

    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
  });

  function submitForm(): Event {
    const event = new Event('submit', {
      bubbles: true,
      cancelable: true
    });

    fixture.nativeElement
      .querySelector('.create-form')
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

    expect(saveSelection).toHaveBeenCalledWith(userId, household.id);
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

    fixture = TestBed.createComponent(HouseholdManagement);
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

    fixture = TestBed.createComponent(HouseholdManagement);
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

    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();

    expect(
      fixture.nativeElement.querySelector('.rename-form')
    ).not.toBeNull();
  });

  const deleted = {
    id: household.id,
    name: household.name,
    deletedAtUtc: '2026-01-01T00:00:00Z',
    restoreUntilUtc: '2026-01-31T00:00:00Z'
  };

  function click(selector: string): void {
    fixture.nativeElement.querySelector(selector).click();
    fixture.detectChanges();
  }

  it('should require exact confirmation before deleting and then show recently deleted', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household]));
    getDeletedHouseholds.mockReturnValue(of([deleted]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();

    click('.delete-start');
    const input: HTMLInputElement =
      fixture.nativeElement.querySelector('#delete-confirmation');
    const submit = () => {
      fixture.nativeElement.querySelector('.delete-form').dispatchEvent(
        new Event('submit', { bubbles: true, cancelable: true })
      );
      fixture.detectChanges();
    };

    input.value = 'Wrong name';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    submit();
    expect(deleteHousehold).not.toHaveBeenCalled();

    input.value = household.name;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    clearSelection.mockClear();
    submit();
    expect(deleteHousehold).toHaveBeenCalledWith(household.id, household.name);
    expect(fixture.nativeElement.querySelector('.household-option')).toBeNull();
    expect(fixture.nativeElement.querySelector('.deleted-household')).toBeTruthy();
    expect(clearSelection).toHaveBeenCalledWith(userId);
  });

  it('should hide deletion controls for administrators', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([{ ...household, role: 'Administrator' }]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.delete-start')).toBeNull();
  });

  it('should restore a household into the active list', () => {
    getDeletedHouseholds.mockReturnValue(of([deleted]));
    click('.deleted-toggle');
    click('.restore-button');
    expect(restoreHousehold).toHaveBeenCalledWith(household.id);
    expect(fixture.nativeElement.querySelector('.deleted-household')).toBeNull();
    expect(fixture.nativeElement.querySelector('.household-option').textContent)
      .toContain(household.name);
    expect(saveSelection).toHaveBeenCalledWith(userId, household.id);
  });

  it('should retain deleted households when restoration conflicts', () => {
    getDeletedHouseholds.mockReturnValue(of([deleted]));
    restoreHousehold.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 409 }))
    );
    click('.deleted-toggle');
    click('.restore-button');
    expect(fixture.nativeElement.querySelector('.deleted-household')).toBeTruthy();
    expect(fixture.nativeElement.textContent)
      .toContain('Rename the active household with this name before restoring.');
  });

  it('should distinguish a failed deleted list request from an empty list and allow retry', () => {
    getDeletedHouseholds.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 500 }))
    ).mockReturnValue(of([deleted]));

    click('.deleted-toggle');
    expect(fixture.nativeElement.textContent)
      .toContain('Unable to load recently deleted households.');
    expect(fixture.nativeElement.textContent)
      .not.toContain('No recoverable households.');

    click('.deleted-retry');
    expect(getDeletedHouseholds).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.querySelector('.deleted-household')).toBeTruthy();
    expect(fixture.nativeElement.querySelector('.deleted-retry')).toBeNull();
  });

  it('should select the remembered household when it is still accessible', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household, secondHousehold]));
    getSelection.mockReturnValue(secondHousehold.id);

    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();

    expect(getSession).toHaveBeenCalled();
    expect(getSelection).toHaveBeenCalledWith(userId);
    expect(fixture.nativeElement.querySelector('.selected-household h3').textContent)
      .toContain(secondHousehold.name);
    expect(fixture.nativeElement.querySelector('.household-option.selected').textContent)
      .toContain(secondHousehold.name);
  });

  it('should choose an accessible household instead of a stale saved selection', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household, secondHousehold]));
    getSelection.mockReturnValue('no-longer-accessible-id');

    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.selected-household h3').textContent)
      .toContain(household.name);
    expect(saveSelection).toHaveBeenCalledWith(userId, household.id);
  });

  it('should save the household selected by the authenticated user', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household, secondHousehold]));

    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    saveSelection.mockClear();

    const options: NodeListOf<HTMLButtonElement> =
      fixture.nativeElement.querySelectorAll('.household-option');
    expect(fixture.nativeElement.textContent).toContain('Switch household');
    expect(options).toHaveLength(2);
    options[1].click();
    fixture.detectChanges();

    expect(saveSelection).toHaveBeenCalledWith(userId, secondHousehold.id);
    expect(fixture.nativeElement.querySelector('.selected-household h3').textContent)
      .toContain(secondHousehold.name);
    expect(options[1].getAttribute('aria-pressed')).toBe('true');

    click('.dashboard-back');
    expect(navigateByUrl).toHaveBeenCalledWith('/dashboard');
  });

  it('should clear a stale selection when there are no accessible households', () => {
    fixture.destroy();
    getSelection.mockReturnValue(household.id);
    clearSelection.mockClear();

    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.selected-household')).toBeNull();
    expect(clearSelection).toHaveBeenCalledWith(userId);
  });

  it('should remember another accessible household after deleting the selected household', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household, secondHousehold]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    saveSelection.mockClear();

    click('.delete-start');
    const input: HTMLInputElement =
      fixture.nativeElement.querySelector('#delete-confirmation');
    input.value = household.name;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    fixture.nativeElement.querySelector('.delete-form').dispatchEvent(
      new Event('submit', { bubbles: true, cancelable: true })
    );
    fixture.detectChanges();

    expect(deleteHousehold).toHaveBeenCalledWith(household.id, household.name);
    expect(saveSelection).toHaveBeenCalledWith(userId, secondHousehold.id);
    expect(fixture.nativeElement.querySelector('.selected-household h3').textContent)
      .toContain(secondHousehold.name);
  });

  it('should clear this account selection after successful logout', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    clearSelection.mockClear();

    click('.dashboard-header button');

    expect(logout).toHaveBeenCalled();
    expect(clearSelection).toHaveBeenCalledWith(userId);
    expect(navigateByUrl).toHaveBeenCalledWith('/login');
  });

  it('should preserve the selection when logout fails', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household]));
    logout.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    clearSelection.mockClear();

    click('.dashboard-header button');

    expect(clearSelection).not.toHaveBeenCalled();
    expect(navigateByUrl).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('.selected-household h3').textContent)
      .toContain(household.name);
  });

  it('should not load households if the authenticated session cannot be retrieved', () => {
    fixture.destroy();
    getSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    getHouseholds.mockClear();
    getSelection.mockClear();

    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();

    expect(getHouseholds).not.toHaveBeenCalled();
    expect(getSelection).not.toHaveBeenCalled();
    expect(navigateByUrl).toHaveBeenCalledWith('/login');
  });

  it('should navigate back to the dashboard', () => {
    click('.dashboard-back');

    expect(navigateByUrl).toHaveBeenCalledWith('/dashboard');
  });

  it('shows invitations only for household managers and closes the panel when switching', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household, secondHousehold]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();

    expect(listInvitations).not.toHaveBeenCalled();
    click('.invitations-toggle');
    expect(listInvitations).toHaveBeenCalledWith(household.id);
    expect(fixture.nativeElement.querySelector('app-household-invitations')).not.toBeNull();

    fixture.nativeElement.querySelectorAll('.household-option')[1].click();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.invitations-toggle')).toBeNull();
    expect(fixture.nativeElement.querySelector('app-household-invitations')).toBeNull();
    expect(listInvitations).toHaveBeenCalledTimes(1);
  });

  it('lets regular members view the directory and clears old rows when switching households', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([secondHousehold, household]));
    getMembers.mockReturnValueOnce(of([{
      userId, displayName: 'Fictional member', role: 'Member',
      joinedAtUtc: '2026-01-01T00:00:00Z', isCurrentUser: true
    }])).mockReturnValue(of([]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();

    expect(getMembers).not.toHaveBeenCalled();
    click('.members-toggle');
    expect(getMembers).toHaveBeenCalledWith(secondHousehold.id);
    expect(fixture.nativeElement.textContent).toContain('Fictional member');
    expect(fixture.nativeElement.textContent).toContain('(You)');
    const options: NodeListOf<HTMLButtonElement> =
      fixture.nativeElement.querySelectorAll('.household-option');
    options[1].click();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#household-members-panel')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('Fictional member');
    click('.members-toggle');
    expect(getMembers).toHaveBeenLastCalledWith(household.id);
  });

  it('clears the directory when membership is revoked and refresh is denied', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household]));
    getMembers.mockReturnValueOnce(of([{
      userId, displayName: 'Private member name', role: 'Owner',
      joinedAtUtc: '2026-01-01T00:00:00Z', isCurrentUser: true
    }])).mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.members-toggle');
    click('.refresh-members');
    expect(fixture.nativeElement.textContent).toContain('This household is no longer accessible.');
    expect(fixture.nativeElement.textContent).not.toContain('Private member name');
    expect(fixture.nativeElement.querySelector('.refresh-members')).toBeNull();
  });
  const directoryOwner = {
    userId, displayName: 'Fictional owner', role: 'Owner',
    joinedAtUtc: '2026-01-01T00:00:00Z', isCurrentUser: true
  };
  const directoryMember = {
    userId: 'other-user', displayName: 'Fictional member', role: 'Member',
    joinedAtUtc: '2026-01-01T00:00:00Z', isCurrentUser: false
  };

  it('requires confirmation, blocks switching during the mutation, and refreshes roles', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household, secondHousehold]));
    getMembers.mockReturnValueOnce(of([directoryOwner, directoryMember]))
      .mockReturnValue(of([directoryOwner, { ...directoryMember, role: 'Administrator' }]));
    const response = new Subject<void>();
    changeMemberRole.mockReturnValue(response);
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.members-toggle');
    expect(fixture.nativeElement.querySelectorAll('.change-member-role')).toHaveLength(1);
    click('.change-member-role');
    expect(changeMemberRole).not.toHaveBeenCalled();
    click('.cancel-role-change');
    expect(changeMemberRole).not.toHaveBeenCalled();
    click('.change-member-role');
    click('.confirm-role-change');
    expect(changeMemberRole).toHaveBeenCalledWith(household.id, directoryMember.userId,
      'Member', 'Administrator');
    const options: NodeListOf<HTMLButtonElement> =
      fixture.nativeElement.querySelectorAll('.household-option');
    expect(options[1].disabled).toBe(true);
    response.next();
    response.complete();
    fixture.detectChanges();
    expect(getMembers).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.textContent).toContain('Member role updated.');
    expect(fixture.nativeElement.querySelector('.change-member-role').textContent)
      .toContain('Demote to member');
    expect(options[1].disabled).toBe(false);
  });

  it('does not offer role management to administrators or members', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([{ ...household, role: 'Administrator' }]));
    getMembers.mockReturnValue(of([{ ...directoryOwner, role: 'Administrator' }, directoryMember]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.members-toggle');
    expect(fixture.nativeElement.querySelector('.change-member-role')).toBeNull();
    expect(changeMemberRole).not.toHaveBeenCalled();
  });

  it('discards stale directory state on a role conflict and requires refresh', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household]));
    getMembers.mockReturnValue(of([directoryOwner, directoryMember]));
    changeMemberRole.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.members-toggle');
    click('.change-member-role');
    click('.confirm-role-change');
    expect(fixture.nativeElement.textContent).toContain('Refresh to check current membership');
    expect(fixture.nativeElement.querySelector('.change-member-role')).toBeNull();
    click('.refresh-members');
    expect(getMembers).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.querySelector('.change-member-role')).not.toBeNull();
  });

  it('requires named confirmation, blocks switching during removal, and refreshes the directory', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household, secondHousehold]));
    getMembers.mockReturnValueOnce(of([directoryOwner, directoryMember]))
      .mockReturnValue(of([directoryOwner]));
    const response = new Subject<void>();
    removeMember.mockReturnValue(response);
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.members-toggle');
    expect(fixture.nativeElement.querySelectorAll('.remove-member')).toHaveLength(1);
    click('.remove-member');
    expect(removeMember).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('.removal-confirmation').textContent)
      .toContain(directoryMember.displayName);
    expect(fixture.nativeElement.querySelector('.change-member-role').disabled).toBe(true);
    click('.cancel-member-removal');
    expect(removeMember).not.toHaveBeenCalled();
    click('.remove-member');
    const confirm: HTMLButtonElement = fixture.nativeElement.querySelector('.confirm-member-removal');
    confirm.click();
    // Repeated click before change detection must not issue another request.
    confirm.click();
    fixture.detectChanges();
    expect(removeMember).toHaveBeenCalledTimes(1);
    expect(removeMember).toHaveBeenCalledWith(household.id, directoryMember.userId, 'Member');
    expect(fixture.nativeElement.textContent).toContain('Removing member');
    const options: NodeListOf<HTMLButtonElement> =
      fixture.nativeElement.querySelectorAll('.household-option');
    expect(options[1].disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('.members-toggle').disabled).toBe(true);
    response.next();
    response.complete();
    fixture.detectChanges();
    expect(getMembers).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.textContent).toContain('Member removed.');
    expect(fixture.nativeElement.querySelector('.remove-member')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain(directoryMember.displayName);
    expect(options[1].disabled).toBe(false);
  });

  for (const callerRole of ['Owner', 'Administrator', 'Member'] as const) {
    it(`shows only permitted removal targets for ${callerRole}`, () => {
      fixture.destroy();
      getHouseholds.mockReturnValue(of([{ ...household, role: callerRole }]));
      getMembers.mockReturnValue(of([
        { ...directoryOwner, role: callerRole },
        directoryMember,
        { ...directoryMember, userId: 'another-admin', displayName: 'Another admin', role: 'Administrator' },
        { ...directoryMember, userId: 'another-owner', displayName: 'Another owner', role: 'Owner' }
      ]));
      fixture = TestBed.createComponent(HouseholdManagement);
      fixture.detectChanges();
      click('.members-toggle');
      const buttons: NodeListOf<HTMLButtonElement> = fixture.nativeElement.querySelectorAll('.remove-member');
      const labels = Array.from(buttons, button => button.getAttribute('aria-label'));
      expect(labels).toEqual(callerRole === 'Owner'
        ? [`Remove ${directoryMember.displayName}`, 'Remove Another admin']
        : callerRole === 'Administrator' ? [`Remove ${directoryMember.displayName}`] : []);
      expect(removeMember).not.toHaveBeenCalled();
    });
  }

  it('clears stale data after a removal conflict and requires refresh', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household]));
    getMembers.mockReturnValue(of([directoryOwner, directoryMember]));
    removeMember.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.members-toggle');
    click('.remove-member');
    click('.confirm-member-removal');
    expect(fixture.nativeElement.textContent).toContain('Refresh to check current membership');
    expect(fixture.nativeElement.querySelector('.remove-member')).toBeNull();
    click('.refresh-members');
    expect(getMembers).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.querySelector('.remove-member')).not.toBeNull();
  });

  it('does not retry a committed removal when refreshing fails', () => {
    fixture.destroy();
    getHouseholds.mockReturnValue(of([household]));
    getMembers.mockReturnValueOnce(of([directoryOwner, directoryMember]))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 })))
      .mockReturnValue(of([directoryOwner]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.members-toggle');
    click('.remove-member');
    click('.confirm-member-removal');
    expect(fixture.nativeElement.textContent).toContain('Member removed, but the directory could not be refreshed');
    expect(fixture.nativeElement.querySelector('.remove-member')).toBeNull();
    click('.refresh-members');
    expect(getMembers).toHaveBeenCalledTimes(3);
    expect(removeMember).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.querySelector('.remove-member')).toBeNull();
  });

  it('requires confirmation, blocks duplicate departure and switches to another accessible household', () => {
    fixture.destroy();
    getHouseholds.mockClear();
    getHouseholds.mockReturnValueOnce(of([secondHousehold, household]))
      .mockReturnValue(of([household]));
    const response = new Subject<void>();
    leaveHousehold.mockReturnValue(response);
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.members-toggle');
    click('.leave-start');
    expect(fixture.nativeElement.querySelector('.leave-confirmation').textContent)
      .toContain(secondHousehold.name);
    expect(leaveHousehold).not.toHaveBeenCalled();
    click('.leave-cancel');
    expect(leaveHousehold).not.toHaveBeenCalled();
    click('.leave-start');
    const confirm: HTMLButtonElement = fixture.nativeElement.querySelector('.leave-confirm');
    confirm.click();
    confirm.click();
    fixture.detectChanges();
    expect(leaveHousehold).toHaveBeenCalledTimes(1);
    expect(leaveHousehold).toHaveBeenCalledWith(secondHousehold.id, 'Member');
    const options: NodeListOf<HTMLButtonElement> = fixture.nativeElement.querySelectorAll('.household-option');
    expect(options[1].disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('.dashboard-back').disabled).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Leaving household');
    response.next();
    response.complete();
    fixture.detectChanges();
    expect(getHouseholds).toHaveBeenCalledTimes(2);
    expect(clearSelection).toHaveBeenCalledWith(userId);
    expect(saveSelection).toHaveBeenLastCalledWith(userId, household.id);
    expect(fixture.nativeElement.querySelector('.selected-household h3').textContent)
      .toContain(household.name);
    expect(fixture.nativeElement.querySelector('#household-members-panel')).toBeNull();
    expect(fixture.nativeElement.querySelectorAll('.household-option')).toHaveLength(1);
    expect(fixture.nativeElement.textContent).toContain('You left ' + secondHousehold.name);
  });

  it('clears saved selection after leaving the final accessible household', () => {
    fixture.destroy();
    getHouseholds.mockClear();
    getHouseholds.mockReturnValueOnce(of([secondHousehold])).mockReturnValue(of([]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    saveSelection.mockClear();
    click('.leave-start');
    click('.leave-confirm');
    expect(leaveHousehold).toHaveBeenCalledWith(secondHousehold.id, 'Member');
    expect(clearSelection).toHaveBeenCalledWith(userId);
    expect(saveSelection).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('.selected-household')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain("You don't belong to any households yet.");
    expect(logout).not.toHaveBeenCalled();
  });

  it('explains last-owner denial and preserves household selection', () => {
    fixture.destroy();
    getHouseholds.mockClear();
    getHouseholds.mockReturnValue(of([household]));
    leaveHousehold.mockReturnValue(throwError(() => new HttpErrorResponse({
      status: 403, error: { message: 'The last active owner cannot leave the household.' }
    })));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    clearSelection.mockClear();
    click('.leave-start');
    expect(fixture.nativeElement.querySelector('.leave-confirmation').textContent)
      .toContain('Another active owner');
    click('.leave-confirm');
    expect(leaveHousehold).toHaveBeenCalledWith(household.id, 'Owner');
    expect(clearSelection).not.toHaveBeenCalled();
    expect(getHouseholds).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.textContent).toContain('The last active owner cannot leave');
    expect(fixture.nativeElement.querySelector('.selected-household h3').textContent)
      .toContain(household.name);
  });

  it('refreshes roles after a stale departure request without automatically repeating it', () => {
    fixture.destroy();
    getHouseholds.mockClear();
    getHouseholds.mockReturnValueOnce(of([secondHousehold]))
      .mockReturnValue(of([{ ...secondHousehold, role: 'Administrator' }]));
    leaveHousehold.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.leave-start');
    click('.leave-confirm');
    expect(getHouseholds).toHaveBeenCalledTimes(2);
    expect(leaveHousehold).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.textContent).toContain('Your membership role changed');
    expect(fixture.nativeElement.querySelector('.selected-household').textContent)
      .toContain('Administrator');
    expect(fixture.nativeElement.querySelector('.leave-confirmation')).toBeNull();
  });

  it('clears stale selection on failed refresh and retries only the household list', () => {
    fixture.destroy();
    getHouseholds.mockClear();
    getHouseholds.mockReturnValueOnce(of([secondHousehold]))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 })))
      .mockReturnValue(of([household]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.leave-start');
    click('.leave-confirm');
    expect(fixture.nativeElement.querySelector('.selected-household')).toBeNull();
    expect(clearSelection).toHaveBeenCalledWith(userId);
    expect(fixture.nativeElement.textContent).toContain('You left the household, but the household list could not be refreshed');
    click('.household-retry');
    expect(leaveHousehold).toHaveBeenCalledTimes(1);
    expect(getHouseholds).toHaveBeenCalledTimes(3);
    expect(saveSelection).toHaveBeenLastCalledWith(userId, household.id);
    expect(fixture.nativeElement.querySelector('.selected-household h3').textContent)
      .toContain(household.name);
  });

  it('cancels departure confirmation when switching households', () => {
    fixture.destroy();
    getHouseholds.mockClear();
    getHouseholds.mockReturnValue(of([secondHousehold, household]));
    fixture = TestBed.createComponent(HouseholdManagement);
    fixture.detectChanges();
    click('.leave-start');
    const options: NodeListOf<HTMLButtonElement> = fixture.nativeElement.querySelectorAll('.household-option');
    options[1].click();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.leave-confirmation')).toBeNull();
    expect(leaveHousehold).not.toHaveBeenCalled();
  });
});
