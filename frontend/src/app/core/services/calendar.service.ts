import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, switchMap } from 'rxjs';
import { AuthService } from './auth.service';
import type { CalendarColor } from './calendar-colors';
import type { CalendarVisibility } from './calendar-visibility';

export interface CalendarEvent {
  id: string;
  householdId: string;
  title: string;
  description: string | null;
  location: string | null;
  color: CalendarColor;
  visibility: CalendarVisibility;
  isAllDay: boolean;
  startsAtUtc: string | null;
  endsAtUtc: string | null;
  timeZoneId: string | null;
  startDate: string | null;
  endDateExclusive: string | null;
  createdByUserId: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  revision: number;
  deletedAtUtc: string | null;
}

export interface CalendarRange {
  startsAtUtc: string;
  endsAtUtc: string;
  startDate: string;
  endDateExclusive: string;
}

export interface CalendarEventRequest {
  title: string;
  description: string | null;
  location: string | null;
  color: CalendarColor;
  visibility: CalendarVisibility;
  isAllDay: boolean;
  startsAtUtc: string | null;
  endsAtUtc: string | null;
  timeZoneId: string | null;
  startDate: string | null;
  endDateExclusive: string | null;
  expectedRevision: number | null;
}

@Injectable({ providedIn: 'root' })
export class CalendarService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);

  list(householdId: string, range: CalendarRange, deleted = false): Observable<CalendarEvent[]> {
    const params = new HttpParams()
      .set('startsAtUtc', range.startsAtUtc)
      .set('endsAtUtc', range.endsAtUtc)
      .set('startDate', range.startDate)
      .set('endDateExclusive', range.endDateExclusive)
      .set('deleted', deleted);
    return this.http.get<CalendarEvent[]>(this.url(householdId), { params });
  }

  get(householdId: string, eventId: string): Observable<CalendarEvent> {
    return this.http.get<CalendarEvent>(this.url(householdId, eventId));
  }

  create(householdId: string, request: CalendarEventRequest): Observable<CalendarEvent> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<CalendarEvent>(this.url(householdId), request))
    );
  }

  edit(householdId: string, eventId: string, request: CalendarEventRequest): Observable<CalendarEvent> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.put<CalendarEvent>(this.url(householdId, eventId), request))
    );
  }

  delete(householdId: string, eventId: string, expectedRevision: number): Observable<CalendarEvent> {
    return this.changeDeletion(householdId, eventId, expectedRevision, 'delete');
  }

  restore(householdId: string, eventId: string, expectedRevision: number): Observable<CalendarEvent> {
    return this.changeDeletion(householdId, eventId, expectedRevision, 'restore');
  }

  private changeDeletion(
    householdId: string, eventId: string, expectedRevision: number, action: 'delete' | 'restore'
  ): Observable<CalendarEvent> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<CalendarEvent>(
        `${this.url(householdId, eventId)}/${action}`, { expectedRevision }
      ))
    );
  }

  private url(householdId: string, eventId?: string): string {
    const base = `/api/households/${encodeURIComponent(householdId)}/calendar/events`;
    return eventId === undefined ? base : `${base}/${encodeURIComponent(eventId)}`;
  }
}
