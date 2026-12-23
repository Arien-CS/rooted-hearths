import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, switchMap } from 'rxjs';
import { HouseholdSummary } from './household.service';
import { AuthService } from './auth.service';

export interface HouseholdInvitationSummary {
  id: string;
  email: string | null;
  phoneNumber: string | null;
  createdAtUtc: string;
  expiresAtUtc: string;
  status: 'Pending' | 'Accepted' | 'Revoked' | 'Expired';
  isReinstatement?: boolean;
}

export interface FormerHouseholdMemberSummary {
  userId: string;
  displayName: string;
  previousRole: 'Owner' | 'Administrator' | 'Member';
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

  listFormerMembers(householdId: string): Observable<FormerHouseholdMemberSummary[]> {
    return this.http.get<FormerHouseholdMemberSummary[]>(`${this.url(householdId)}/former-members`);
  }

  createReinstatement(
    householdId: string, userId: string, request: CreateInvitationRequest
  ): Observable<CreatedInvitation> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<CreatedInvitation>(
        `${this.url(householdId)}/reinstate/${encodeURIComponent(userId)}`, request
      ))
    );
  }

  revoke(householdId: string, invitationId: string): Observable<void> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<void>(
        `${this.url(householdId)}/${encodeURIComponent(invitationId)}/revoke`, {}
      ))
    );
  }

  accept(token: string): Observable<HouseholdSummary> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<HouseholdSummary>('/api/household-invitations/accept', { token }))
    );
  }

  private url(householdId: string): string {
    return `/api/households/${encodeURIComponent(householdId)}/invitations`;
  }
}
