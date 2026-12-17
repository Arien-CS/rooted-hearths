import { Component, inject, signal } from '@angular/core';

import {
  FormBuilder,
  ReactiveFormsModule,
  Validators
} from '@angular/forms';

import { Router } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/services/auth.service';

@Component({
  selector: 'app-login',
  imports: [ReactiveFormsModule],
  templateUrl: './login.html'
})
export class Login {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly formBuilder = inject(FormBuilder);

  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected readonly form = this.formBuilder.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    password: ['', [Validators.required]]
  });

  protected submit(): void {
    if (this.form.invalid || this.busy()) {
      this.form.markAllAsTouched();
      return;
    }

    const { email, password } = this.form.getRawValue();

    this.busy.set(true);
    this.error.set('');

    this.auth.login(email, password).pipe(
      finalize(() => this.busy.set(false))
    ).subscribe({
      next: () => {
        this.form.controls.password.reset();
        void this.router.navigateByUrl('/dashboard');
      },

      error: (error: HttpErrorResponse) => {
        this.form.controls.password.reset();

        if (error.status === 409) {
          void this.router.navigateByUrl('/dashboard');
        } else if (error.status === 401) {
          this.error.set(
            'Unable to sign in. Check your credentials or try again later.'
          );
        } else if (error.status === 429) {
          this.error.set(
            'Too many attempts. Please try again later.'
          );
        } else {
          this.error.set(
            'Unable to connect. Please try again.'
          );
        }
      }
    });
  }
}