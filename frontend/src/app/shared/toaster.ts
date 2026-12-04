import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ToastKind, ToastService } from './toast.service';

/** Fondo sólido por tipo, con texto blanco (contraste ≥ 4.5:1 en los tres). */
const ACCENT: Record<ToastKind, string> = {
  success: 'bg-stock-in',
  error: 'bg-stock-out',
  info: 'bg-brand-600',
};

/** Pila de avisos abajo a la derecha (abajo y a lo ancho en pantallas chicas). Va una sola vez, en el shell. */
@Component({
  selector: 'app-toaster',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  styleUrl: './toaster.css',
  template: `
    <section
      aria-label="Avisos"
      class="pointer-events-none fixed inset-x-0 bottom-0 z-50 flex flex-col items-center gap-3 p-4 sm:inset-x-auto sm:right-0 sm:items-end sm:p-6"
    >
      @for (t of toasts(); track t.id) {
        <div
          class="toast pointer-events-auto relative w-full max-w-sm overflow-hidden rounded-xl text-white shadow-xl ring-1 ring-black/10"
          [class]="accent[t.kind]"
          [attr.role]="t.kind === 'error' ? 'alert' : 'status'"
          [attr.aria-live]="t.kind === 'error' ? 'assertive' : 'polite'"
          animate.enter="toast-in"
          animate.leave="toast-out"
          (mouseenter)="service.pause(t.id)"
          (mouseleave)="service.resume(t.id)"
          (focusin)="service.pause(t.id)"
          (focusout)="service.resume(t.id)"
        >
          <div class="flex items-start gap-3 p-4">
            <span
              class="flex size-8 shrink-0 items-center justify-center rounded-full bg-white/20"
              aria-hidden="true"
            >
              @switch (t.kind) {
                @case ('success') {
                  <svg viewBox="0 0 20 20" fill="currentColor" class="size-5">
                    <path
                      fill-rule="evenodd"
                      d="M16.7 5.3a1 1 0 0 1 0 1.4l-8 8a1 1 0 0 1-1.4 0l-4-4a1 1 0 1 1 1.4-1.4L8 12.6l7.3-7.3a1 1 0 0 1 1.4 0Z"
                      clip-rule="evenodd"
                    />
                  </svg>
                }
                @case ('error') {
                  <svg viewBox="0 0 20 20" fill="currentColor" class="size-5">
                    <path
                      fill-rule="evenodd"
                      d="M10 2a8 8 0 1 0 0 16 8 8 0 0 0 0-16Zm0 4a1 1 0 0 1 1 1v3a1 1 0 1 1-2 0V7a1 1 0 0 1 1-1Zm0 8a1 1 0 1 0 0-2 1 1 0 0 0 0 2Z"
                      clip-rule="evenodd"
                    />
                  </svg>
                }
                @default {
                  <svg viewBox="0 0 20 20" fill="currentColor" class="size-5">
                    <path
                      fill-rule="evenodd"
                      d="M10 2a8 8 0 1 0 0 16 8 8 0 0 0 0-16Zm-1 7a1 1 0 1 1 2 0v4a1 1 0 1 1-2 0V9Zm1-4a1 1 0 1 0 0 2 1 1 0 0 0 0-2Z"
                      clip-rule="evenodd"
                    />
                  </svg>
                }
              }
            </span>

            <div class="min-w-0 flex-1 pt-0.5">
              <p class="text-sm font-semibold">{{ t.title }}</p>
              @if (t.message) {
                <p class="mt-0.5 text-sm text-white/90">{{ t.message }}</p>
              }
              @if (t.action; as action) {
                <a
                  [routerLink]="action.link"
                  (click)="service.dismiss(t.id)"
                  class="mt-2 inline-block text-sm font-semibold underline underline-offset-2 hover:no-underline focus-visible:outline-2 focus-visible:outline-white"
                  >{{ action.label }} →</a
                >
              }
            </div>

            <button
              type="button"
              class="-m-1 rounded-md p-1 text-white/80 hover:bg-white/15 hover:text-white focus-visible:outline-2 focus-visible:outline-white"
              aria-label="Cerrar aviso"
              (click)="service.dismiss(t.id)"
            >
              <svg viewBox="0 0 20 20" fill="currentColor" class="size-4" aria-hidden="true">
                <path
                  d="M5.3 5.3a1 1 0 0 1 1.4 0L10 8.6l3.3-3.3a1 1 0 1 1 1.4 1.4L11.4 10l3.3 3.3a1 1 0 0 1-1.4 1.4L10 11.4l-3.3 3.3a1 1 0 0 1-1.4-1.4L8.6 10 5.3 6.7a1 1 0 0 1 0-1.4Z"
                />
              </svg>
            </button>
          </div>

          <!-- Tiempo restante: se detiene mientras el aviso está en pausa. -->
          <div
            class="toast-progress absolute inset-x-0 bottom-0 h-1 origin-left bg-white/45"
            [class.paused]="t.paused"
            [style.animation-duration.ms]="t.duration"
            aria-hidden="true"
          ></div>
        </div>
      }
    </section>
  `,
})
export class Toaster {
  protected readonly service = inject(ToastService);
  protected readonly toasts = this.service.toasts;
  protected readonly accent = ACCENT;
}
