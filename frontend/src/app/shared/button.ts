import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

type Variant = 'primary' | 'secondary' | 'danger' | 'link';

const BASE =
  'inline-flex items-center justify-center gap-2 rounded-md text-sm font-medium transition-colors ' +
  'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600 ' +
  'disabled:cursor-not-allowed disabled:opacity-50';

const VARIANTS: Record<Variant, string> = {
  primary: 'bg-brand-600 px-4 py-2 text-white hover:bg-brand-700',
  secondary: 'border border-slate-300 bg-white px-4 py-2 text-slate-800 hover:bg-slate-100',
  danger: 'border border-stock-out/40 bg-white px-3 py-1.5 text-stock-out hover:bg-stock-out-bg',
  link: 'px-1 py-0.5 text-brand-700 underline-offset-2 hover:underline',
};

/** Botón o enlace con los estilos del proyecto: `<button appButton variant="secondary">`. */
@Component({
  selector: 'button[appButton], a[appButton]',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[class]': 'classes()' },
  template: '<ng-content />',
})
export class Button {
  readonly variant = input<Variant>('primary');

  protected readonly classes = computed(() => `${BASE} ${VARIANTS[this.variant()]}`);
}
