import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { vi } from 'vitest';
import { RegistrationService } from '../../core/services/registration.service';
import { RegistrationWizard } from './registration-wizard';

describe('RegistrationWizard', () => {
  let fixture: ComponentFixture<RegistrationWizard>;
  const token = 'A'.repeat(43);
  const pending = { emailConfirmed: false, phoneConfirmed: false, expiresAtUtc: '2030-01-01T00:00:00Z' };
  const verified = { ...pending, emailConfirmed: true, phoneConfirmed: true };
  const session = vi.fn();
  const start = vi.fn();
  const issue = vi.fn();
  const confirm = vi.fn();
  const activate = vi.fn();
  const failure = (status: number) => throwError(() => new HttpErrorResponse({ status }));

  beforeEach(async () => {
    vi.resetAllMocks();
    session.mockReturnValue(failure(401));
    start.mockReturnValue(of(pending));
    issue.mockReturnValue(of({ challengeId: 'fictional-challenge', expiresAtUtc: pending.expiresAtUtc }));
    confirm.mockReturnValue(of(undefined));
    activate.mockReturnValue(of(undefined));
    await TestBed.configureTestingModule({
      imports: [RegistrationWizard],
      providers: [{ provide: RegistrationService, useValue: { session, start, issue, confirm, activate } }]
    }).compileComponents();
    fixture = TestBed.createComponent(RegistrationWizard);
    fixture.componentRef.setInput('invitationToken', token);
  });

  function input(selector: string, value: string): void {
    const element: HTMLInputElement = fixture.nativeElement.querySelector(selector);
    element.value = value;
    element.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function click(label: string): void {
    const buttons: HTMLButtonElement[] = Array.from(fixture.nativeElement.querySelectorAll('button'));
    buttons.find(button => button.textContent?.trim() === label)!.click();
    fixture.detectChanges();
  }

  function submit(): void {
    fixture.nativeElement.querySelector('form').dispatchEvent(new Event('submit', { cancelable: true }));
    fixture.detectChanges();
  }

  it('starts only after explicit valid submission with both contacts', () => {
    fixture.detectChanges();
    expect(start).not.toHaveBeenCalled();
    input('#registration-name', 'Demo');
    input('#registration-email', 'demo@example.test');
    submit();
    expect(start).not.toHaveBeenCalled();
    input('#registration-phone', '+12025550100');
    submit();
    expect(start).toHaveBeenCalledWith({ invitationToken: token, displayName: 'Demo',
      email: 'demo@example.test', phoneNumber: '+12025550100' });
    expect(issue).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('#registration-password')).toBeNull();
  });

  it('resumes enrollment without a token and requires authoritative verification status', () => {
    fixture.componentRef.setInput('invitationToken', null);
    session.mockReturnValue(of(pending));
    fixture.detectChanges();
    expect(start).not.toHaveBeenCalled();
    click('Send email code');
    expect(issue).toHaveBeenCalledWith('Email');
    input('#registration-code', 'fictional-email-secret');
    session.mockReturnValue(of({ ...pending, emailConfirmed: true }));
    submit();
    expect(confirm).toHaveBeenCalledWith('fictional-challenge', 'fictional-email-secret');
    expect(fixture.nativeElement.querySelector('#registration-password')).toBeNull();
    expect(fixture.nativeElement.querySelector('#registration-code')).toBeNull();
    click('Send SMS code');
    input('#registration-code', 'abc123');
    submit();
    expect(confirm).toHaveBeenCalledTimes(1);
    input('#registration-code', '123456');
    session.mockReturnValue(of(verified));
    submit();
    expect(confirm).toHaveBeenLastCalledWith('fictional-challenge', '123456');
    expect(fixture.nativeElement.querySelector('#registration-password')).not.toBeNull();
  });

  it('requires matching valid passwords and emits activation only after success', () => {
    session.mockReturnValue(of(verified));
    const activated = vi.fn();
    fixture.componentInstance.activated.subscribe(activated);
    fixture.detectChanges();
    input('#registration-password', 'fictional-password');
    input('#registration-repeat-password', 'different-password');
    submit();
    expect(activate).not.toHaveBeenCalled();
    input('#registration-repeat-password', 'fictional-password');
    submit();
    expect(activate).toHaveBeenCalledWith('fictional-password');
    expect(activated).toHaveBeenCalledTimes(1);
  });

  it('fails closed when registration is disabled', () => {
    session.mockReturnValue(failure(503));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('currently unavailable');
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
    expect(start).not.toHaveBeenCalled();
    expect(activate).not.toHaveBeenCalled();
  });

  it('does not start without an invitation or an existing enrollment session', () => {
    fixture.componentRef.setInput('invitationToken', null);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('No unfinished registration');
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
  });

  it('does not expose activation after a failed status refresh following confirmation', () => {
    session.mockReturnValue(of(pending));
    fixture.detectChanges();
    click('Send email code');
    input('#registration-code', 'fictional-code');
    session.mockReturnValue(failure(500));
    submit();
    expect(fixture.nativeElement.querySelector('#registration-password')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Check registration status');
    expect(activate).not.toHaveBeenCalled();
  });

  it('clears secrets after a failed activation and does not emit success', () => {
    session.mockReturnValue(of(verified));
    activate.mockReturnValue(failure(400));
    const activated = vi.fn();
    fixture.componentInstance.activated.subscribe(activated);
    fixture.detectChanges();
    input('#registration-password', 'fictional-password');
    input('#registration-repeat-password', 'fictional-password');
    submit();
    expect(activated).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('#registration-password').value).toBe('');
    expect(fixture.nativeElement.querySelector('#registration-repeat-password').value).toBe('');
  });
});
