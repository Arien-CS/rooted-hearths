import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';

import {
  HttpTestingController,
  provideHttpClientTesting
} from '@angular/common/http/testing';

import { HouseholdService } from './household.service';

describe('HouseholdService', () => {
  let service: HouseholdService;
  let httpMock: HttpTestingController;

  const household = {
    id: 'test-household-id',
    name: 'Test Household',
    role: 'Owner'
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting()
      ]
    });

    service = TestBed.inject(HouseholdService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should retrieve accessible households', () => {
    service.getHouseholds().subscribe(response => {
      expect(response).toEqual([household]);
    });

    const request = httpMock.expectOne('/api/households');

    expect(request.request.method).toBe('GET');

    request.flush([household]);
  });

  it('should retrieve a specific household', () => {
    service.getHousehold(household.id).subscribe(response => {
      expect(response).toEqual(household);
    });

    const request = httpMock.expectOne(
      `/api/households/${household.id}`
    );

    expect(request.request.method).toBe('GET');

    request.flush(household);
  });

  it('should obtain a CSRF token before creating a household', () => {
    service.createHousehold(household.name).subscribe(response => {
      expect(response).toEqual(household);
    });

    httpMock.expectNone('/api/households');

    httpMock.expectOne('/api/auth/csrf').flush(null);

    const request = httpMock.expectOne('/api/households');

    expect(request.request.method).toBe('POST');

    expect(request.request.body).toEqual({
      name: household.name
    });

    request.flush(household);
  });

  it('should not create a household if CSRF initialization fails', () => {
    let rejected = false;

    service.createHousehold(household.name).subscribe({
      error: error => {
        expect(error.status).toBe(403);
        rejected = true;
      }
    });

    httpMock.expectOne('/api/auth/csrf').flush(null, {
      status: 403,
      statusText: 'Forbidden'
    });

    httpMock.expectNone('/api/households');

    expect(rejected).toBe(true);
  });

  it('should obtain a CSRF token before renaming a household', () => {
    const updated = {
      ...household,
      name: 'Renamed Household'
    };

    const url = `/api/households/${household.id}`;

    service.renameHousehold(
      household.id,
      updated.name
    ).subscribe(response => {
      expect(response).toEqual(updated);
    });

    httpMock.expectNone(url);

    httpMock.expectOne('/api/auth/csrf').flush(null);

    const request = httpMock.expectOne(url);

    expect(request.request.method).toBe('PATCH');

    expect(request.request.body).toEqual({
      name: updated.name
    });

    request.flush(updated);
  });

  it('should list recoverable deleted households', () => {
    const deleted = { id: household.id, name: household.name,
      deletedAtUtc: '2026-01-01T00:00:00Z',
      restoreUntilUtc: '2026-01-31T00:00:00Z' };
    service.getDeletedHouseholds().subscribe(items => {
      expect(items).toEqual([deleted]);
    });
    const request = httpMock.expectOne('/api/households/deleted');
    expect(request.request.method).toBe('GET');
    request.flush([deleted]);
  });

  it('should refresh CSRF before deleting a household', () => {
    const url = `/api/households/${household.id}/delete`;
    service.deleteHousehold(household.id, household.name).subscribe();
    httpMock.expectNone(url);
    httpMock.expectOne('/api/auth/csrf').flush(null);
    const request = httpMock.expectOne(url);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ confirmationName: household.name });
    request.flush(null);
  });

  it('should refresh CSRF before restoring a household', () => {
    const url = `/api/households/${household.id}/restore`;
    service.restoreHousehold(household.id).subscribe(result => {
      expect(result).toEqual(household);
    });
    httpMock.expectNone(url);
    httpMock.expectOne('/api/auth/csrf').flush(null);
    const request = httpMock.expectOne(url);
    expect(request.request.method).toBe('POST');
    request.flush(household);
  });
  it('refreshes CSRF before changing a role and encodes both identifiers', () => {
    const url = '/api/households/test%20house/members/test%20user/role';
    service.changeMemberRole('test house', 'test user', 'Member', 'Administrator').subscribe();
    httpMock.expectNone(url);
    httpMock.expectOne('/api/auth/csrf').flush(null);
    const request = httpMock.expectOne(url);
    expect(request.request.method).toBe('PATCH');
    expect(request.request.body).toEqual({ expectedRole: 'Member', role: 'Administrator' });
    request.flush(null);
  });

  it('does not change roles when CSRF initialization fails', () => {
    service.changeMemberRole('house', 'user', 'Member', 'Administrator')
      .subscribe({ error: error => expect(error.status).toBe(403) });
    httpMock.expectOne('/api/auth/csrf').flush(null, { status: 403, statusText: 'Forbidden' });
    httpMock.expectNone('/api/households/house/members/user/role');
  });
  it('refreshes CSRF before removing a member and encodes both identifiers', () => {
    const url = '/api/households/test%20house/members/test%20user/remove';
    service.removeMember('test house', 'test user', 'Administrator').subscribe();
    httpMock.expectNone(url);
    httpMock.expectOne('/api/auth/csrf').flush(null);
    const request = httpMock.expectOne(url);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ expectedRole: 'Administrator' });
    request.flush(null);
  });

  it('does not remove a member when CSRF initialization fails', () => {
    service.removeMember('house', 'user', 'Member')
      .subscribe({ error: error => expect(error.status).toBe(403) });
    httpMock.expectOne('/api/auth/csrf').flush(null, { status: 403, statusText: 'Forbidden' });
    httpMock.expectNone('/api/households/house/members/user/remove');
  });
  it('refreshes CSRF before leaving and encodes the household identifier', () => {
    const url = '/api/households/test%20house/leave';
    service.leaveHousehold('test house', 'Owner').subscribe();
    httpMock.expectNone(url);
    httpMock.expectOne('/api/auth/csrf').flush(null);
    const request = httpMock.expectOne(url);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ expectedRole: 'Owner' });
    request.flush(null);
  });

  it('does not leave a household when CSRF initialization fails', () => {
    service.leaveHousehold('house', 'Member')
      .subscribe({ error: error => expect(error.status).toBe(403) });
    httpMock.expectOne('/api/auth/csrf').flush(null, { status: 403, statusText: 'Forbidden' });
    httpMock.expectNone('/api/households/house/leave');
  });
});
