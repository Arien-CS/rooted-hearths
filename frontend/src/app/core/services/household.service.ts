import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, switchMap } from 'rxjs';
import { AuthService } from './auth.service';

export interface HouseholdSummary {
  id: string;
  name: string;
  role: 'Owner' | 'Administrator' | 'Member';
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
}