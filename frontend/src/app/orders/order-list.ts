import { CurrencyPipe, DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { OrdersService } from '../core/api/orders.service';
import { toApiError } from '../core/errors';
import { Button } from '../shared/button';
import { ErrorAlert } from '../shared/error-alert';
import { Spinner } from '../shared/spinner';

@Component({
  selector: 'app-order-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, CurrencyPipe, DatePipe, Spinner, ErrorAlert, Button],
  template: `
    <h1 class="mb-4 text-2xl font-bold">Mis órdenes</h1>
    @if (orders.error()) {
      <app-error-alert [error]="loadError()" />
    } @else if (orders.isLoading()) {
      <app-spinner label="Cargando órdenes…" />
    } @else if (orders.value().length === 0) {
      <div class="rounded-lg border border-dashed border-slate-300 p-8 text-center">
        <p class="mb-4 text-slate-600">Todavía no hiciste ninguna compra.</p>
        <a appButton routerLink="/">Ver el catálogo</a>
      </div>
    } @else {
      <div class="overflow-x-auto rounded-lg border border-slate-200 bg-white">
        <table class="w-full text-sm">
          <thead class="bg-slate-100 text-left">
            <tr>
              <th scope="col" class="px-4 py-2">Orden</th>
              <th scope="col" class="px-4 py-2">Fecha</th>
              <th scope="col" class="px-4 py-2">Entrega</th>
              <th scope="col" class="px-4 py-2 text-right">Unidades</th>
              <th scope="col" class="px-4 py-2 text-right">Total</th>
            </tr>
          </thead>
          <tbody>
            @for (o of orders.value(); track o.orderNumber) {
              <tr class="border-t border-slate-100">
                <td class="px-4 py-2">
                  <a
                    [routerLink]="['/orders', o.orderNumber]"
                    class="font-medium text-brand-700 hover:underline"
                    >{{ o.orderNumber }}</a
                  >
                </td>
                <td class="px-4 py-2">{{ o.createdAt | date: 'dd/MM/yyyy HH:mm' }}</td>
                <td class="px-4 py-2">
                  {{ o.fulfillmentMethod === 'PICKUP' ? 'Retiro' : 'Envío' }}
                </td>
                <td class="px-4 py-2 text-right">{{ o.itemCount }}</td>
                <td class="px-4 py-2 text-right font-semibold">{{ o.total | currency: 'USD' }}</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `,
})
export class OrderList {
  protected readonly orders = inject(OrdersService).orders();
  protected readonly loadError = computed(() =>
    this.orders.error() ? toApiError(this.orders.error()) : null,
  );
}
