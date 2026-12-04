import { CurrencyPipe, DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { OrdersService } from '../core/api/orders.service';
import { toApiError } from '../core/errors';
import { ErrorAlert } from '../shared/error-alert';
import { Spinner } from '../shared/spinner';

@Component({
  selector: 'app-order-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, CurrencyPipe, DatePipe, Spinner, ErrorAlert],
  template: `
    <a routerLink="/orders" class="mb-4 inline-block text-sm text-brand-700 hover:underline"
      >← Mis órdenes</a
    >

    @if (order.error()) {
      <app-error-alert [error]="loadError()" />
    } @else if (order.hasValue()) {
      @let o = order.value();
      <h1 class="text-2xl font-bold">Orden {{ o.orderNumber }}</h1>
      <p class="mb-6 text-sm text-slate-600">
        {{ o.createdAt | date: 'dd/MM/yyyy HH:mm' }} ·
        {{ o.status === 'CONFIRMED' ? 'Confirmada' : o.status }}
      </p>

      <div class="grid gap-6 lg:grid-cols-3">
        <section class="lg:col-span-2" aria-labelledby="items-title">
          <h2 id="items-title" class="mb-2 font-semibold">Productos</h2>
          <ul class="divide-y divide-slate-200 rounded-lg border border-slate-200 bg-white">
            @for (item of o.items ?? []; track item.productId) {
              <li class="p-4">
                <div class="flex flex-wrap justify-between gap-2">
                  <p class="font-medium">{{ item.productName }}</p>
                  <p class="font-semibold">{{ item.lineTotal | currency: 'USD' }}</p>
                </div>
                <p class="text-sm text-slate-600">
                  {{ item.quantity }} × {{ item.unitPrice | currency: 'USD' }} · SKU {{ item.sku }}
                </p>
                <p class="mt-1 text-xs text-slate-500">
                  Sale de:
                  @for (a of item.allocations; track a.warehouseId; let last = $last) {
                    {{ a.warehouseName }} ({{ a.quantity }}){{ last ? '' : ', ' }}
                  }
                </p>
              </li>
            }
          </ul>
        </section>

        <aside class="flex flex-col gap-3 rounded-lg border border-slate-200 bg-white p-4 text-sm">
          <div>
            <h2 class="font-semibold">Cliente</h2>
            <p>{{ o.customer?.fullName }}</p>
            <p>{{ o.customer?.email }} · {{ o.customer?.phone }}</p>
          </div>
          <div>
            <h2 class="font-semibold">Entrega</h2>
            @if (o.fulfillment?.method === 'PICKUP') {
              <p>
                Retiro en
                {{
                  o.items?.[0]?.allocations?.[0]?.warehouseName ?? o.fulfillment?.pickupWarehouseId
                }}
              </p>
            } @else {
              <p>Envío a {{ o.fulfillment?.shippingAddress?.street }}</p>
            }
          </div>
          <dl class="grid grid-cols-2 gap-y-1">
            <dt>Subtotal</dt>
            <dd class="text-right">{{ o.subtotal | currency: 'USD' }}</dd>
            <dt>Envío</dt>
            <dd class="text-right">
              {{ o.shippingCost ? (o.shippingCost | currency: 'USD') : 'Sin costo' }}
            </dd>
            <dt class="font-bold">Total</dt>
            <dd class="text-right font-bold">{{ o.total | currency: 'USD' }}</dd>
          </dl>
          <p class="text-xs text-slate-500">Pago simulado.</p>
        </aside>
      </div>
    } @else {
      <app-spinner label="Cargando orden…" />
    }
  `,
})
export class OrderDetail {
  /** Parámetro de ruta :orderNumber. */
  readonly orderNumber = input<string>();

  protected readonly order = inject(OrdersService).order(this.orderNumber);
  protected readonly loadError = computed(() =>
    this.order.error() ? toApiError(this.order.error()) : null,
  );
}
