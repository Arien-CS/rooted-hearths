import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { finalize, Observable, switchMap, tap } from 'rxjs';
import { HouseholdMemberSummary, HouseholdService, ManageableHouseholdRole } from '../../core/services/household.service';

@Component({
  selector: 'app-household-members',
  imports: [DatePipe],
  templateUrl: './household-members.html',
  styleUrl: './household-members.scss'
})
export class HouseholdMembers implements OnInit {
  readonly householdId = input.required<string>();
  readonly disabled = input(false);
  readonly mutationBusy = output<boolean>();

  private readonly service = inject(HouseholdService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly members = signal<HouseholdMemberSummary[]>([]);
  protected readonly loading = signal(false);
  protected readonly error = signal('');
  protected readonly denied = signal(false);
  protected readonly changing = signal(false);
  protected readonly notice = signal('');
  protected readonly removing = signal(false);
  protected readonly pendingRemoval = signal<{
    userId: string; name: string; expectedRole: ManageableHouseholdRole;
  } | null>(null);
  protected readonly pendingChange = signal<{
    userId: string; name: string; expectedRole: ManageableHouseholdRole; role: ManageableHouseholdRole;
  } | null>(null);

  ngOnInit(): void {
    this.load();
  }

  protected load(): void {
    if (this.loading() || this.changing() || this.denied() || this.disabled()) return;
    this.pendingChange.set(null);
    this.pendingRemoval.set(null);
    this.notice.set('');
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

  protected canChange(member: HouseholdMemberSummary): boolean {
    return this.members().some(item => item.isCurrentUser && item.role === 'Owner')
      && !member.isCurrentUser && (member.role === 'Member' || member.role === 'Administrator');
  }

  protected beginChange(member: HouseholdMemberSummary): void {
    if (this.loading() || this.changing() || this.disabled() || !this.canChange(member)
      || this.pendingChange() || this.pendingRemoval() || member.role === 'Owner') return;
    this.error.set('');
    this.notice.set('');
    this.pendingChange.set({
      userId: member.userId, name: member.displayName || 'Household member',
      expectedRole: member.role, role: member.role === 'Member' ? 'Administrator' : 'Member'
    });
  }

  protected cancelChange(): void {
    if (!this.changing()) this.pendingChange.set(null);
  }

  protected confirmChange(): void {
    const change = this.pendingChange();
    const target = this.members().find(member => member.userId === change?.userId);
    if (!change || !target || !this.canChange(target) || target.role !== change.expectedRole
      || this.loading() || this.changing() || this.disabled() || this.pendingRemoval()) return;

    this.performMutation('role', () => this.service.changeMemberRole(
      this.householdId(), change.userId, change.expectedRole, change.role));
  }

  protected canRemove(member: HouseholdMemberSummary): boolean {
    const caller = this.members().find(item => item.isCurrentUser);
    return !member.isCurrentUser
      && ((caller?.role === 'Owner'
        && (member.role === 'Member' || member.role === 'Administrator'))
        || (caller?.role === 'Administrator' && member.role === 'Member'));
  }

  protected beginRemoval(member: HouseholdMemberSummary): void {
    if (this.loading() || this.changing() || this.disabled() || this.pendingChange()
      || this.pendingRemoval() || !this.canRemove(member) || member.role === 'Owner') return;
    this.notice.set('');
    this.error.set('');
    this.pendingRemoval.set({
      userId: member.userId, name: member.displayName || 'Household member',
      expectedRole: member.role
    });
  }

  protected cancelRemoval(): void {
    if (!this.changing()) this.pendingRemoval.set(null);
  }

  protected confirmRemoval(): void {
    const removal = this.pendingRemoval();
    const target = this.members().find(member => member.userId === removal?.userId);
    if (!removal || !target || !this.canRemove(target) || target.role !== removal.expectedRole
      || this.loading() || this.changing() || this.disabled() || this.pendingChange()) return;

    this.performMutation('remove', () => this.service.removeMember(
      this.householdId(), removal.userId, removal.expectedRole));
  }

  private performMutation(action: 'role' | 'remove', request: () => Observable<void>): void {
    const isRemoval = action === 'remove';
    this.removing.set(isRemoval);
    this.changing.set(true);
    this.mutationBusy.emit(true);
    this.pendingChange.set(null);
    this.pendingRemoval.set(null);
    this.error.set('');
    this.notice.set('');
    let updated = false;
    request().pipe(
      tap(() => { updated = true; }),
      switchMap(() => this.service.getMembers(this.householdId())),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => {
        this.changing.set(false);
        this.removing.set(false);
        if (!this.destroyRef.destroyed) this.mutationBusy.emit(false);
      })
    ).subscribe({
      next: members => {
        this.members.set(members);
        this.notice.set(isRemoval ? 'Member removed.' : 'Member role updated.');
      },
      error: (error: HttpErrorResponse) => {
        // The server may have committed even if a response or refresh failed.
        // Drop stale permissions and require an authoritative reload.
        this.members.set([]);
        if (error.status === 401) {
          this.denied.set(true);
          void this.router.navigateByUrl('/login');
        } else if (updated) {
          this.error.set(isRemoval
            ? 'Member removed, but the directory could not be refreshed. Refresh before making another change.'
            : 'Role updated, but the directory could not be refreshed. Refresh before making another change.');
        } else if (error.status === 403 || error.status === 404 || error.status === 409) {
          this.error.set(isRemoval
            ? 'The member could not be removed. Refresh to check current membership and permissions.'
            : 'The role could not be changed. Refresh to check current membership and permissions.');
        } else {
          this.error.set(isRemoval
            ? 'Unable to confirm member removal. Refresh before trying again.'
            : 'Unable to confirm the role change. Refresh before trying again.');
        }
      }
    });
  }
}
