import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { HouseholdInvitationService } from './household-invitation.service';

describe('HouseholdInvitationService', () => {
  let service: HouseholdInvitationService;
  let http: HttpTestingController;
  const householdId = 'test household';
  const url = '/api/households/test%20household/invitations';
  const invitation = {
    id: 'test-invitation',
    email: 'RECIPIENT@EXAMPLE.TEST',
    phoneNumber: null,
    createdAtUtc: '2026-12-18T00:00:00Z',
    expiresAtUtc: '2026-12-20T00:00:00Z',
    status: 'Pending'
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()]
    });
    service = TestBed.inject(HouseholdInvitationService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('lists invitations for the selected household', () => {
    service.list(householdId).subscribe(items => expect(items).toEqual([invitation]));
    const request = http.expectOne(url);
    expect(request.request.method).toBe('GET');
    request.flush([invitation]);
  });

  it('refreshes CSRF before creating an invitation with both optional contacts', () => {
    const body = { email: 'recipient@example.test', phoneNumber: '+12025550100', lifetimeHours: 48 };
    const created = { invitation, token: 'fictional-test-code' };
    service.create(householdId, body).subscribe(item => expect(item).toEqual(created));
    http.expectNone(url);
    http.expectOne('/api/auth/csrf').flush(null);
    const request = http.expectOne(url);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual(body);
    request.flush(created);
  });

  it('does not issue an invitation if CSRF refresh fails', () => {
    let failed = false;
    service.create(householdId, { email: null, phoneNumber: '+12025550100', lifetimeHours: 48 })
      .subscribe({ error: () => failed = true });
    http.expectOne('/api/auth/csrf').flush(null, { status: 403, statusText: 'Forbidden' });
    http.expectNone(url);
    expect(failed).toBe(true);
  });

  it('refreshes CSRF before revoking the specified invitation', () => {
    service.revoke(householdId, 'test invitation').subscribe();
    const revokeUrl = url + '/test%20invitation/revoke';
    http.expectNone(revokeUrl);
    http.expectOne('/api/auth/csrf').flush(null);
    const request = http.expectOne(revokeUrl);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({});
    request.flush(null);
  });
  it('accepts only after refreshing CSRF and sends the token in the body', () => {
    const token = 'A'.repeat(43);
    const url = '/api/household-invitations/accept';
    const household = { id: 'joined', name: 'Test home', role: 'Member' as const };
    service.accept(token).subscribe(result => expect(result).toEqual(household));
    http.expectNone(url);
    http.expectOne('/api/auth/csrf').flush(null);
    const request = http.expectOne(url);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ token });
    request.flush(household);
  });

  it('does not accept when CSRF refresh fails', () => {
    const url = '/api/household-invitations/accept';
    service.accept('A'.repeat(43)).subscribe({ error: error => expect(error.status).toBe(403) });
    http.expectOne('/api/auth/csrf').flush(null, { status: 403, statusText: 'Forbidden' });
    http.expectNone(url);
  });
  it('lists eligible former members for the selected household', () => {
    const member = { userId: 'former user', displayName: 'Example', previousRole: 'Member' };
    service.listFormerMembers(householdId).subscribe(items => expect(items).toEqual([member]));
    const request = http.expectOne(url + '/former-members');
    expect(request.request.method).toBe('GET');
    request.flush([member]);
  });

  it('refreshes CSRF and targets the encoded former member identifier', () => {
    const body = { email: null, phoneNumber: '+12025550100', lifetimeHours: 48 };
    const created = { invitation: { ...invitation, isReinstatement: true }, token: 'test-code' };
    const targetUrl = url + '/reinstate/former%20user';
    service.createReinstatement(householdId, 'former user', body)
      .subscribe(item => expect(item).toEqual(created));
    http.expectNone(targetUrl);
    http.expectOne('/api/auth/csrf').flush(null);
    const request = http.expectOne(targetUrl);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual(body);
    request.flush(created);
  });

  it('does not issue a reinstatement when CSRF fails', () => {
    service.createReinstatement(householdId, 'former user', {
      email: 'example@example.test', phoneNumber: null, lifetimeHours: 48
    }).subscribe({ error: error => expect(error.status).toBe(403) });
    http.expectOne('/api/auth/csrf').flush(null, { status: 403, statusText: 'Forbidden' });
    http.expectNone(url + '/reinstate/former%20user');
  });

});
