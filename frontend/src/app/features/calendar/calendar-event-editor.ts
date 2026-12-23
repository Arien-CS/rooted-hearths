import { Component, OnInit, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import type { CalendarEventRequest } from '../../core/services/calendar.service';
import { newEventDraft, prepareCalendarEvent } from './calendar-event-draft';

@Component({
  selector: 'app-calendar-event-editor',
  imports: [ReactiveFormsModule],
  templateUrl: './calendar-event-editor.html',
  styleUrl: './calendar-event-editor.scss'
})
export class CalendarEventEditor implements OnInit {
  readonly day = input.required<string>();
  readonly zone = input.required<string>();
  readonly saving = input(false);
  readonly uncertain = input(false);
  readonly serverError = input('');
  readonly save = output<CalendarEventRequest>();
  readonly cancel = output<void>();

  protected readonly validationError = signal('');
  protected readonly form = new FormGroup({
    title: new FormControl('', { nonNullable: true }),
    location: new FormControl('', { nonNullable: true }),
    description: new FormControl('', { nonNullable: true }),
    isAllDay: new FormControl(false, { nonNullable: true }),
    startDate: new FormControl('', { nonNullable: true }),
    endDate: new FormControl('', { nonNullable: true }),
    startTime: new FormControl('', { nonNullable: true }),
    endTime: new FormControl('', { nonNullable: true })
  });

  ngOnInit(): void {
    this.form.setValue(newEventDraft(this.day()));
  }

  protected submit(): void {
    if (this.saving() || this.uncertain()) return;
    const result = prepareCalendarEvent(this.form.getRawValue(), this.zone());
    this.validationError.set(result.error ?? '');
    if (result.request) this.save.emit(result.request);
  }
}
