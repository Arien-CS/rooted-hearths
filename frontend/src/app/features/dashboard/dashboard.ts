import { Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/services/auth.service';

@Component({
  selector: 'app-dashboard',

  template: `
    <section class="rh-card">
      <h2>Your home</h2>

      <p>You're signed in to Rooted Hearths.</p>

      @if (error()) {
        <p class="field-error" role="alert">
          {{ error() }}
        </p>
      }

      <button
        (click)="logout()"
        [disabled]="busy()">

        {{ busy() ? 'Signing out...' : 'Sign out' }}

      </button>
    </section>
  `
})
export class Dashboard {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected logout(): void {
    if (this.busy()) {
      return;
    }

    this.busy.set(true);
    this.error.set('');

    this.auth.logout().pipe(
      finalize(() => this.busy.set(false))
    ).subscribe({
      next: () => {
        void this.router.navigateByUrl('/login');
      },

      error: response => {
        if (response.status === 401) {
          void this.router.navigateByUrl('/login');
        } else {
          this.error.set('Unable to sign out. Please try again.');
        }
      }
    });
  }
}
