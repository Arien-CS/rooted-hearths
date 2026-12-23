import { Component, DestroyRef, ElementRef, Injector, afterNextRender, computed, inject, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize, switchMap } from 'rxjs';
import { AuthService } from '../../core/services/auth.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';
import { HouseholdService, HouseholdSummary } from '../../core/services/household.service';
import { CalendarEvent, CalendarEventRequest, CalendarService } from '../../core/services/calendar.service';
import { CalendarEventEditor } from './calendar-event-editor';
import { draftFromEvent } from './calendar-event-draft';
import { calendarColor, calendarColorLabel } from '../../core/services/calendar-colors';
import { canViewCalendarEvent, isCalendarVisibility } from '../../core/services/calendar-visibility';
import { canChangeDeletion, confirmsDeletionChange, matchesCalendarView } from './calendar-deletion';
import type { CalendarDeletionAction } from './calendar-deletion';
import {
  eventOrder, eventTimeLabel, localDate, localDateKey, monthStart, periodDays, periodLabel,
  periodRange, shiftPeriod
} from './calendar-dates';
import type { CalendarPeriod, CalendarView } from './calendar-dates';

@Component({
  selector: 'app-calendar-page',
  imports: [CalendarEventEditor, NgTemplateOutlet],
  templateUrl: './calendar-page.html',
  styleUrl: './calendar-page.scss'
})
export class CalendarPage {
  private readonly auth = inject(AuthService);
  private readonly households = inject(HouseholdService);
  private readonly selection = inject(HouseholdSelectionService);
  private readonly calendar = inject(CalendarService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private userId: string | null = null;

  protected readonly household = signal<HouseholdSummary | null>(null);
  protected readonly contextLoading = signal(false);
  protected readonly contextLoaded = signal(false);
  protected readonly loading = signal(false);
  protected readonly loaded = signal(false);
  protected readonly error = signal('');
  protected readonly events = signal<CalendarEvent[]>([]);
  protected readonly selectedDay = signal(localDateKey(new Date()));
  protected readonly zone = signal(Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC');
  protected readonly anchor = computed(() => {
    // Retain the civil date even if the device changes time zones.
    this.zone();
    return localDate(this.selectedDay());
  });
  protected readonly month = computed(() => monthStart(this.anchor()));
  protected readonly view = signal<CalendarView>('month');
  protected readonly recoveryOpen = signal(false);
  protected readonly period = computed<CalendarPeriod>(() => {
    const view = this.view();
    return this.recoveryOpen() || view === 'agenda' ? 'month' : view;
  });
  protected readonly changeTarget = signal<{
    event: CalendarEvent; action: CalendarDeletionAction; occurrenceKey: string
  } | null>(null);
  protected readonly changeError = signal('');
  protected readonly editorDay = signal<string | null>(null);
  protected readonly editingEvent = signal<CalendarEvent | null>(null);
  protected canChangeVisibility(): boolean {
    const event = this.editingEvent();
    return this.userId !== null && (!event || event.createdByUserId === this.userId);
  }
  protected readonly savingEvent = signal(false);
  protected readonly editorError = signal('');
  protected readonly reviewRequired = signal(false);
  protected readonly notice = signal('');
  private attemptedDay: string | null = null;
  protected readonly busy = computed(() => this.contextLoading() || this.loading() || this.savingEvent());
  protected readonly navigationBlocked = computed(() => this.busy() || this.editorDay() !== null || this.changeTarget() !== null);
  protected readonly today = signal(localDateKey(new Date()));
  protected readonly monthLabel = computed(() => periodLabel(this.anchor(), 'month'));
  protected readonly dateLabel = computed(() => periodLabel(this.anchor(), this.period()));
  protected readonly weekdays = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
  protected readonly colorKey = calendarColor;
  protected readonly colorLabel = calendarColorLabel;
  protected readonly days = computed(() => periodDays(this.anchor(), this.period(), this.events()));
  protected readonly leadingBlanks = computed(() => Array.from({ length: this.month().getDay() }));
  protected readonly trailingBlanks = computed(() => Array.from({
    length: (7 - (this.leadingBlanks().length + this.days().length) % 7) % 7
  }));
  protected readonly selected = computed(() =>
    this.days().find(day => day.key === this.selectedDay())
  );
  protected readonly agenda = computed(() => [...this.events()].sort(eventOrder));

  constructor() {
    this.loadContext();
  }

  protected loadContext(): void {
    if (this.navigationBlocked()) return;
    this.contextLoading.set(true);
    this.contextLoaded.set(false);
    this.household.set(null);
    this.events.set([]);
    this.loaded.set(false);
    this.error.set('');
    this.userId = null;

    this.auth.getSession().pipe(
      switchMap(session => {
        this.userId = session.userId;
        return this.households.getHouseholds();
      }),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.contextLoading.set(false))
    ).subscribe({
      next: households => {
        const userId = this.userId;
        if (!userId) {
          this.handleError(new HttpErrorResponse({ status: 401 }));
          return;
        }
        const remembered = this.selection.getSelection(userId);
        const current = households.find(household => household.id === remembered) ?? households[0];
        this.contextLoaded.set(true);
        if (!current) {
          this.selection.clearSelection(userId);
          return;
        }
        this.household.set(current);
        this.selection.saveSelection(userId, current.id);
        this.loadEvents();
      },
      error: error => this.handleError(error)
    });
  }

  // Navigation and refresh are deliberately serialized while a fetch is pending.
  // A failed or denied fetch never leaves old private events on the screen.
  private loadEvents(): void {
    const current = this.household();
    if (!current || this.loading()) return;
    this.loading.set(true);
    this.loaded.set(false);
    this.events.set([]);
    this.error.set('');
    this.zone.set(Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC');
    this.today.set(localDateKey(new Date()));

    const deleted = this.recoveryOpen();
    const range = periodRange(this.anchor(), this.period());
    const request = deleted ? this.calendar.list(current.id, range, true) : this.calendar.list(current.id, range);
    request.pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.loading.set(false))
    ).subscribe({
      next: events => {
        this.events.set(events.filter(event => matchesCalendarView(event, current.id, deleted)
          && canViewCalendarEvent(event, this.userId)));
        this.loaded.set(true);
      },
      error: error => this.handleError(error, true)
    });
  }

  protected refresh(): void {
    if (!this.navigationBlocked()) {
      this.notice.set('');
      this.loadContext();
    }
  }

  protected movePeriod(offset: number): void {
    if (this.navigationBlocked() || !this.household()) return;
    this.notice.set('');
    const next = shiftPeriod(this.anchor(), this.period(), offset);
    this.selectedDay.set(localDateKey(next));
    this.loadEvents();
  }

  protected goToday(): void {
    if (this.navigationBlocked() || !this.household()) return;
    this.notice.set('');
    const now = new Date();
    this.selectedDay.set(localDateKey(now));
    this.loadEvents();
  }

  protected selectDay(key: string): void {
    if (!this.navigationBlocked() && !this.recoveryOpen() && this.days().some(day => day.key === key)) {
      this.selectedDay.set(key);
    }
  }

  protected setView(view: CalendarView): void {
    if (this.navigationBlocked() || this.recoveryOpen() || view === this.view()) return;
    const previousPeriod = this.period();
    this.notice.set('');
    this.view.set(view);
    // Month and agenda share one interval; changing the interval always fetches
    // fresh authorized results. The selected civil date anchors the new view.
    if (previousPeriod !== this.period()) this.loadEvents();
  }

  protected toggleRecovery(): void {
    if (this.navigationBlocked() || !this.household()) return;
    this.notice.set('');
    this.recoveryOpen.update(open => !open);
    // Both directions fetch from the server. Never repurpose the old view's list.
    this.loadEvents();
  }

  protected openCreate(dayKey = this.selectedDay()): void {
    if (this.navigationBlocked() || this.recoveryOpen() || !this.household() || !this.loaded()
        || !this.days().some(day => day.key === dayKey)) return;
    this.selectedDay.set(dayKey);
    this.notice.set('');
    this.editorError.set('');
    this.reviewRequired.set(false);
    this.attemptedDay = null;
    this.editingEvent.set(null);
    this.editorDay.set(this.selectedDay());
  }

  protected openEdit(event: CalendarEvent): void {
    const current = this.household();
    if (this.navigationBlocked() || this.recoveryOpen() || !current || !this.loaded()) return;
    const snapshot = this.events().find(item => item.id === event.id);
    if (!snapshot || snapshot.householdId !== current.id || snapshot.deletedAtUtc !== null
        || !canViewCalendarEvent(snapshot, this.userId)) return;
    if (this.zone() !== (Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC')) {
      this.notice.set('Your device time zone changed. Refresh the calendar before editing.');
      return;
    }
    const draft = draftFromEvent(snapshot);
    if (!draft) {
      this.notice.set('This event cannot be edited. Refresh the calendar.');
      return;
    }
    this.notice.set('');
    this.editorError.set('');
    this.reviewRequired.set(false);
    this.attemptedDay = null;
    this.editingEvent.set(snapshot);
    this.editorDay.set(draft.startDate);
  }

  protected cancelEditor(): void {
    if (this.savingEvent()) return;
    const review = this.reviewRequired();
    const attemptedDay = this.attemptedDay;
    const edit = this.editingEvent() !== null;
    this.closeEditor();
    if (review && attemptedDay) {
      this.showEventDay(attemptedDay);
      this.notice.set(edit
        ? 'Check this calendar and reopen the event before editing again.'
        : 'The previous save could not be confirmed. Check this calendar before creating another event.');
      this.loadContext();
    }
  }

  protected saveEvent(request: CalendarEventRequest): void {
    const current = this.household();
    if (!current || this.recoveryOpen() || !this.loaded() || this.busy() || !this.editorDay() || this.reviewRequired()) return;
    const target = this.editingEvent();
    if (request.expectedRevision !== (target?.revision ?? null)
        || (target && target.householdId !== current.id)) return;
    if (!isCalendarVisibility(request.visibility)
        || (target && request.visibility !== target.visibility && !this.canChangeVisibility())) {
      this.editorError.set('Only the creator can change event visibility.');
      return;
    }
    this.editorError.set('');
    this.notice.set('');
    this.attemptedDay = this.requestDay(request);
    if (!this.attemptedDay) {
      this.editorError.set('Select a valid event date.');
      return;
    }
    this.savingEvent.set(true);

    const operation = target
      ? this.calendar.edit(current.id, target.id, request)
      : this.calendar.create(current.id, request);
    operation.pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.savingEvent.set(false))
    ).subscribe({
      next: saved => {
        // Do not optimistically display response data; reload the authorized
        // date range after the server confirms the write.
        const day = this.requestDay(saved);
        if (saved.householdId !== current.id || saved.deletedAtUtc !== null || !day
            || saved.color !== request.color || saved.visibility !== request.visibility
            || saved.createdByUserId !== (target?.createdByUserId ?? this.userId)
            || !canViewCalendarEvent(saved, this.userId)
            || (target && (saved.id !== target.id || !Number.isSafeInteger(saved.revision) || saved.revision <= target.revision))) {
          this.markUncertain();
          return;
        }
        this.closeEditor();
        this.showEventDay(day);
        if (!target && this.view() === 'agenda') this.view.set('month');
        this.notice.set(target ? 'Event updated.' : 'Event created.');
        this.loadEvents();
      },
      error: (error: HttpErrorResponse) => {
        if (target && error.status === 404) {
          // Missing event and revoked membership are deliberately indistinguishable.
          // Clear private content, but retain the non-authoritative selection
          // until Refresh checks current memberships (the event alone may be gone).
          this.closeEditor();
          this.handleMissingEvent();
        } else if ([401, 403, 404].includes(error.status)) {
          this.closeEditor();
          this.handleError(error, true);
        } else if (target && error.status === 409) {
          // A stale snapshot must never be retried with a newer revision
          // without the user seeing that newer event first.
          this.attemptedDay = this.requestDay(target) ?? this.attemptedDay;
          this.reviewRequired.set(true);
          this.editorError.set('This event changed since you opened it. Review the calendar and reopen the event before editing again.');
        } else if (error.status === 400 || error.status === 422) {
          this.editorError.set('The event details were rejected. Check the dates, times, title, color and visibility.');
        } else if (error.status === 429) {
          this.editorError.set('Too many requests. Wait a moment before trying again.');
        } else {
          this.markUncertain();
        }
      }
    });
  }

  protected beginDeletionChange(
    event: CalendarEvent, action: CalendarDeletionAction, occurrenceKey: string
  ): void {
    const current = this.household();
    if (!current || !this.loaded() || this.navigationBlocked()
        || this.recoveryOpen() !== (action === 'restore')) return;
    const snapshot = this.events().find(item => item.id === event.id);
    if (!snapshot || !canChangeDeletion(snapshot, current.id, action)
        || !canViewCalendarEvent(snapshot, this.userId)) {
      this.notice.set('This event cannot be changed. Refresh the calendar.');
      return;
    }
    this.notice.set('');
    this.changeError.set('');
    this.changeTarget.set({ event: snapshot, action, occurrenceKey });
    // Start on the safe option, including when the confirmation is near
    // the bottom of a small screen.
    afterNextRender(() => {
      if (this.changeTarget()?.event.id === snapshot.id && this.changeTarget()?.occurrenceKey === occurrenceKey) {
        this.host.nativeElement.querySelector<HTMLButtonElement>('.cancel-deletion-change')?.focus();
      }
    }, { injector: this.injector });
  }

  protected cancelDeletionChange(): void {
    if (this.savingEvent()) return;
    const target = this.changeTarget();
    this.closeDeletionChange();
    if (!target) return;
    afterNextRender(() => {
      const buttons = this.host.nativeElement.querySelectorAll<HTMLButtonElement>(
        target.action === 'delete' ? '.delete-event' : '.restore-event');
      Array.from(buttons).find(button => button.dataset['eventId'] === target.event.id
        && button.dataset['occurrenceKey'] === target.occurrenceKey)?.focus();
    }, { injector: this.injector });
  }

  protected confirmDeletionChange(): void {
    const target = this.changeTarget();
    const current = this.household();
    if (!target || !current || !this.loaded() || this.busy() || this.editorDay() !== null
        || this.recoveryOpen() !== (target.action === 'restore')
        || !canChangeDeletion(target.event, current.id, target.action)
        || !canViewCalendarEvent(target.event, this.userId)) return;
    const { event, action } = target;
    this.changeError.set('');
    this.savingEvent.set(true);
    const operation = action === 'delete'
      ? this.calendar.delete(current.id, event.id, event.revision)
      : this.calendar.restore(current.id, event.id, event.revision);
    operation.pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.savingEvent.set(false))
    ).subscribe({
      next: saved => {
        if (!confirmsDeletionChange(event, saved, action) || !canViewCalendarEvent(saved, this.userId)) {
          this.requireDeletionReview('The change could not be confirmed. Refresh before trying again.');
          return;
        }
        this.closeDeletionChange();
        this.notice.set(action === 'delete'
          ? 'Event deleted. You can restore it from Deleted events.'
          : 'Event restored. Return to the calendar to see it.');
        // Retain the visible date range (including events spanning multiple days).
        this.loadEvents();
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 404) {
          this.closeDeletionChange();
          this.handleMissingEvent();
        } else if (error.status === 401 || error.status === 403) {
          this.closeDeletionChange();
          this.handleError(error, true);
        } else if (error.status === 409) {
          this.requireDeletionReview('This event changed since you opened it. Refresh and review it before trying again.');
        } else if (error.status === 429) {
          this.changeError.set('Too many requests. Wait a moment before trying again.');
        } else {
          // A network/server failure (or any unexpected response) may have
          // committed the change. Never retry against the old snapshot.
          this.requireDeletionReview('The change could not be confirmed. Refresh before trying again.');
        }
      }
    });
  }

  protected deletionTimeLabel(event: CalendarEvent): string {
    return new Date(event.deletedAtUtc ?? '').toLocaleString(undefined, {
      dateStyle: 'medium', timeStyle: 'short'
    });
  }

  private closeDeletionChange(): void {
    this.changeTarget.set(null);
    this.changeError.set('');
  }

  private requireDeletionReview(message: string): void {
    this.closeDeletionChange();
    this.events.set([]);
    this.loaded.set(false);
    this.error.set(message);
  }

  private handleMissingEvent(): void {
    this.events.set([]);
    this.loaded.set(false);
    this.household.set(null);
    this.contextLoaded.set(false);
    // Keep only the remembered preference until membership is revalidated.
    this.error.set('This event or household is no longer available. Refresh the calendar.');
  }

  private requestDay(event: Pick<CalendarEventRequest, 'isAllDay' | 'startDate' | 'startsAtUtc'>): string | null {
    if (event.isAllDay) return event.startDate;
    const date = new Date(event.startsAtUtc ?? '');
    return Number.isFinite(date.getTime()) ? localDateKey(date) : null;
  }

  private showEventDay(day: string): void {
    this.selectedDay.set(day);
  }

  private markUncertain(): void {
    this.reviewRequired.set(true);
    this.editorError.set(this.editingEvent()
      ? 'The save could not be confirmed. Review the calendar and reopen the event before editing again.'
      : 'The save could not be confirmed. Review the calendar before trying again to avoid a duplicate.');
  }

  private closeEditor(): void {
    this.editorDay.set(null);
    this.editingEvent.set(null);
    this.reviewRequired.set(false);
    this.editorError.set('');
    this.attemptedDay = null;
  }

  protected timeLabel(event: CalendarEvent, day?: string): string {
    return eventTimeLabel(event, day);
  }

  protected back(): void {
    if (!this.navigationBlocked()) void this.router.navigateByUrl('/dashboard');
  }

  protected manageHouseholds(): void {
    if (!this.navigationBlocked()) void this.router.navigateByUrl('/households');
  }

  private handleError(error: HttpErrorResponse, calendarRequest = false): void {
    this.events.set([]);
    this.loaded.set(false);
    if (error.status === 401) {
      this.household.set(null);
      this.contextLoaded.set(false);
      void this.router.navigateByUrl('/login');
      return;
    }
    if (error.status === 403 || error.status === 404) {
      this.household.set(null);
      this.contextLoaded.set(false);
      if (this.userId) this.selection.clearSelection(this.userId);
      this.error.set('You no longer have access to this household calendar. Refresh or manage households.');
      return;
    }
    this.error.set(calendarRequest && error.status === 422
      ? this.recoveryOpen()
        ? 'This month contains too many deleted events to display.'
        : this.period() === 'day'
          ? 'This day contains too many events to display.'
          : 'This date range contains too many events. Try a smaller day or week view.'
      : (this.recoveryOpen()
        ? 'Unable to load deleted events. Please refresh and try again.'
        : 'Unable to load the calendar. Please refresh and try again.'));
  }
}
