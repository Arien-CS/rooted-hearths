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
});