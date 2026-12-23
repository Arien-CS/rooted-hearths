import { Location } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router } from '@angular/router';
import { BehaviorSubject, of, throwError } from 'rxjs';
import { vi } from 'vitest';
import { AuthService } from '../../core/services/auth.service';
import { HouseholdInvitationService } from '../../core/services/household-invitation.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';
import { RegistrationService } from '../../core/services/registration.service';
import { InvitationRecipient } from './invitation-recipient';

describe('InvitationRecipient', () => {
  const token = 'A'.repeat(43);
  const session = { userId: 'user-1' };
  const household = { id: 'household-1', name: 'Test home', role: 'Member' };
  let fixture: ComponentFixture<InvitationRecipient>;
  let fragment: BehaviorSubject<string | null>;
  const getSession = vi.fn();
  const login = vi.fn();
  const logout = vi.fn();
  const accept = vi.fn();
  const replaceState = vi.fn();
  const saveSelection = vi.fn();
  const clearSelection = vi.fn();
  const navigateByUrl = vi.fn();
  const registrationSession = vi.fn();
  const registrationActivate = vi.fn();

  beforeEach(async () => {
    vi.resetAllMocks();
    fragment = new BehaviorSubject<string | null>('token=' + token);
    getSession.mockReturnValue(of(session));
    registrationSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    registrationActivate.mockReturnValue(of(undefined));
    login.mockReturnValue(of(session));
    logout.mockReturnValue(of(undefined));
    accept.mockReturnValue(of(household));
    await TestBed.configureTestingModule({
      imports: [InvitationRecipient],
      providers: [
        { provide: RegistrationService, useValue: { session: registrationSession, activate: registrationActivate } },
        { provide: AuthService, useValue: { getSession, login, logout } },
        { provide: HouseholdInvitationService, useValue: { accept } },
        { provide: HouseholdSelectionService, useValue: { saveSelection, clearSelection } },
        { provide: ActivatedRoute, useValue: { fragment } },
        { provide: Location, useValue: { replaceState, getState: () => ({}) } },
        { provide: Router, useValue: { navigateByUrl } }
      ]
    }).compileComponents();
    fixture = TestBed.createComponent(InvitationRecipient);
  });

  function click(label: string): void {
    const buttons: HTMLButtonElement[] = Array.from(fixture.nativeElement.querySelectorAll('button'));
    buttons.find(button => button.textContent?.trim() === label)!.click();
    fixture.detectChanges();
  }

  function input(selector: string, value: string): void {
    const element: HTMLInputElement = fixture.nativeElement.querySelector(selector);
    element.value = value;
    element.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function submit(): void {
    fixture.nativeElement.querySelector('form').dispatchEvent(new Event('submit', { cancelable: true }));
    fixture.detectChanges();
  }

  it('removes the token from the URL and never accepts automatically', () => {
    fixture.detectChanges();
    expect(replaceState).toHaveBeenCalledWith('/invite', '', {});
    expect(accept).not.toHaveBeenCalled();
    expect(saveSelection).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).not.toContain(token);
    click('Accept invitation');
    expect(accept).toHaveBeenCalledWith(token);
    expect(saveSelection).toHaveBeenCalledWith(session.userId, household.id);
    expect(fixture.nativeElement.textContent).toContain('Test home');
    click('Open dashboard');
    expect(navigateByUrl).toHaveBeenCalledWith('/dashboard');
  });

  it('allows sign in without redirecting or losing the invitation', () => {
    getSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    fixture.detectChanges();
    input('#join-email', 'recipient@example.test');
    input('#join-password', 'fictional-password');
    submit();
    expect(login).toHaveBeenCalledWith('recipient@example.test', 'fictional-password');
    expect(navigateByUrl).not.toHaveBeenCalled();
    expect(accept).not.toHaveBeenCalled();
    click('Accept invitation');
    expect(accept).toHaveBeenCalledWith(token);
  });

  it('allows a different account to sign in before accepting', () => {
    fixture.detectChanges();
    click('Use another account');
    expect(clearSelection).toHaveBeenCalledWith(session.userId);
    expect(fixture.nativeElement.querySelector('#join-email')).not.toBeNull();
    expect(accept).not.toHaveBeenCalled();
  });

  it('does not select a household on recipient mismatch', () => {
    accept.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    fixture.detectChanges();
    click('Accept invitation');
    expect(fixture.nativeElement.textContent).toContain('invitation is unavailable');
    expect(saveSelection).not.toHaveBeenCalled();
  });

  it('allows sign in again after an expired session', () => {
    accept.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 401 })));
    fixture.detectChanges();
    click('Accept invitation');
    expect(fixture.nativeElement.querySelector('#join-email')).not.toBeNull();
    expect(saveSelection).not.toHaveBeenCalled();
    input('#join-email', 'recipient@example.test');
    input('#join-password', 'fictional-password');
    submit();
    click('Accept invitation');
    expect(accept).toHaveBeenCalledTimes(2);
  });

  it('rejects malformed links and supports manual code entry', () => {
    fragment.next('token=invalid');
    fixture.detectChanges();
    expect(replaceState).toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Invalid invitation link');
    input('#join-code', 'short');
    submit();
    expect(accept).not.toHaveBeenCalled();
    input('#join-code', token);
    submit();
    click('Accept invitation');
    expect(accept).toHaveBeenCalledWith(token);
  });
  it('returns to sign-in after activation without conceding membership or losing the invitation', () => {
    getSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    registrationSession.mockReturnValue(of({
      emailConfirmed: true, phoneConfirmed: true, expiresAtUtc: '2030-01-01T00:00:00Z'
    }));
    fixture.detectChanges();
    click('Create an account');
    input('#registration-password', 'fictional-password');
    input('#registration-repeat-password', 'fictional-password');
    submit();
    expect(registrationActivate).toHaveBeenCalledWith('fictional-password');
    expect(login).not.toHaveBeenCalled();
    expect(accept).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Account activated');
    input('#join-email', 'recipient@example.test');
    input('#join-password', 'fictional-password');
    submit();
    expect(accept).not.toHaveBeenCalled();
    click('Accept invitation');
    expect(accept).toHaveBeenCalledWith(token);
  });

  it('allows enrollment resume after the raw invitation has been removed', () => {
    fragment.next(null);
    getSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    registrationSession.mockReturnValue(of({
      emailConfirmed: true, phoneConfirmed: false, expiresAtUtc: '2030-01-01T00:00:00Z'
    }));
    fixture.detectChanges();
    click('Resume registration');
    expect(registrationSession).toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Send SMS code');
    expect(accept).not.toHaveBeenCalled();
  });
  it('explains when a former member needs a targeted reinstatement invitation', () => {
    accept.mockReturnValue(throwError(() => new HttpErrorResponse({
      status: 409, error: 'Membership already exists.'
    })));
    fixture.detectChanges();
    click('Accept invitation');
    expect(fixture.nativeElement.textContent).toContain('new reinstatement invitation');
    expect(saveSelection).not.toHaveBeenCalled();
  });

  it('distinguishes an actual duplicate household name from a former membership', () => {
    accept.mockReturnValue(throwError(() => new HttpErrorResponse({
      status: 409, error: 'You already belong to a household with this name.'
    })));
    fixture.detectChanges();
    click('Accept invitation');
    expect(fixture.nativeElement.textContent).toContain('You already belong to a household with this name.');
    expect(saveSelection).not.toHaveBeenCalled();
  });

});
