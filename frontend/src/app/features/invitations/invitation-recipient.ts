import { Location } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { FormBuilder, FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subject, catchError, finalize, takeUntil, throwError } from 'rxjs';
import { AuthService, AuthSession } from '../../core/services/auth.service';
import { HouseholdInvitationService } from '../../core/services/household-invitation.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';
import { HouseholdSummary } from '../../core/services/household.service';
import { RegistrationWizard } from './registration-wizard';
import { isInvitationToken, parseInvitationFragment } from '../../core/services/invitation-link';

@Component({
  selector: 'app-invitation-recipient',
  imports: [ReactiveFormsModule, RegistrationWizard],
  templateUrl: './invitation-recipient.html',
  styleUrl: './invitation-recipient.scss'
})
export class InvitationRecipient implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly invitations = inject(HouseholdInvitationService);
  private readonly selection = inject(HouseholdSelectionService);
  private readonly route = inject(ActivatedRoute);
  private readonly location = inject(Location);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly resetRequests = new Subject<void>();

  protected readonly registering = signal(false);
  protected readonly registrationNotice = signal('');
  protected readonly token = signal<string | null>(null);
  protected readonly session = signal<AuthSession | null>(null);
  protected readonly accepted = signal<HouseholdSummary | null>(null);
  protected readonly busy = signal(false);
  protected readonly sessionFailed = signal(false);
  protected readonly error = signal('');
  protected readonly code = new FormControl('', { nonNullable: true });
  protected readonly loginForm = inject(FormBuilder).nonNullable.group({
    email: ['', [Validators.required, Validators.email, Validators.maxLength(256)]],
    password: ['', [Validators.required, Validators.maxLength(128)]]
  });

  ngOnInit(): void {
    let first = true;
    this.route.fragment.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(fragment => {
      if (!first && fragment === null) return;
      first = false;
      this.resetRequests.next();
      this.accepted.set(null);
      this.registering.set(false);
      this.registrationNotice.set('');
      this.code.reset();
      this.error.set('');
      this.token.set(fragment === null ? null : parseInvitationFragment(fragment));
      if (fragment !== null) {
        // Never send or retain the raw secret in a request URL or browser history entry.
        this.location.replaceState('/invite', '', this.location.getState());
        if (!this.token()) this.error.set('Invalid invitation link. Enter the code or request a new link.');
      }
      this.checkSession();
    });
  }

  protected checkSession(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.sessionFailed.set(false);
    this.session.set(null);
    this.auth.getSession().pipe(
      takeUntil(this.resetRequests), takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false))
    ).subscribe({
      next: session => this.session.set(session),
      error: (error: HttpErrorResponse) => {
        if (error.status !== 401) this.sessionFailed.set(true);
      }
    });
  }

  protected useCode(): void {
    if (this.busy()) return;
    const value = this.code.value.trim();
    if (!isInvitationToken(value)) {
      this.error.set('Enter a valid invitation code.');
      return;
    }
    this.token.set(value);
    this.code.reset();
    this.error.set('');
  }

  protected login(): void {
    if (this.busy() || this.loginForm.invalid || this.session() || !this.token()) return;
    this.busy.set(true);
    this.error.set('');
    const { email, password } = this.loginForm.getRawValue();
    this.auth.login(email, password).pipe(
      catchError((error: HttpErrorResponse) => error.status === 409
        ? this.auth.getSession() : throwError(() => error)),
      takeUntil(this.resetRequests), takeUntilDestroyed(this.destroyRef),
      finalize(() => {
        this.loginForm.controls.password.reset();
        this.busy.set(false);
      })
    ).subscribe({
      next: session => this.session.set(session),
      error: (error: HttpErrorResponse) => {
        this.error.set(error.status === 429
          ? 'Too many attempts. Please try again later.'
          : 'Unable to sign in. Check your credentials or try again later.');
      }
    });
  }

  protected accept(): void {
    const token = this.token();
    const session = this.session();
    if (this.busy() || !token || !session || this.accepted()) return;
    this.busy.set(true);
    this.error.set('');
    this.invitations.accept(token).pipe(
      takeUntil(this.resetRequests), takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false))
    ).subscribe({
      next: household => {
        this.token.set(null);
        this.code.reset();
        this.selection.saveSelection(session.userId, household.id);
        this.accepted.set(household);
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 401) {
          this.session.set(null);
          this.error.set('Your session expired. Sign in again to continue.');
        } else if (error.status === 404) {
          this.error.set('This invitation is unavailable. Check that your account has the verified contacts required by the invitation.');
        } else if (error.status === 409) {
          if (error.error === 'Membership already exists.') {
            this.error.set('You already have or previously had a membership in this household. If you no longer have access, ask the inviter for a new reinstatement invitation.');
          } else if (error.error === 'You already belong to a household with this name.') {
            this.error.set('You already belong to a household with this name. Ask the inviter to use a different name.');
          } else {
            this.error.set('This invitation conflicts with an existing household membership. Contact the inviter.');
          }
        } else if (error.status === 429) {
          this.error.set('Too many requests. Please try again later.');
        } else {
          this.error.set('Unable to accept the invitation. Please check your connection and try again.');
        }
      }
    });
  }

  protected signOut(): void {
    const session = this.session();
    if (!session || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.auth.logout().pipe(
      takeUntil(this.resetRequests), takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false))
    ).subscribe({
      next: () => {
        this.selection.clearSelection(session.userId);
        this.session.set(null);
      },
      error: () => this.error.set('Unable to sign out. Please try again.')
    });
  }

  protected openRegistration(): void {
    if (this.busy() || this.session() || this.sessionFailed()) return;
    this.loginForm.reset();
    this.error.set('');
    this.registrationNotice.set('');
    this.registering.set(true);
  }

  protected closeRegistration(): void {
    this.registering.set(false);
    this.checkSession();
  }

  protected accountActivated(): void {
    this.registering.set(false);
    this.registrationNotice.set(this.token()
      ? 'Account activated. Sign in, then accept the invitation.'
      : 'Account activated. Reopen your original invitation link or enter its code to sign in and join.');
    this.checkSession();
  }

  protected leave(): void {
    if (this.busy()) return;
    this.token.set(null);
    this.code.reset();
    void this.router.navigateByUrl(this.session() ? '/dashboard' : '/login');
  }
}
