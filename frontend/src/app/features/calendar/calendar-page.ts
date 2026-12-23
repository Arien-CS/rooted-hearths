import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize, switchMap } from 'rxjs';
import { AuthService } from '../../core/services/auth.service';
import { HouseholdSelectionService } from '../../core/services/household-selection.service';
import { HouseholdService, HouseholdSummary } from '../../core/services/household.service';
import { CalendarEvent, CalendarService } from '../../core/services/calendar.service';
import {
  eventOrder, eventTimeLabel, localDate, localDateKey, monthDays, monthRange, monthStart, shiftMonth
} from './calendar-dates';

@Component({
  selector: 'app-calendar-page',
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
  private userId: string | null = null;

  protected readonly household = signal<HouseholdSummary | null>(null);
  protected readonly contextLoading = signal(false);
  protected readonly contextLoaded = signal(false);
  protected readonly loading = signal(false);
  protected readonly loaded = signal(false);
  protected readonly error = signal('');
  protected readonly events = signal<CalendarEvent[]>([]);
  private readonly monthKey = signal(localDateKey(monthStart(new Date())));
  protected readonly zone = signal(Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC');
  protected readonly month = computed(() => {
    // Retain the civil month even if the device changes time zones.
    this.zone();
    return localDate(this.monthKey());
  });
  protected readonly selectedDay = signal(localDateKey(new Date()));
  protected readonly view = signal<'month' | 'agenda'>('month');
  protected readonly busy = computed(() => this.contextLoading() || this.loading());
  protected readonly today = signal(localDateKey(new Date()));
  protected readonly monthLabel = computed(() =>
    this.month().toLocaleDateString(undefined, { month: 'long', year: 'numeric' })
  );
  protected readonly weekdays = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
  protected readonly days = computed(() => monthDays(this.month(), this.events()));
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
    if (this.busy()) return;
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

    this.calendar.list(current.id, monthRange(this.month())).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.loading.set(false))
    ).subscribe({
      next: events => {
        this.events.set(events.filter(event => event.householdId === current.id && event.deletedAtUtc === null));
        this.loaded.set(true);
      },
      error: error => this.handleError(error, true)
    });
  }

  protected refresh(): void {
    if (!this.busy()) this.loadContext();
  }

  protected moveMonth(offset: number): void {
    if (this.busy() || !this.household()) return;
    const next = shiftMonth(this.month(), offset);
    this.monthKey.set(localDateKey(next));
    this.selectedDay.set(localDateKey(next));
    this.loadEvents();
  }

  protected goToday(): void {
    if (this.busy() || !this.household()) return;
    const now = new Date();
    this.monthKey.set(localDateKey(monthStart(now)));
    this.selectedDay.set(localDateKey(now));
    this.loadEvents();
  }

  protected selectDay(key: string): void {
    if (!this.busy() && this.days().some(day => day.key === key)) {
      this.selectedDay.set(key);
    }
  }

  protected setView(view: 'month' | 'agenda'): void {
    this.view.set(view);
  }

  protected timeLabel(event: CalendarEvent, day?: string): string {
    return eventTimeLabel(event, day);
  }

  protected back(): void {
    void this.router.navigateByUrl('/dashboard');
  }

  protected manageHouseholds(): void {
    void this.router.navigateByUrl('/households');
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
      ? 'This month contains too many events to display. A smaller date-range view will be added.'
      : 'Unable to load the calendar. Please refresh and try again.');
  }
}
