import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { CheckoutPreview, CheckoutRequest, Order } from './checkout.models';

@Injectable({ providedIn: 'root' })
export class CheckoutService {
  private readonly http = inject(HttpClient);

  /** Resumen a confirmar: no modifica stock y vence a los 10 minutos. */
  preview(request: CheckoutRequest): Observable<CheckoutPreview> {
    return this.http.post<CheckoutPreview>('/api/checkout/preview', request);
  }

  /**
   * Confirma la compra (RF-12): siempre con confirm: true explícito. La Idempotency-Key identifica el
   * intento: un reintento del mismo intento reutiliza la misma key y obtiene la misma orden.
   */
  confirm(previewId: string, idempotencyKey: string): Observable<Order> {
    return this.http.post<Order>(
      '/api/orders',
      { previewId, confirm: true },
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }
}
