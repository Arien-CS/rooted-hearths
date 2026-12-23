import {
  Component, DestroyRef, ElementRef, OnInit, computed, inject, input,
  output, signal, viewChild
} from '@angular/core';
import { DatePipe, DOCUMENT } from '@angular/common';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize } from 'rxjs';
import { buildInvitationLink } from '../../core/services/invitation-link';
import {
  CreatedInvitation, FormerHouseholdMemberSummary, HouseholdInvitationService, HouseholdInvitationSummary
} from '../../core/services/household-invitation.service';

@Component({
  selector: 'app-household-invitations',
  imports: [ReactiveFormsModule, DatePipe],
  templateUrl: './household-invitations.html',
  styleUrl: './household-invitations.scss'
})
export class HouseholdInvitations implements OnInit {
  readonly householdId = input.required<string>();
  readonly disabled = input(false);
  readonly mutationBusy = output<boolean>();

  private readonly service = inject(HouseholdInvitationService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly document = inject(DOCUMENT);
  private readonly linkInput = viewChild<ElementRef<HTMLInputElement>>('invitationLink');
  private readonly tokenInput = viewChild<ElementRef<HTMLInputElement>>('invitationToken');

  protected readonly invitations = signal<HouseholdInvitationSummary[]>([]);
  protected readonly created = signal<CreatedInvitation | null>(null);
  protected readonly inviteLink = computed(() => {
    const result = this.created();
    return result ? buildInvitationLink(result.token, this.document.baseURI) : '';
  });
  protected readonly loading = signal(false);
  protected readonly creating = signal(false);
  protected readonly revokingId = signal<string | null>(null);
  protected readonly confirmingId = signal<string | null>(null);
  protected readonly error = signal('');
  protected readonly listFailed = signal(false);
  protected readonly accessDenied = signal(false);
  protected readonly notice = signal('');
  protected readonly copyStatus = signal('');
  protected readonly formerOpen = signal(false);
  protected readonly formerLoading = signal(false);
  protected readonly formerFailed = signal(false);
  protected readonly formerMembers = signal<FormerHouseholdMemberSummary[]>([]);
  protected readonly selectedFormer = signal<FormerHouseholdMemberSummary | null>(null);

  protected readonly busy = computed(() =>
    this.disabled() || this.loading() || this.formerLoading() || this.creating() || this.revokingId() !== null
  );

  protected readonly email = new FormControl('', {
    nonNullable: true,
    validators: [Validators.email, Validators.maxLength(256)]
  });

  protected readonly phone = new FormControl('', {
    nonNullable: true,
    validators: [Validators.pattern(/^\+[1-9][0-9]{1,14}$/)]
  });

  protected readonly lifetime = new FormControl(48, {
    nonNullable: true,
    validators: [Validators.required, Validators.min(1), Validators.max(168)]
  });

  ngOnInit(): void {
    this.destroyRef.onDestroy(() => this.discardCode());
    this.load();
  }

  protected validRequest(): boolean {
    return (this.email.value.trim().length > 0 || this.phone.value.trim().length > 0)
      && this.email.valid && this.phone.valid && this.validLifetime();
  }

  protected validLifetime(): boolean {
    return this.lifetime.valid && Number.isInteger(this.lifetime.value);
  }

  protected load(): void {
    if (this.busy() || this.accessDenied()) {
      return;
    }
    this.loading.set(true);
    this.listFailed.set(false);
    this.error.set('');
    this.confirmingId.set(null);

    this.service.list(this.householdId()).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.loading.set(false))
    ).subscribe({
      next: invitations => {
        this.invitations.set(invitations);
        const activeCode = this.created();
        if (activeCode && !invitations.some(item =>
          item.id === activeCode.invitation.id && this.status(item) === 'Pending'
        )) {
          this.discardCode();
        }
      },
      error: (error: HttpErrorResponse) => {
        this.invitations.set([]);
        this.listFailed.set(true);
        this.handleError(error, 'Unable to load invitations. Please try again.');
      }
    });
  }

  protected toggleFormerMembers(): void {
    if (this.busy() || this.accessDenied() || this.created()) {
      return;
    }
    if (this.formerOpen()) {
      this.cancelReinstatement();
      this.formerOpen.set(false);
      this.formerMembers.set([]);
      this.formerFailed.set(false);
    } else {
      this.formerOpen.set(true);
      this.loadFormerMembers();
    }
  }

  protected loadFormerMembers(): void {
    if (this.busy() || this.accessDenied() || !this.formerOpen() || this.created()) {
      return;
    }
    this.cancelReinstatement();
    this.formerMembers.set([]);
    this.formerFailed.set(false);
    this.formerLoading.set(true);
    this.error.set('');
    this.service.listFormerMembers(this.householdId()).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.formerLoading.set(false))
    ).subscribe({
      next: members => this.formerMembers.set(members),
      error: (error: HttpErrorResponse) => {
        this.formerFailed.set(true);
        this.handleError(error, 'Unable to load former members. Please try again.');
      }
    });
  }

  protected beginReinstatement(member: FormerHouseholdMemberSummary): void {
    if (this.busy() || this.accessDenied() || this.listFailed() || this.created()
        || !this.formerOpen() || this.formerFailed()
        || !this.formerMembers().some(item => item.userId === member.userId)) {
      return;
    }
    this.email.reset();
    this.phone.reset();
    this.lifetime.reset();
    this.selectedFormer.set(member);
    this.error.set('');
    this.notice.set('');
    this.confirmingId.set(null);
  }

  protected cancelReinstatement(): void {
    if (this.selectedFormer()) {
      this.selectedFormer.set(null);
      this.email.reset();
      this.phone.reset();
      this.lifetime.reset();
    }
  }

  protected create(): void {
    if (this.busy() || this.accessDenied() || this.listFailed() || this.created()
        || !this.validRequest()) {
      return;
    }

    const target = this.selectedFormer();
    if (target && (!this.formerOpen() || this.formerFailed()
        || !this.formerMembers().some(item => item.userId === target.userId))) {
      return;
    }

    this.creating.set(true);
    this.mutationBusy.emit(true);
    this.error.set('');
    this.notice.set('');
    this.confirmingId.set(null);

    const request = {
      email: this.email.value.trim() || null,
      phoneNumber: this.phone.value.trim() || null,
      lifetimeHours: this.lifetime.value
    };
    const operation = target
      ? this.service.createReinstatement(this.householdId(), target.userId, request)
      : this.service.create(this.householdId(), request);

    operation.pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => {
        this.creating.set(false);
        if (!this.destroyRef.destroyed) {
          this.mutationBusy.emit(false);
        }
      })
    ).subscribe({
      next: result => {
        this.invitations.update(items => [
          result.invitation, ...items.filter(item => item.id !== result.invitation.id)
        ]);
        this.created.set(result);
        this.copyStatus.set('');
        this.cancelReinstatement();
        this.email.reset();
        this.phone.reset();
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 0 || error.status >= 500) {
          this.listFailed.set(true);
        }
        if (target && error.status === 400) {
          this.error.set('Unable to invite this former member back. Check their verified contact details and try again.');
        } else {
          this.handleError(error, 'Unable to create invitation. Refresh the list before retrying.');
        }
      }
    });
  }

  protected status(invitation: HouseholdInvitationSummary): HouseholdInvitationSummary['status'] {
    return invitation.status === 'Pending' && Date.parse(invitation.expiresAtUtc) <= Date.now()
      ? 'Expired' : invitation.status;
  }

  protected beginRevoke(invitation: HouseholdInvitationSummary): void {
    if (!this.busy() && !this.accessDenied() && this.status(invitation) === 'Pending') {
      this.confirmingId.set(invitation.id);
      this.error.set('');
      this.notice.set('');
    }
  }

  protected cancelRevoke(): void {
    this.confirmingId.set(null);
  }

  protected revoke(invitation: HouseholdInvitationSummary): void {
    if (this.busy() || this.accessDenied() || this.confirmingId() !== invitation.id
        || this.status(invitation) !== 'Pending') {
      return;
    }

    this.revokingId.set(invitation.id);
    this.mutationBusy.emit(true);
    this.error.set('');
    this.notice.set('');
    // The code is no longer safe to share once a revoke has been requested.
    if (this.created()?.invitation.id === invitation.id) {
      this.discardCode();
    }

    this.service.revoke(this.householdId(), invitation.id).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => {
        this.revokingId.set(null);
        if (!this.destroyRef.destroyed) {
          this.mutationBusy.emit(false);
        }
      })
    ).subscribe({
      next: () => {
        this.invitations.update(items => items.map(item =>
          item.id === invitation.id ? { ...item, status: 'Revoked' as const } : item
        ));
        this.confirmingId.set(null);
        this.notice.set('Invitation revoked.');
      },
      error: (error: HttpErrorResponse) => {
        this.confirmingId.set(null);
        this.handleError(error, 'Unable to revoke invitation. Refresh the list and try again.');
      }
    });
  }

  protected copyCode(): Promise<void> {
    return this.copy(false);
  }

  protected copyLink(): Promise<void> {
    return this.copy(true);
  }

  private async copy(link: boolean): Promise<void> {
    const code = this.created();
    if (!code || this.busy()) {
      return;
    }
    if (this.status(code.invitation) !== 'Pending') {
      this.discardCode();
      this.notice.set('This invitation has expired.');
      return;
    }

    try {
      if (!navigator.clipboard?.writeText) {
        throw new Error('Clipboard unavailable');
      }
      await navigator.clipboard.writeText(link ? this.inviteLink() : code.token);
      if (!this.destroyRef.destroyed && this.created() === code) {
        this.copyStatus.set(link ? 'Invitation link copied.' : 'Invitation code copied.');
      }
    } catch {
      if (!this.destroyRef.destroyed && this.created() === code) {
        (link ? this.linkInput() : this.tokenInput())?.nativeElement.select();
        this.copyStatus.set(link ? 'Select and copy the link manually.' : 'Select and copy the code manually.');
      }
    }
  }

  protected discardCode(): void {
    this.created.set(null);
    this.copyStatus.set('');
  }

  private handleError(error: HttpErrorResponse, fallback: string): void {
    if (error.status === 401 || error.status === 403 || error.status === 404) {
      this.discardCode();
      this.invitations.set([]);
      this.cancelReinstatement();
      this.formerMembers.set([]);
      this.formerOpen.set(false);
      this.accessDenied.set(true);
      if (error.status === 401) {
        void this.router.navigateByUrl('/login');
        return;
      }
      this.error.set('You no longer have permission to manage invitations for this household.');
      return;
    }

    if (error.status === 429) {
      this.error.set('Too many requests. Wait a moment and try again.');
    } else if (error.status === 409) {
      this.error.set('This invitation is no longer pending. Refresh the list.');
    } else if (error.status === 400) {
      this.error.set('Check the invitation details and try again.');
    } else {
      this.error.set(fallback);
    }
  }
}
