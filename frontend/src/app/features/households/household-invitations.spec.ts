import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { vi } from 'vitest';
import { HouseholdInvitations } from './household-invitations';
import { HouseholdInvitationService, HouseholdInvitationSummary } from '../../core/services/household-invitation.service';

describe('HouseholdInvitations', () => {
  let fixture: ComponentFixture<HouseholdInvitations>;
  const list = vi.fn();
  const create = vi.fn();
  const revoke = vi.fn();
  const navigateByUrl = vi.fn();
  const householdId = 'fictional-household';
  const pending: HouseholdInvitationSummary = {
    id: 'invitation-test-id',
    email: 'RECIPIENT@EXAMPLE.TEST',
    phoneNumber: null,
    createdAtUtc: new Date(Date.now() - 60_000).toISOString(),
    expiresAtUtc: new Date(Date.now() + 86_400_000).toISOString(),
    status: 'Pending'
  };
  const code = 'A'.repeat(43);

  beforeEach(async () => {
    list.mockReset().mockReturnValue(of([]));
    create.mockReset().mockReturnValue(of({ invitation: pending, token: code }));
    revoke.mockReset().mockReturnValue(of(undefined));
    navigateByUrl.mockReset().mockResolvedValue(true);

    await TestBed.configureTestingModule({
      imports: [HouseholdInvitations],
      providers: [
        { provide: HouseholdInvitationService, useValue: { list, create, revoke } },
        { provide: Router, useValue: { navigateByUrl } }
      ]
    }).compileComponents();
    fixture = TestBed.createComponent(HouseholdInvitations);
    fixture.componentRef.setInput('householdId', householdId);
    fixture.detectChanges();
  });

  function input(selector: string, value: string): void {
    const element: HTMLInputElement = fixture.nativeElement.querySelector(selector);
    element.value = value;
    element.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function click(selector: string): void {
    fixture.nativeElement.querySelector(selector).click();
    fixture.detectChanges();
  }

  function submit(): void {
    const event = new Event('submit', { bubbles: true, cancelable: true });
    fixture.nativeElement.querySelector('.invitation-form').dispatchEvent(event);
    fixture.detectChanges();
    expect(event.defaultPrevented).toBe(true);
  }

  function reloadWith(items: HouseholdInvitationSummary[]): void {
    list.mockReturnValue(of(items));
    click('.invite-list-heading button');
  }

  it('loads only the selected household and displays the empty state', () => {
    expect(list).toHaveBeenCalledWith(householdId);
    expect(fixture.nativeElement.textContent).toContain('No invitations yet.');
  });

  it('rejects empty or invalid contacts and a fractional lifetime', () => {
    submit();
    input('#invitation-email', 'not-an-email');
    submit();
    input('#invitation-email', '');
    input('#invitation-phone', '555-0100');
    submit();
    input('#invitation-phone', '+12025550100');
    input('#invitation-lifetime', '1.5');
    submit();
    expect(create).not.toHaveBeenCalled();
  });

  it('creates an email-only invitation and discards the one-time code on Done', () => {
    input('#invitation-email', 'recipient@example.test');
    submit();
    expect(create).toHaveBeenCalledWith(householdId, {
      email: 'recipient@example.test', phoneNumber: null, lifetimeHours: 48
    });
    const field: HTMLInputElement = fixture.nativeElement.querySelector('#invitation-code');
    expect(field.value).toBe(code);
    expect(field.readOnly).toBe(true);
    const link: HTMLInputElement = fixture.nativeElement.querySelector('#invitation-link');
    const url = new URL(link.value);
    expect(url.pathname.endsWith('/invite')).toBe(true);
    expect(url.search).toBe('');
    expect(new URLSearchParams(url.hash.slice(1)).get('token')).toBe(code);
    // A second issuance cannot erase the only copy accidentally.
    submit();
    expect(create).toHaveBeenCalledTimes(1);
    click('.invitation-code .secondary-button');
    expect(fixture.nativeElement.querySelector('#invitation-code')).toBeNull();
    expect(fixture.nativeElement.querySelector('#invitation-link')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain(code);
  });

  it('copies the one-time code only on explicit user action', async () => {
    const original = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true, value: { writeText }
    });

    try {
      input('#invitation-email', 'recipient@example.test');
      submit();
      expect(writeText).not.toHaveBeenCalled();
      click('.invitation-code .invite-actions button');
      await Promise.resolve();
      fixture.detectChanges();
      expect(writeText).toHaveBeenCalledWith(code);
      expect(fixture.nativeElement.textContent).toContain('Invitation code copied.');
      click('.invitation-code .invite-actions button:nth-child(2)');
      await Promise.resolve();
      fixture.detectChanges();
      expect(writeText).toHaveBeenLastCalledWith(
        fixture.nativeElement.querySelector('#invitation-link').value
      );
      expect(fixture.nativeElement.textContent).toContain('Invitation link copied.');
    } finally {
      if (original) {
        Object.defineProperty(navigator, 'clipboard', original);
      } else {
        Reflect.deleteProperty(navigator, 'clipboard');
      }
    }
  });

  it('supports both contacts in a single invitation', () => {
    input('#invitation-email', 'recipient@example.test');
    input('#invitation-phone', '+12025550100');
    input('#invitation-lifetime', '72');
    submit();
    expect(create).toHaveBeenCalledWith(householdId, {
      email: 'recipient@example.test', phoneNumber: '+12025550100', lifetimeHours: 72
    });
  });

  it('supports phone-only invitations', () => {
    input('#invitation-phone', '+12025550100');
    submit();
    expect(create).toHaveBeenCalledWith(householdId, {
      email: null, phoneNumber: '+12025550100', lifetimeHours: 48
    });
  });

  it('requires explicit revocation confirmation then removes the revoke control', () => {
    reloadWith([pending]);
    click('.invitation-row .danger-outline');
    expect(revoke).not.toHaveBeenCalled();
    click('.revoke-confirmation .secondary-button');
    expect(revoke).not.toHaveBeenCalled();
    click('.invitation-row .danger-outline');
    click('.revoke-confirmation .danger-button');
    expect(revoke).toHaveBeenCalledWith(householdId, pending.id);
    expect(fixture.nativeElement.textContent).toContain('Revoked');
    expect(fixture.nativeElement.querySelector('.invitation-row .danger-outline')).toBeNull();
  });

  it('cannot revoke terminal or locally expired invitations', () => {
    reloadWith([
      { ...pending, id: 'accepted', status: 'Accepted' },
      { ...pending, id: 'expired', expiresAtUtc: new Date(Date.now() - 1).toISOString() },
      { ...pending, id: 'revoked', status: 'Revoked' }
    ]);
    expect(fixture.nativeElement.textContent).toContain('Expired');
    expect(fixture.nativeElement.querySelector('.invitation-row .danger-outline')).toBeNull();
    expect(revoke).not.toHaveBeenCalled();
  });

  it('clears private details if the server denies access on refresh', () => {
    input('#invitation-email', 'recipient@example.test');
    submit();
    list.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    click('.invite-list-heading button');
    expect(fixture.nativeElement.textContent).toContain('no longer have permission');
    expect(fixture.nativeElement.querySelector('#invitation-code')).toBeNull();
    expect(fixture.nativeElement.querySelector('.invitation-row')).toBeNull();
    expect(fixture.nativeElement.querySelector('.invitation-form')).toBeNull();
  });

  it('blocks another issuance after an ambiguous server failure until refreshed', () => {
    create.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 })));
    input('#invitation-email', 'recipient@example.test');
    submit();
    expect(fixture.nativeElement.textContent).toContain('Refresh the list before retrying');
    submit();
    expect(create).toHaveBeenCalledTimes(1);
    reloadWith([]);
    submit();
    expect(create).toHaveBeenCalledTimes(2);
  });
});
