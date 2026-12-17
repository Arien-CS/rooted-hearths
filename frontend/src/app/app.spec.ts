import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting
} from '@angular/common/http/testing';
import { App } from './app';

describe('App', () => {
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting()
      ]
    });

    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should render the application title', () => {
    const fixture = TestBed.createComponent(App);

    httpMock.expectOne('/api/health').flush({
      status: 'healthy',
      application: 'Rooted Hearths'
    });

    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('h1').textContent)
      .toContain('Rooted Hearths');
  });

  it('should display a successful backend connection', () => {
    const fixture = TestBed.createComponent(App);

    httpMock.expectOne('/api/health').flush({
      status: 'healthy',
      application: 'Rooted Hearths'
    });

    fixture.detectChanges();

    expect(fixture.nativeElement.textContent)
      .toContain('Backend connected.');
  });

  it('should display an unavailable backend', () => {
    const fixture = TestBed.createComponent(App);

    httpMock.expectOne('/api/health').flush('Unavailable', {
      status: 503,
      statusText: 'Service Unavailable'
    });

    fixture.detectChanges();

    expect(fixture.nativeElement.textContent)
      .toContain('Backend unavailable.');
  });
});