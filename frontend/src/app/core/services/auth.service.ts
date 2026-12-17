import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap } from 'rxjs';

export interface AuthSession {
  userId: string;
}

@Injectable({
  providedIn: 'root'
})
export class AuthService {
  private readonly http = inject(HttpClient);

  refreshCsrfToken(): Observable<void> {
    return this.http.get<void>('/api/auth/csrf');
  }

  getSession(): Observable<AuthSession> {
    return this.http.get<AuthSession>('/api/auth/session');
  }

  login(email: string, password: string): Observable<AuthSession> {
    return this.refreshCsrfToken().pipe(
      switchMap(() =>
        this.http.post<void>('/api/auth/login', {
          email,
          password
        })
      ),
      switchMap(() => this.refreshCsrfToken()),
      switchMap(() => this.getSession())
    );
  }

  logout(): Observable<void> {
    return this.refreshCsrfToken().pipe(
      switchMap(() =>
        this.http.post<void>('/api/auth/logout', {})
      )
    );
  }
}