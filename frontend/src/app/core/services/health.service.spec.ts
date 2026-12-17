import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting
} from '@angular/common/http/testing';
import { HealthService } from './health.service';

describe('HealthService', () => {
  let service: HealthService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting()
      ]
    });

    service = TestBed.inject(HealthService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should retrieve the backend health status', () => {
    service.checkHealth().subscribe(response => {
      expect(response.status).toBe('healthy');
      expect(response.application).toBe('Rooted Hearths');
    });

    const request = httpMock.expectOne('/api/health');

    expect(request.request.method).toBe('GET');

    request.flush({
      status: 'healthy',
      application: 'Rooted Hearths'
    });
  });

  it('should report a backend error', () => {
    service.checkHealth().subscribe({
      next: () => {
        throw new Error('Expected an HTTP error');
      },
      error: error => {
        expect(error.status).toBe(503);
      }
    });

    const request = httpMock.expectOne('/api/health');

    request.flush('Service unavailable', {
      status: 503,
      statusText: 'Service Unavailable'
    });
  });
});