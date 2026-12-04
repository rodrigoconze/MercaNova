import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Health, HealthService } from './core/health.service';

type ApiState = { kind: 'loading' } | { kind: 'ready'; health: Health } | { kind: 'unreachable' };

@Component({
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  selector: 'app-root',
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App implements OnInit {
  private readonly healthService = inject(HealthService);

  protected readonly api = signal<ApiState>({ kind: 'loading' });
  protected readonly health = computed(() => {
    const state = this.api();
    return state.kind === 'ready' ? state.health : null;
  });

  ngOnInit(): void {
    this.healthService.get().subscribe({
      next: (health) => this.api.set({ kind: 'ready', health }),
      // 503 (sin base) también trae el cuerpo Health; cualquier otro error = API inaccesible.
      error: (err) =>
        this.api.set(err?.error?.status ? { kind: 'ready', health: err.error as Health } : { kind: 'unreachable' }),
    });
  }
}
