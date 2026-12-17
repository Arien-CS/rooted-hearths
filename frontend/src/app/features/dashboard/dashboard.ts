import {
  Component,
  computed,
  inject,
  signal
} from '@angular/core';

import {
  FormControl,
  ReactiveFormsModule,
  Validators
} from '@angular/forms';

import { Router } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { finalize } from 'rxjs';

import { AuthService } from '../../core/services/auth.service';

import {
  HouseholdService,
  HouseholdSummary
} from '../../core/services/household.service';

@Component({
  selector: 'app-dashboard',
  imports: [ReactiveFormsModule],
  templateUrl: './dashboard.html',
  styleUrl: './dashboard.scss'
})
export class Dashboard {
  private readonly auth = inject(AuthService);
  private readonly householdService = inject(HouseholdService);
  private readonly router = inject(Router);

  protected readonly households =
    signal<HouseholdSummary[]>([]);

  protected readonly selectedId = signal<string | null>(null);

  protected readonly selectedHousehold = computed(() =>
    this.households().find(
      household => household.id === this.selectedId()
    )
  );

  protected readonly loading = signal(false);
  protected readonly creating = signal(false);
  protected readonly signingOut = signal(false);
  protected readonly error = signal('');

  protected readonly name = new FormControl('', {
    nonNullable: true,
    validators: [
      Validators.required,
      Validators.maxLength(120)
    ]
  });

  constructor() {
    this.loadHouseholds();
  }

  protected loadHouseholds(): void {
    this.loading.set(true);
    this.error.set('');

    this.householdService.getHouseholds().pipe(
      finalize(() => this.loading.set(false))
    ).subscribe({
      next: households => {
        this.households.set(households);

        if (!households.some(
          household => household.id === this.selectedId()
        )) {
          this.selectedId.set(households[0]?.id ?? null);
        }
      },

      error: error => this.handleError(error)
    });
  }

  protected createHousehold(): void {
    const name = this.name.value.trim();

    if (!name || this.name.invalid || this.creating()) {
      this.name.markAsTouched();
      return;
    }

    this.creating.set(true);
    this.error.set('');

    this.householdService.createHousehold(name).pipe(
      finalize(() => this.creating.set(false))
    ).subscribe({
      next: household => {
        this.households.update(current => [
          ...current,
          household
        ]);

        this.selectedId.set(household.id);
        this.name.reset();
      },

      error: error => this.handleError(error)
    });
  }

  protected selectHousehold(id: string): void {
    this.selectedId.set(id);
  }

  protected logout(): void {
    this.signingOut.set(true);

    this.auth.logout().pipe(
      finalize(() => this.signingOut.set(false))
    ).subscribe({
      next: () => {
        void this.router.navigateByUrl('/login');
      },

      error: error => this.handleError(error)
    });
  }

  private handleError(error: HttpErrorResponse): void {
  if (error.status === 401) {
    void this.router.navigateByUrl('/login');
    return;
  }

  if (error.status === 409) {
    this.error.set(
      'You already belong to a household with this name.'
    );

    return;
  }

  this.error.set(
    'Unable to complete the request. Please try again.'
  );
}
}