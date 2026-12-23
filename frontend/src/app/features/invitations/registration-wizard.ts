import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, inject, input, output, signal } from '@angular/core';
import { FormBuilder, FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable, finalize, switchMap, tap } from 'rxjs';
import { isInvitationToken } from '../../core/services/invitation-link';
import {
  RegistrationChallenge, RegistrationService, RegistrationStatus, VerificationChannel
} from '../../core/services/registration.service';

@Component({
  selector: 'app-registration-wizard',
  imports: [ReactiveFormsModule, DatePipe],
  templateUrl: './registration-wizard.html',
  styleUrl: './registration-wizard.scss'
})
export class RegistrationWizard implements OnInit {
  readonly invitationToken = input<string | null>(null);
  readonly back = output<void>();
  readonly activated = output<void>();

  private readonly registration = inject(RegistrationService);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly status = signal<RegistrationStatus | null>(null);
  protected readonly mode = signal<'checking' | 'start' | 'verify' | 'retry' | 'unavailable'>('checking');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly challenge = signal<(RegistrationChallenge & { channel: VerificationChannel }) | null>(null);
  protected readonly channels: readonly VerificationChannel[] = ['Email', 'Phone'];
  protected readonly details = inject(FormBuilder).nonNullable.group({
    displayName: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', [Validators.required, Validators.email, Validators.maxLength(256)]],
    phoneNumber: ['', [Validators.required, Validators.pattern(/^\+[1-9][0-9]{1,14}$/)]]
  });
  protected readonly code = new FormControl('', { nonNullable: true });
  protected readonly password = new FormControl('', {
    nonNullable: true, validators: [Validators.required, Validators.minLength(15), Validators.maxLength(128)]
  });
  protected readonly repeatPassword = new FormControl('', { nonNullable: true });

  ngOnInit(): void {
    this.refresh();
  }

  protected refresh(): void {
    if (this.busy()) return;
    this.mode.set('checking');
    this.status.set(null);
    this.clearChallenge();
    this.clearPasswords();
    this.run(this.registration.session(), status => this.showStatus(status), error => {
      if (error.status === 401) {
        this.mode.set('start');
      } else {
        this.mode.set(error.status === 503 ? 'unavailable' : 'retry');
        this.showError(error);
      }
    });
  }

  protected start(): void {
    const token = this.invitationToken();
    const details = this.details.getRawValue();
    if (this.busy() || this.mode() !== 'start' || !token || !isInvitationToken(token)
      || this.details.invalid || !details.displayName.trim()) {
      this.details.markAllAsTouched();
      return;
    }
    this.run(this.registration.start({
      invitationToken: token, displayName: details.displayName.trim(),
      email: details.email.trim(), phoneNumber: details.phoneNumber
    }), status => {
      this.details.reset();
      this.showStatus(status);
    }, error => {
      this.showError(error, 'Unable to begin registration. Check the invitation and contact details, or sign in if you already have an account.');
      if (error.status === 409 || error.status === 503 || error.status === 0 || error.status >= 500) {
        this.mode.set(error.status === 503 ? 'unavailable' : 'retry');
      }
    });
  }

  protected confirmed(channel: VerificationChannel): boolean {
    return channel === 'Email' ? !!this.status()?.emailConfirmed : !!this.status()?.phoneConfirmed;
  }

  protected issue(channel: VerificationChannel): void {
    if (this.busy() || this.mode() !== 'verify' || this.confirmed(channel)) return;
    this.clearChallenge();
    this.run(this.registration.issue(channel), result => {
      this.challenge.set({ ...result, channel });
      this.notice.set('Verification sent. Enter the code from your message.');
    });
  }

  protected confirm(): void {
    const challenge = this.challenge();
    const code = this.code.value;
    if (this.busy() || !challenge || this.mode() !== 'verify' || !code || code.length > 4096
      || (challenge.channel === 'Phone' && !/^[0-9]{6}$/.test(code))) return;
    this.code.reset();
    // Refresh authoritative contact flags after confirmation, rather than assuming readiness.
    this.run(this.registration.confirm(challenge.challengeId, code).pipe(
      tap(() => {
        this.clearChallenge();
        this.status.set(null);
        this.mode.set('retry');
      }),
      switchMap(() => this.registration.session())
    ), status => {
      this.showStatus(status);
      this.notice.set('Contact verified.');
    }, error => this.showError(error, 'Unable to confirm verification. Check the code or request a new one.'));
  }

  protected activate(): void {
    const status = this.status();
    const password = this.password.value;
    if (this.busy() || this.mode() !== 'verify' || !status?.emailConfirmed || !status.phoneConfirmed
      || this.password.invalid || password !== this.repeatPassword.value) return;
    this.clearPasswords();
    this.run(this.registration.activate(password), () => {
      this.status.set(null);
      this.clearChallenge();
      this.activated.emit();
    }, error => {
      this.showError(error, 'Unable to activate the account. Check the password requirements or refresh registration status.');
      if (error.status === 409 || error.status === 0 || error.status >= 500) {
        this.status.set(null);
        this.mode.set(error.status === 503 ? 'unavailable' : 'retry');
      }
    });
  }

  protected exit(): void {
    if (this.busy()) return;
    this.details.reset();
    this.clearChallenge();
    this.clearPasswords();
    this.back.emit();
  }

  private showStatus(status: RegistrationStatus): void {
    this.status.set(status);
    this.mode.set('verify');
  }

  private clearChallenge(): void {
    this.challenge.set(null);
    this.code.reset();
  }

  private clearPasswords(): void {
    this.password.reset();
    this.repeatPassword.reset();
  }

  private run<T>(request: Observable<T>, success: (value: T) => void,
    onError: (error: HttpErrorResponse) => void = error => this.showError(error)): void {
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    request.pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false))
    ).subscribe({ next: success, error: onError });
  }

  private showError(error: HttpErrorResponse, fallback = 'Unable to complete verification. Please try again.'): void {
    if (error.status === 401 || error.status === 409) {
      this.status.set(null);
      this.clearChallenge();
      this.clearPasswords();
      this.mode.set('retry');
      this.error.set(error.status === 401
        ? 'Registration is no longer available. Check its status, or sign in if you already activated your account.'
        : 'Registration state changed. Check its status before continuing.');
    } else if (error.status === 503) {
      this.status.set(null);
      this.clearChallenge();
      this.clearPasswords();
      this.mode.set('unavailable');
      this.error.set('Registration or verification delivery is currently unavailable. Try again later.');
    } else if (error.status === 429) {
      this.error.set('Too many requests. Wait before trying again.');
    } else {
      this.error.set(fallback);
    }
  }
}
