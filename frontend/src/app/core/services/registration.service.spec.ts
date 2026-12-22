import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { RegistrationService } from './registration.service';
import { Observable } from 'rxjs';

describe('RegistrationService', () => {
  let service: RegistrationService;
  let http: HttpTestingController;
  const status = { emailConfirmed: false, phoneConfirmed: false, expiresAtUtc: '2030-01-01T00:00:00Z' };

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(RegistrationService);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('reads enrollment state without sending credentials in the URL', () => {
    service.session().subscribe(result => expect(result).toEqual(status));
    const req = http.expectOne('/api/registration/session');
    expect(req.request.method).toBe('GET');
    req.flush(status);
  });

  it('refreshes CSRF before each enrollment mutation and uses only the expected body', () => {
    const start = { invitationToken: 'A'.repeat(43), displayName: 'Demo',
      email: 'demo@example.test', phoneNumber: '+12025550100' };
    const requests: {
  call: Observable<unknown>;
  path: string;
  body: object;
  response: object | null;
}[] = [
      { call: service.start(start), path: 'start', body: start, response: status },
      { call: service.issue('Phone'), path: 'verification/issue', body: { channel: 'Phone' },
        response: { challengeId: 'challenge', expiresAtUtc: status.expiresAtUtc } },
      { call: service.confirm('challenge', '123456'), path: 'verification/confirm',
        body: { challengeId: 'challenge', code: '123456' }, response: null },
      { call: service.activate('fictional-password'), path: 'activate',
        body: { password: 'fictional-password' }, response: null }
    ];
    for (const item of requests) {
      item.call.subscribe();
      const url = '/api/registration/' + item.path;
      http.expectNone(url);
      http.expectOne('/api/auth/csrf').flush(null);
      const req = http.expectOne(url);
      expect(req.request.method).toBe('POST');
      expect(req.request.body).toEqual(item.body);
      req.flush(item.response);
    }
  });

  it('does not activate if CSRF refresh fails', () => {
    service.activate('fictional-password').subscribe({ error: error => expect(error.status).toBe(403) });
    http.expectOne('/api/auth/csrf').flush(null, { status: 403, statusText: 'Forbidden' });
    http.expectNone('/api/registration/activate');
  });
});
