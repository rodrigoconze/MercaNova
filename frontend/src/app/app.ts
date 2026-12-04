import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AssistantAvailability, AssistantChat } from './assistant/assistant-chat';
import { CartStore } from './core/api/cart.service';
import { Health, HealthService } from './core/health.service';
import { Toaster } from './shared/toaster';

type ApiState = { kind: 'loading' } | { kind: 'ready'; health: Health } | { kind: 'unreachable' };

@Component({
  imports: [RouterOutlet, RouterLink, RouterLinkActive, Toaster, AssistantChat],
  selector: 'app-root',
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App implements OnInit {
  private readonly healthService = inject(HealthService);
  private readonly cartStore = inject(CartStore);

  protected readonly cartCount = this.cartStore.itemCount;

  protected readonly api = signal<ApiState>({ kind: 'loading' });
  protected readonly health = computed(() => {
    const state = this.api();
    return state.kind === 'ready' ? state.health : null;
  });
  protected readonly assistantAvailability = computed<AssistantAvailability>(() => {
    const state = this.api();
    if (state.kind === 'loading') {
      return 'checking';
    }
    return state.kind === 'ready' && state.health.database && state.health.chatProviders?.length
      ? 'ready'
      : 'unavailable';
  });

  ngOnInit(): void {
    // Contador del carrito en el encabezado; si falla, queda en 0 y cada página muestra su error.
    this.cartStore.load().subscribe({ error: () => undefined });
    this.healthService.get().subscribe({
      next: (health) => this.api.set({ kind: 'ready', health }),
      // 503 (sin base) también trae el cuerpo Health; cualquier otro error = API inaccesible.
      error: (err) =>
        this.api.set(
          err?.error?.status
            ? { kind: 'ready', health: err.error as Health }
            : { kind: 'unreachable' },
        ),
    });
  }
}
