import { Component, inject, signal } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { HealthService } from './core/services/health.service';

@Component({
  imports: [RouterOutlet],
  selector: 'app-root',
  styleUrl: './app.scss',
  templateUrl: './app.html',
})
export class App {
  protected readonly title = signal('Rooted Hearths');

  protected readonly status = signal<
    'checking' | 'connected' | 'disconnected'
  >('checking');

  private readonly healthService = inject(HealthService);

  constructor() {
    this.checkConnection();
  }

  protected checkConnection(): void {
    this.status.set('checking');

    this.healthService.checkHealth().subscribe({
      next: (response) => {
        this.status.set(
          response.status === 'healthy'
            ? 'connected'
            : 'disconnected'
        );
      },
      error: () => {
        this.status.set('disconnected');
      }
    });
  }
}