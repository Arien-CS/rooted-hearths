import {
  Component,
  DestroyRef,
  computed,
  inject,
  signal
} from '@angular/core';

import {
  FormControl,
  ReactiveFormsModule,
  Validators
} from '@angular/forms';

import { DatePipe } from '@angular/common';
import { Router } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { catchError, finalize, of, switchMap, tap, throwError } from 'rxjs';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';

import { AuthService } from '../../core/services/auth.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';
import { HouseholdMembers } from './household-members';
import { HouseholdInvitations } from './household-invitations';

import {
  HouseholdService,
  HouseholdSummary,
  DeletedHouseholdSummary
} from '../../core/services/household.service';

@Component({
  selector: 'app-household-management',
  imports: [ReactiveFormsModule, DatePipe, HouseholdInvitations, HouseholdMembers],
  templateUrl: './household-management.html',
  styleUrl: './household-management.scss'
})
export class HouseholdManagement {
  private readonly auth = inject(AuthService);
  private readonly householdService = inject(HouseholdService);
  private readonly router = inject(Router);
  private readonly selection = inject(HouseholdSelectionService);
  private readonly destroyRef = inject(DestroyRef);
  private userId: string | null = null;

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

  protected readonly canDelete = computed(() =>
    this.selectedHousehold()?.role === 'Owner'
  );

  protected readonly membersBusy = signal(false);
  protected readonly membersOpen = signal(false);
  protected readonly invitationsOpen = signal(false);
  protected readonly invitationsBusy = signal(false);

  protected readonly recentlyDeletedOpen = signal(false);
  protected readonly deletedHouseholds =
    signal<DeletedHouseholdSummary[]>([]);
  protected readonly loadingDeleted = signal(false);
  protected readonly deletedLoadError = signal('');
  protected readonly confirmingDelete = signal(false);
  protected readonly deleting = signal(false);
  protected readonly restoringId = signal<string | null>(null);
  protected readonly confirmingLeave = signal(false);
  protected readonly leaving = signal(false);
  protected readonly departureRefreshRequired = signal(false);
  protected readonly departureNotice = signal('');

  // Loading and error states
  protected readonly loading = signal(false);
  protected readonly creating = signal(false);
  protected readonly renaming = signal(false);
  protected readonly signingOut = signal(false);
  protected readonly error = signal('');

  protected readonly busy = computed(() =>
    this.loading() || this.loadingDeleted() || this.creating()
    || this.renaming() || this.deleting() || this.restoringId() !== null
    || this.signingOut() || this.invitationsBusy() || this.membersBusy() || this.leaving()
  );

  protected readonly confirmationName = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, Validators.maxLength(120)]
  });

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

  protected backToDashboard(): void {
    if (this.busy()) {
      return;
    }

    void this.router.navigateByUrl('/dashboard');
  }

  // Retrieve accessible households
  protected loadHouseholds(): void {
    this.loading.set(true);
    this.error.set('');

    this.auth.getSession().pipe(
      switchMap(session => {
        if (this.userId !== session.userId) {
          this.closeInvitations();
          this.membersOpen.set(false);
          this.membersBusy.set(false);
          this.selectedId.set(null);
        }
        this.userId = session.userId;

        return this.householdService.getHouseholds();
      }),
      finalize(() => this.loading.set(false))
    ).subscribe({
      next: households => {
        this.departureRefreshRequired.set(false);
        this.households.set(households);

        // A remembered ID is only a hint: the API list is authoritative.
        const remembered = this.userId
          ? this.selection.getSelection(this.userId)
          : null;
        const preferredId = this.selectedId() ?? remembered;
        const preferred = households.find(household =>
          household.id === preferredId
        );
        const next = preferred ?? households[0];

        if (next) {
          this.selectHousehold(next.id);
        } else {
          this.clearSelection();
        }
      },

      error: error => this.handleError(error)
    });
  }

  // Create a household
  protected createHousehold(): void {
    const name = this.name.value.trim();

    if (!name || this.name.invalid || this.busy() || this.departureRefreshRequired()) {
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
        || this.busy()) {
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
    const household = this.households().find(item => item.id === id);
    if (!household) {
      return;
    }

    if (this.selectedId() !== household.id) {
      this.closeInvitations();
      this.membersOpen.set(false);
      this.membersBusy.set(false);
    }
    this.selectedId.set(household.id);
    this.cancelDelete();
    this.cancelLeave();
    this.renameName.reset(household.name);

    if (this.userId) {
      this.selection.saveSelection(this.userId, household.id);
    }
  }

  private clearSelection(): void {
    this.closeInvitations();
    this.membersOpen.set(false);
    this.membersBusy.set(false);
    this.selectedId.set(null);
    this.renameName.reset();
    this.cancelDelete();
    this.cancelLeave();

    if (this.userId) {
      this.selection.clearSelection(this.userId);
    }
  }

  protected toggleMembers(): void {
    if (this.busy() || !this.selectedHousehold()) return;
    this.membersOpen.update(open => !open);
  }

  protected toggleInvitations(): void {
    if (!this.canRename() || this.busy()) {
      return;
    }
    if (this.invitationsOpen()) {
      this.closeInvitations();
    } else {
      this.invitationsOpen.set(true);
    }
  }

  private closeInvitations(): void {
    this.invitationsOpen.set(false);
    this.invitationsBusy.set(false);
  }

  protected toggleRecentlyDeleted(): void {
    if (this.busy()) {
      return;
    }

    this.recentlyDeletedOpen.update(open => !open);

    if (this.recentlyDeletedOpen()) {
      this.error.set('');
      this.loadDeletedHouseholds();
    }
  }

  protected loadDeletedHouseholds(): void {
    if (this.loadingDeleted()) {
      return;
    }

    this.loadingDeleted.set(true);
    this.deletedLoadError.set('');
    this.householdService.getDeletedHouseholds().pipe(
      finalize(() => this.loadingDeleted.set(false))
    ).subscribe({
      next: households => this.deletedHouseholds.set(households),
      error: (error: HttpErrorResponse) => {
        this.deletedHouseholds.set([]);

        if (error.status === 401) {
          this.handleError(error);
          return;
        }

        this.deletedLoadError.set(
          'Unable to load recently deleted households. Please try again.'
        );
      }
    });
  }

  protected beginDelete(): void {
    if (!this.canDelete() || this.busy()) {
      return;
    }

    this.error.set('');
    this.cancelLeave();
    this.confirmationName.reset();
    this.confirmingDelete.set(true);
  }

  protected cancelDelete(): void {
    this.confirmingDelete.set(false);
    this.confirmationName.reset();
  }

  protected deleteHousehold(): void {
    const household = this.selectedHousehold();

    if (!household || !this.canDelete() || this.busy()
        || !this.confirmingDelete()
        || this.confirmationName.invalid
        || this.confirmationName.value !== household.name) {
      this.confirmationName.markAsTouched();
      return;
    }

    this.deleting.set(true);
    this.error.set('');

    this.householdService.deleteHousehold(
      household.id, this.confirmationName.value
    ).pipe(
      finalize(() => this.deleting.set(false))
    ).subscribe({
      next: () => {
        this.households.update(items =>
          items.filter(item => item.id !== household.id)
        );
        this.cancelDelete();

        if (this.selectedId() === household.id) {
          const next = this.households()[0];
          if (next) {
            this.selectHousehold(next.id);
          } else {
            this.clearSelection();
          }
        }

        this.recentlyDeletedOpen.set(true);
        this.loadDeletedHouseholds();
      },
      error: error => {
        if (error.status === 400) {
          this.error.set('The household name could not be confirmed. Refresh and try again.');
        } else {
          this.handleError(error);
        }
      }
    });
  }

  protected beginLeave(): void {
    if (this.busy() || !this.selectedHousehold() || this.departureRefreshRequired()) return;
    this.cancelDelete();
    this.error.set('');
    this.departureNotice.set('');
    this.confirmingLeave.set(true);
  }

  protected cancelLeave(): void {
    this.confirmingLeave.set(false);
  }

  protected leaveHousehold(): void {
    const household = this.selectedHousehold();
    if (!household || !this.confirmingLeave() || this.busy() || this.departureRefreshRequired()) return;

    this.leaving.set(true);
    this.cancelLeave();
    this.error.set('');
    this.departureNotice.set('');
    let departed = false;
    let departureError = '';

    // After a committed or ambiguous departure, discard cached access and
    // re-fetch the authoritative list before presenting any household.
    const discardSelection = () => {
      this.households.set([]);
      this.clearSelection();
      this.recentlyDeletedOpen.set(false);
      this.deletedHouseholds.set([]);
      this.departureRefreshRequired.set(true);
    };

    this.householdService.leaveHousehold(household.id, household.role).pipe(
      tap(() => {
        departed = true;
        discardSelection();
        this.departureNotice.set('You left ' + household.name + '.');
      }),
      catchError((error: HttpErrorResponse) => {
        if (error.status === 401 || error.status === 403) {
          return throwError(() => error);
        }
        departureError = error.status === 409
          ? 'Your membership role changed. Review the refreshed households before trying again.'
          : 'Unable to confirm departure. Review the refreshed households before trying again.';
        discardSelection();
        return of(undefined);
      }),
      switchMap(() => this.householdService.getHouseholds()),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.leaving.set(false))
    ).subscribe({
      next: households => {
        const accessible = departed
          ? households.filter(item => item.id !== household.id) : households;
        this.households.set(accessible);
        const next = accessible.find(item => item.id === household.id) ?? accessible[0];
        if (next) {
          this.selectHousehold(next.id);
        } else {
          this.clearSelection();
        }
        this.departureRefreshRequired.set(false);
        this.error.set(departureError);
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 401) {
          this.households.set([]);
          this.clearSelection();
          void this.router.navigateByUrl('/login');
        } else if (this.departureRefreshRequired()) {
          this.error.set(departed
            ? 'You left the household, but the household list could not be refreshed. Retry loading households.'
            : 'Unable to confirm departure or refresh household access. Retry loading households.');
        } else if (error.status === 403 && error.error?.message === 'The last active owner cannot leave the household.') {
          this.error.set('The last active owner cannot leave. Another active owner is required.');
        } else {
          this.handleError(error);
        }
      }
    });
  }

  protected restoreHousehold(id: string): void {
    if (this.busy()
        || !this.deletedHouseholds().some(item => item.id === id)) {
      return;
    }

    this.restoringId.set(id);
    this.error.set('');

    this.householdService.restoreHousehold(id).pipe(
      finalize(() => this.restoringId.set(null))
    ).subscribe({
      next: restored => {
        this.deletedHouseholds.update(items =>
          items.filter(item => item.id !== restored.id)
        );
        this.households.update(items => [
          ...items.filter(item => item.id !== restored.id),
          restored
        ]);
        this.selectHousehold(restored.id);
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 409) {
          this.error.set('Rename the active household with this name before restoring.');
        } else if (error.status === 410) {
          this.error.set('The 30-day restoration window has expired.');
          this.deletedHouseholds.update(items =>
            items.filter(item => item.id !== id)
          );
        } else {
          this.handleError(error);
        }
      }
    });
  }

  // Sign out the current user
  protected logout(): void {
    if (this.busy()) {
      return;
    }
    this.signingOut.set(true);

    this.auth.logout().pipe(
      finalize(() => this.signingOut.set(false))
    ).subscribe({
      next: () => {
        this.clearSelection();
        this.userId = null;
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