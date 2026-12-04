import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, tap } from 'rxjs';
import { Cart } from './cart.models';

const EMPTY_CART: Cart = { lines: [], itemCount: 0, subtotal: 0, currency: 'USD' };

/**
 * Carrito de la sesión. El estado es siempre la última respuesta del backend: nada se actualiza de
 * forma optimista, porque cantidades, precios y stock los decide la API.
 */
@Injectable({ providedIn: 'root' })
export class CartStore {
  private readonly http = inject(HttpClient);
  private readonly state = signal<Cart>(EMPTY_CART);

  readonly cart = this.state.asReadonly();
  readonly itemCount = computed(() => this.state().itemCount);
  readonly hasIssues = computed(() => this.state().lines.some((l) => !!l.issue));

  load(): Observable<Cart> {
    return this.http.get<Cart>('/api/cart').pipe(tap((cart) => this.state.set(cart)));
  }

  add(productId: string, quantity: number): Observable<Cart> {
    return this.http
      .post<Cart>('/api/cart/items', { productId, quantity })
      .pipe(tap((cart) => this.state.set(cart)));
  }

  update(productId: string, quantity: number): Observable<Cart> {
    return this.http
      .patch<Cart>(`/api/cart/items/${encodeURIComponent(productId)}`, { quantity })
      .pipe(tap((cart) => this.state.set(cart)));
  }

  remove(productId: string): Observable<Cart> {
    return this.http
      .delete<Cart>(`/api/cart/items/${encodeURIComponent(productId)}`)
      .pipe(tap((cart) => this.state.set(cart)));
  }

  clear(): Observable<Cart> {
    return this.http.delete<Cart>('/api/cart').pipe(tap((cart) => this.state.set(cart)));
  }

  /** Último carrito devuelto por la API después de un cambio desde el asistente. */
  applyAssistantCart(cart: Cart): void {
    this.state.set(cart);
  }

  /** Después de una compra el backend vació el carrito: se refleja sin otra request. */
  markEmptied(): void {
    this.state.set(EMPTY_CART);
  }
}
