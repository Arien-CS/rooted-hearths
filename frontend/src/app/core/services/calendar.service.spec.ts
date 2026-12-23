import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { CalendarEventRequest, CalendarRange, CalendarService } from './calendar.service';

describe('CalendarService', () => {
  let service: CalendarService;
  let http: HttpTestingController;
  const household = 'example household';
  const base = '/api/households/example%20household/calendar/events';
  const range: CalendarRange = {
    startsAtUtc: '2027-03-01T06:00:00Z', endsAtUtc: '2027-04-01T05:00:00Z',
    startDate: '2027-03-01', endDateExclusive: '2027-04-01'
  };
  const body: CalendarEventRequest = {
    title: 'Fictional event', description: null, location: null, color: 'sage', visibility: 'private', isAllDay: true,
    startsAtUtc: null, endsAtUtc: null, timeZoneId: null,
    startDate: '2027-03-14', endDateExclusive: '2027-03-15', expectedRevision: null
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()]
    });
    service = TestBed.inject(CalendarService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('queries both civil dates and UTC boundaries for the chosen household', () => {
    service.list(household, range).subscribe(events => expect(events).toEqual([]));
    const request = http.expectOne(req => req.url === base);
    expect(request.request.method).toBe('GET');
    for (const [key, value] of Object.entries(range)) {
      expect(request.request.params.get(key)).toBe(value);
    }
    expect(request.request.params.get('deleted')).toBe('false');
    request.flush([]);
  });

  it('can explicitly retrieve the recovery list', () => {
    service.list(household, range, true).subscribe();
    const request = http.expectOne(req => req.url === base);
    expect(request.request.params.get('deleted')).toBe('true');
    request.flush([]);
  });

  it('retrieves one event with encoded identifiers', () => {
    service.get(household, 'example event').subscribe();
    const request = http.expectOne(base + '/example%20event');
    expect(request.request.method).toBe('GET');
    request.flush({});
  });

  it('refreshes CSRF before a create and preserves the date-only fields', () => {
    service.create(household, body).subscribe();
    http.expectNone(base);
    http.expectOne('/api/auth/csrf').flush(null);
    const request = http.expectOne(base);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual(body);
    request.flush({});
  });

  it('sends an edit with the expected revision after CSRF refresh', () => {
    const edit: CalendarEventRequest = { ...body, color: 'rose', visibility: 'shared', expectedRevision: 2 };
    const url = base + '/example%20event';
    service.edit(household, 'example event', edit).subscribe();
    http.expectNone(url);
    http.expectOne('/api/auth/csrf').flush(null);
    const request = http.expectOne(url);
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toEqual(edit);
    request.flush({});
  });

  it('sends explicit deletion and restoration with the expected revision', () => {
    const url = base + '/example%20event';
    service.delete(household, 'example event', 3).subscribe();
    http.expectNone(url + '/delete');
    http.expectOne('/api/auth/csrf').flush(null);
    const deletion = http.expectOne(url + '/delete');
    expect(deletion.request.method).toBe('POST');
    expect(deletion.request.body).toEqual({ expectedRevision: 3 });
    deletion.flush({});
    service.restore(household, 'example event', 4).subscribe();
    http.expectNone(url + '/restore');
    http.expectOne('/api/auth/csrf').flush(null);
    const restore = http.expectOne(url + '/restore');
    expect(restore.request.method).toBe('POST');
    expect(restore.request.body).toEqual({ expectedRevision: 4 });
    restore.flush({});
  });

  it('does not mutate an event after a failed CSRF refresh', () => {
    service.create(household, body).subscribe({ error: error => expect(error.status).toBe(403) });
    http.expectOne('/api/auth/csrf').flush(null, { status: 403, statusText: 'Forbidden' });
    http.expectNone(base);
  });
});
