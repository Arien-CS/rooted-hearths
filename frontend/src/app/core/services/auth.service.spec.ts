import { TestBed } from '@angular/core/testing';

import { provideHttpClient } from '@angular/common/http';

import {
  HttpTestingController,
  provideHttpClientTesting
} from '@angular/common/http/testing';

import { AuthService } from './auth.service';

describe('AuthService', () => {
  let service: AuthService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting()
      ]
    });

    service = TestBed.inject(AuthService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should retrieve the authenticated session', () => {
    service.getSession().subscribe(response => {
      expect(response.userId).toBe('test-user-id');
    });

    const request = httpMock.expectOne('/api/auth/session');

    expect(request.request.method).toBe('GET');

    request.flush({
      userId: 'test-user-id'
    });
  });

  it('should obtain CSRF tokens and establish a session', () => {
    service.login(
      'test@example.test',
      'FictionalTestPassword'
    ).subscribe(response => {
      expect(response.userId).toBe('test-user-id');
    });

    httpMock.expectOne('/api/auth/csrf').flush(null);

    const login = httpMock.expectOne('/api/auth/login');

    expect(login.request.method).toBe('POST');

    expect(login.request.body).toEqual({
      email: 'test@example.test',
      password: 'FictionalTestPassword'
    });

    login.flush(null);

    httpMock.expectOne('/api/auth/csrf').flush(null);

    httpMock.expectOne('/api/auth/session').flush({
      userId: 'test-user-id'
    });
  });

  it('should report invalid credentials', () => {
    let rejected = false;

    service.login(
      'test@example.test',
      'IncorrectPassword'
    ).subscribe({
      error: error => {
        expect(error.status).toBe(401);
        rejected = true;
      }
    });

    httpMock.expectOne('/api/auth/csrf').flush(null);

    httpMock.expectOne('/api/auth/login').flush(null, {
      status: 401,
      statusText: 'Unauthorized'
    });

    expect(rejected).toBe(true);

    httpMock.expectNone('/api/auth/session');
  });

  it('should refresh the CSRF token before logout', () => {
    service.logout().subscribe();

    httpMock.expectOne('/api/auth/csrf').flush(null);

    const logout = httpMock.expectOne('/api/auth/logout');

    expect(logout.request.method).toBe('POST');

    logout.flush(null);
  });
});