import { Component, ElementRef, OnInit, afterNextRender, input, output, signal, viewChild } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import type { CalendarEvent, CalendarEventRequest } from '../../core/services/calendar.service';
import { draftFromEvent, newEventDraft, prepareCalendarEvent } from './calendar-event-draft';
import { CALENDAR_COLORS, calendarColor } from '../../core/services/calendar-colors';

@Component({
  selector: 'app-calendar-event-editor',
  imports: [ReactiveFormsModule],
  templateUrl: './calendar-event-editor.html',
  styleUrl: './calendar-event-editor.scss'
})
export class CalendarEventEditor implements OnInit {
  readonly day = input.required<string>();
  readonly zone = input.required<string>();
  readonly event = input<CalendarEvent | null>(null);
  readonly canChangeVisibility = input(false);
  readonly saving = input(false);
  readonly reviewRequired = input(false);
  readonly serverError = input('');
  readonly save = output<CalendarEventRequest>();
  readonly cancel = output<void>();

  protected readonly validationError = signal('');
  protected readonly colors = CALENDAR_COLORS;
  protected readonly colorKey = calendarColor;
  private readonly titleField = viewChild<ElementRef<HTMLInputElement>>('titleField');
  protected readonly form = new FormGroup({
    title: new FormControl('', { nonNullable: true }),
    location: new FormControl('', { nonNullable: true }),
    description: new FormControl('', { nonNullable: true }),
    color: new FormControl('default', { nonNullable: true }),
    visibility: new FormControl('shared', { nonNullable: true }),
    isAllDay: new FormControl(false, { nonNullable: true }),
    startDate: new FormControl('', { nonNullable: true }),
    endDate: new FormControl('', { nonNullable: true }),
    startTime: new FormControl('', { nonNullable: true }),
    endTime: new FormControl('', { nonNullable: true })
  });

  constructor() {
    // The event list can be below the fold on phones; bring the editor
    // into view and move keyboard focus to its first field.
    afterNextRender(() => this.titleField()?.nativeElement.focus());
  }

  ngOnInit(): void {
    const event = this.event();
    const draft = event ? draftFromEvent(event) : newEventDraft(this.day());
    if (draft) {
      this.form.setValue(draft);
      if (!this.canChangeVisibility()) this.form.controls.visibility.disable();
    }
    else this.validationError.set('This event cannot be edited. Refresh the calendar.');
  }

  protected submit(): void {
    if (this.saving() || this.reviewRequired()) return;
    const result = prepareCalendarEvent(this.form.getRawValue(), this.zone(), this.event());
    this.validationError.set(result.error ?? '');
    if (result.request) this.save.emit(result.request);
  }
}
