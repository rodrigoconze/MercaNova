import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { ApiError } from '../core/errors';

/** Mensaje de error de la API, anunciado por lectores de pantalla. */
@Component({
  selector: 'app-error-alert',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div aria-live="polite">
      @if (error(); as e) {
        <div
          role="alert"
          class="rounded-md border border-stock-out/30 bg-stock-out-bg px-4 py-3 text-sm text-stock-out"
        >
          <p class="font-medium">{{ e.message }}</p>
          @if (e.detail) {
            <p class="mt-1">{{ e.detail }}</p>
          }
        </div>
      }
    </div>
  `,
})
export class ErrorAlert {
  readonly error = input<ApiError | null>(null);
}
