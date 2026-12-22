import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, switchMap } from 'rxjs';
import { AuthService } from './auth.service';

export interface HouseholdSummary {
  id: string;
  name: string;
  role: 'Owner' | 'Administrator' | 'Member';
}

export type ManageableHouseholdRole = 'Member' | 'Administrator';

export interface HouseholdMemberSummary {
  userId: string;
  displayName: string;
  role: HouseholdSummary['role'];
  joinedAtUtc: string;
  isCurrentUser: boolean;
}

export interface DeletedHouseholdSummary {
  id: string;
  name: string;
  deletedAtUtc: string;
  restoreUntilUtc: string;
}

@Injectable({
  providedIn: 'root'
})
export class HouseholdService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);

  getHouseholds(): Observable<HouseholdSummary[]> {
    return this.http.get<HouseholdSummary[]>(
      '/api/households'
    );
  }

  getHousehold(id: string): Observable<HouseholdSummary> {
    return this.http.get<HouseholdSummary>(
      `/api/households/${encodeURIComponent(id)}`
    );
  }

  getMembers(householdId: string): Observable<HouseholdMemberSummary[]> {
    return this.http.get<HouseholdMemberSummary[]>(
      `/api/households/${encodeURIComponent(householdId)}/members`
    );
  }

  changeMemberRole(householdId: string, userId: string,
    expectedRole: ManageableHouseholdRole, role: ManageableHouseholdRole): Observable<void> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.patch<void>(
        `/api/households/${encodeURIComponent(householdId)}/members/${encodeURIComponent(userId)}/role`,
        { expectedRole, role }
      ))
    );
  }

  removeMember(householdId: string, userId: string,
    expectedRole: ManageableHouseholdRole): Observable<void> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<void>(
        `/api/households/${encodeURIComponent(householdId)}/members/${encodeURIComponent(userId)}/remove`,
        { expectedRole }
      ))
    );
  }

  leaveHousehold(id: string, expectedRole: HouseholdSummary['role']): Observable<void> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<void>(
        `/api/households/${encodeURIComponent(id)}/leave`,
        { expectedRole }
      ))
    );
  }

  createHousehold(name: string): Observable<HouseholdSummary> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() =>
        this.http.post<HouseholdSummary>(
          '/api/households',
          { name }
        )
      )
    );
  }

  renameHousehold(
    id: string,
    name: string
  ): Observable<HouseholdSummary> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() =>
        this.http.patch<HouseholdSummary>(
          `/api/households/${encodeURIComponent(id)}`,
          { name }
        )
      )
    );
  }

  getDeletedHouseholds(): Observable<DeletedHouseholdSummary[]> {
    return this.http.get<DeletedHouseholdSummary[]>('/api/households/deleted');
  }

  deleteHousehold(id: string, confirmationName: string): Observable<void> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() =>
        this.http.post<void>(
          `/api/households/${encodeURIComponent(id)}/delete`,
          { confirmationName }
        )
      )
    );
  }

  restoreHousehold(id: string): Observable<HouseholdSummary> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() =>
        this.http.post<HouseholdSummary>(
          `/api/households/${encodeURIComponent(id)}/restore`,
          {}
        )
      )
    );
  }
}
