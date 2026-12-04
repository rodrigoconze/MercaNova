import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Availability } from '../core/api/catalog.models';

/** Estado de stock tal como lo devuelve la API (no se recalcula en el cliente). */
@Component({
  selector: 'app-stock-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span
      class="inline-flex items-center rounded-full px-2 py-0.5 text-xs font-medium"
      [class]="style().classes"
    >
      {{ style().label }}
    </span>
  `,
})
export class StockBadge {
  readonly availability = input.required<Availability>();

  protected readonly style = computed(() => {
    const { status, availableQty } = this.availability();
    switch (status) {
      case 'in_stock':
        return { label: `En stock (${availableQty})`, classes: 'bg-stock-in-bg text-stock-in' };
      case 'low_stock':
        return {
          label: `Últimas ${availableQty} unidades`,
          classes: 'bg-stock-low-bg text-stock-low',
        };
      default:
        return { label: 'Sin stock', classes: 'bg-stock-out-bg text-stock-out' };
    }
  });
}
