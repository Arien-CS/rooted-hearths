import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { finalize } from 'rxjs';
import { HouseholdMemberSummary, HouseholdService } from '../../core/services/household.service';

@Component({
  selector: 'app-household-members',
  imports: [DatePipe],
  templateUrl: './household-members.html',
  styleUrl: './household-members.scss'
})
export class HouseholdMembers implements OnInit {
  readonly householdId = input.required<string>();
  readonly disabled = input(false);

  private readonly service = inject(HouseholdService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly members = signal<HouseholdMemberSummary[]>([]);
  protected readonly loading = signal(false);
  protected readonly error = signal('');
  protected readonly denied = signal(false);

  ngOnInit(): void {
    this.load();
  }

  protected load(): void {
    if (this.loading() || this.denied() || this.disabled()) return;
    this.loading.set(true);
    this.members.set([]);
    this.error.set('');
    this.service.getMembers(this.householdId()).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.loading.set(false))
    ).subscribe({
      next: members => this.members.set(members),
      error: (error: HttpErrorResponse) => {
        if (error.status === 401) {
          this.denied.set(true);
          void this.router.navigateByUrl('/login');
        } else if (error.status === 403 || error.status === 404) {
          this.denied.set(true);
          this.error.set('This household is no longer accessible.');
        } else {
          this.error.set('Unable to load household members. Please try again.');
        }
      }
    });
  }
}
