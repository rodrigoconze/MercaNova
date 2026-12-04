import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'app-spinner',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <p class="flex items-center gap-2 py-6 text-sm text-slate-500" role="status">
      <span
        class="size-4 animate-spin rounded-full border-2 border-slate-300 border-t-brand-600"
        aria-hidden="true"
      ></span>
      {{ label() }}
    </p>
  `,
})
export class Spinner {
  readonly label = input('Cargando…');
}
