import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap } from 'rxjs';
import { AuthService } from './auth.service';

export type VerificationChannel = 'Email' | 'Phone';

export interface RegistrationStatus {
  emailConfirmed: boolean;
  phoneConfirmed: boolean;
  expiresAtUtc: string;
}

export interface RegistrationChallenge {
  challengeId: string;
  expiresAtUtc: string;
}

export interface StartRegistrationRequest {
  invitationToken: string;
  displayName: string;
  email: string;
  phoneNumber: string;
}

@Injectable({ providedIn: 'root' })
export class RegistrationService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly base = '/api/registration';

  session(): Observable<RegistrationStatus> {
    return this.http.get<RegistrationStatus>(this.base + '/session');
  }

  start(request: StartRegistrationRequest): Observable<RegistrationStatus> {
    return this.post<RegistrationStatus>('/start', request);
  }

  issue(channel: VerificationChannel): Observable<RegistrationChallenge> {
    return this.post<RegistrationChallenge>('/verification/issue', { channel });
  }

  confirm(challengeId: string, code: string): Observable<void> {
    return this.post<void>('/verification/confirm', { challengeId, code });
  }

  activate(password: string): Observable<void> {
    return this.post<void>('/activate', { password });
  }

  private post<T>(path: string, body: object): Observable<T> {
    return this.auth.refreshCsrfToken().pipe(
      switchMap(() => this.http.post<T>(this.base + path, body))
    );
  }
}
