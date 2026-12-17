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

  // Household state
  protected readonly households =
    signal<HouseholdSummary[]>([]);

  protected readonly selectedId =
    signal<string | null>(null);

  protected readonly selectedHousehold = computed(() =>
    this.households().find(
      household => household.id === this.selectedId()
    )
  );

  // Household permissions
  protected readonly canRename = computed(() => {
    const role = this.selectedHousehold()?.role;

    return role === 'Owner' || role === 'Administrator';
  });

  // Loading and error states
  protected readonly loading = signal(false);
  protected readonly creating = signal(false);
  protected readonly renaming = signal(false);
  protected readonly signingOut = signal(false);
  protected readonly error = signal('');

  // Create household form
  protected readonly name = new FormControl('', {
    nonNullable: true,
    validators: [
      Validators.required,
      Validators.maxLength(120)
    ]
  });

  // Rename household form
  protected readonly renameName = new FormControl('', {
    nonNullable: true,
    validators: [
      Validators.required,
      Validators.maxLength(120)
    ]
  });

  constructor() {
    this.loadHouseholds();
  }

  // Retrieve accessible households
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
          if (households.length > 0) {
            this.selectHousehold(households[0].id);
          } else {
            this.selectedId.set(null);
            this.renameName.reset();
          }
        }
      },

      error: error => this.handleError(error)
    });
  }

  // Create a household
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

        this.selectHousehold(household.id);
        this.name.reset();
      },

      error: error => this.handleError(error)
    });
  }

  // Rename the selected household
  protected renameHousehold(): void {
    const household = this.selectedHousehold();
    const name = this.renameName.value.trim();

    if (!household
        || !this.canRename()
        || !name
        || this.renameName.invalid
        || this.renaming()) {
      this.renameName.markAsTouched();
      return;
    }

    if (name === household.name) {
      return;
    }

    this.renaming.set(true);
    this.error.set('');

    this.householdService.renameHousehold(
      household.id,
      name
    ).pipe(
      finalize(() => this.renaming.set(false))
    ).subscribe({
      next: updated => {
        this.households.update(current =>
          current.map(item =>
            item.id === updated.id ? updated : item
          )
        );

        if (this.selectedId() === updated.id) {
          this.renameName.reset(updated.name);
        }
      },

      error: error => this.handleError(error)
    });
  }

  // Switch the selected household
  protected selectHousehold(id: string): void {
    this.selectedId.set(id);

    this.renameName.reset(
      this.selectedHousehold()?.name ?? ''
    );
  }

  // Sign out the current user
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

  // Handle API errors
  private handleError(error: HttpErrorResponse): void {
    if (error.status === 401) {
      void this.router.navigateByUrl('/login');
      return;
    }

    if (error.status === 403) {
      this.error.set(
        'You do not have permission to perform this action.'
      );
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