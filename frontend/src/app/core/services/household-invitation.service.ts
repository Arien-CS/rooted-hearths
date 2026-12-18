import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, switchMap } from 'rxjs';
import { AuthService } from './auth.service';

export interface HouseholdInvitationSummary {
  id: string;
  email: string | null;
  phoneNumber: string | null;
  createdAtUtc: string;
  expiresAtUtc: string;
  status: 'Pending' | 'Accepted' | 'Revoked' | 'Expired';
}

export interface CreateInvitationRequest {
  email: string | null;
  phoneNumber: string | null;
  lifetimeHours: number;
}

export interface CreatedInvitation {
  invitation: HouseholdInvitationSummary;
  token: string;
}

@Injectable({ providedIn: 'root' })
export class HouseholdInvitationService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);

  list(householdId: string): Observable<HouseholdInvitationSummary[]> {
    return this.http.get<HouseholdInvitationSummary[]>(this.url(householdId));
  }

  create(householdId: string, request: CreateInvitationRequest): Observable<CreatedInvitation> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<CreatedInvitation>(this.url(householdId), request))
    );
  }

  revoke(householdId: string, invitationId: string): Observable<void> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<void>(
        `${this.url(householdId)}/${encodeURIComponent(invitationId)}/revoke`, {}
      ))
    );
  }

  private url(householdId: string): string {
    return `/api/households/${encodeURIComponent(householdId)}/invitations`;
  }
}
