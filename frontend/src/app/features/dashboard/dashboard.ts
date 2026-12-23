import {
  Component,
  DestroyRef,
  computed,
  inject,
  signal
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { finalize, switchMap } from 'rxjs';

import { AuthService } from '../../core/services/auth.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';
import {
  HouseholdService,
  HouseholdSummary
} from '../../core/services/household.service';

@Component({
  selector: 'app-dashboard',
  templateUrl: './dashboard.html',
  styleUrl: './dashboard.scss'
})
export class Dashboard {
  private readonly auth = inject(AuthService);
  private readonly householdService = inject(HouseholdService);
  private readonly selection = inject(HouseholdSelectionService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);

  private userId: string | null = null;

  protected readonly households = signal<HouseholdSummary[]>([]);
  protected readonly selectedId = signal<string | null>(null);
  protected readonly selectedHousehold = computed(() =>
    this.households().find(household => household.id === this.selectedId())
  );

  protected readonly loading = signal(false);
  protected readonly loaded = signal(false);
  protected readonly signingOut = signal(false);
  protected readonly error = signal('');
  protected readonly busy = computed(() => this.loading() || this.signingOut());

  constructor() {
    this.loadHouseholds();
  }

  protected loadHouseholds(): void {
    if (this.busy()) {
      return;
    }

    this.loading.set(true);
    this.loaded.set(false);
    this.error.set('');
    this.households.set([]);
    this.selectedId.set(null);
    this.userId = null;

    this.auth.getSession().pipe(
      switchMap(session => {
        this.userId = session.userId;
        return this.householdService.getHouseholds();
      }),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.loading.set(false))
    ).subscribe({
      next: households => {
        this.households.set(households);

        // Remembered IDs are preferences, not evidence of membership.
        const remembered = this.userId
          ? this.selection.getSelection(this.userId)
          : null;
        const preferred = households.find(item => item.id === remembered);
        const household = preferred ?? households[0];

        if (household) {
          this.rememberActiveHousehold(household.id);
        } else if (this.userId) {
          this.selection.clearSelection(this.userId);
        }

        this.loaded.set(true);
      },
      error: error => this.handleError(error)
    });
  }

  private rememberActiveHousehold(id: string): void {
    if (!this.userId || !this.households().some(item => item.id === id)) {
      return;
    }

    this.selectedId.set(id);
    this.selection.saveSelection(this.userId, id);
  }

  protected openCalendar(): void {
    if (!this.busy() && this.loaded() && this.selectedHousehold()) {
      void this.router.navigateByUrl('/calendar');
    }
  }

  protected manageHouseholds(): void {
    if (!this.busy()) {
      void this.router.navigateByUrl('/households');
    }
  }

  protected logout(): void {
    if (this.busy()) {
      return;
    }

    this.signingOut.set(true);
    this.error.set('');

    this.auth.logout().pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.signingOut.set(false))
    ).subscribe({
      next: () => {
        if (this.userId) {
          this.selection.clearSelection(this.userId);
        }

        this.userId = null;
        this.households.set([]);
        this.selectedId.set(null);
        this.loaded.set(false);
        void this.router.navigateByUrl('/login');
      },
      error: error => this.handleError(error)
    });
  }

  private handleError(error: HttpErrorResponse): void {
    if (error.status === 401) {
      this.households.set([]);
      this.selectedId.set(null);
      this.loaded.set(false);
      void this.router.navigateByUrl('/login');
      return;
    }

    this.error.set('Unable to complete the request. Please try again.');
  }
}
