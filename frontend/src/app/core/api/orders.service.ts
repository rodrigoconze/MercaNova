import { httpResource } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { Order, OrderSummary } from './checkout.models';

/** Historial (RF-16): solo las órdenes de la sesión. */
@Injectable({ providedIn: 'root' })
export class OrdersService {
  orders() {
    return httpResource<OrderSummary[]>(() => '/api/orders', { defaultValue: [] });
  }

  order(orderNumber: () => string | undefined) {
    return httpResource<Order>(() => {
      const n = orderNumber();
      return n ? `/api/orders/${encodeURIComponent(n)}` : undefined;
    });
  }
}
