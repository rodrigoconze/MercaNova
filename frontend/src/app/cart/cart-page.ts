import { CurrencyPipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { Cart, CartLine } from '../core/api/cart.models';
import { CartStore } from '../core/api/cart.service';
import { ApiError, toApiError } from '../core/errors';
import { Button } from '../shared/button';
import { ErrorAlert } from '../shared/error-alert';
import { Spinner } from '../shared/spinner';
import { ToastService } from '../shared/toast.service';
import { StockBadge } from '../shared/stock-badge';
import { lineIssueText } from './line-issue';

const MAX_PER_LINE = 10;

@Component({
  selector: 'app-cart-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, CurrencyPipe, StockBadge, Spinner, ErrorAlert, Button],
  template: `
    <h1 class="mb-4 text-2xl font-bold">Carrito</h1>
    <app-error-alert [error]="error()" />

    @if (loading()) {
      <app-spinner label="Cargando carrito…" />
    } @else if (cart().lines.length === 0) {
      <div class="rounded-lg border border-dashed border-slate-300 p-8 text-center">
        <p class="mb-4 text-slate-600">Tu carrito está vacío.</p>
        <a appButton routerLink="/">Ver el catálogo</a>
      </div>
    } @else {
      <ul class="divide-y divide-slate-200 rounded-lg border border-slate-200 bg-white">
        @for (line of cart().lines; track line.product.productId) {
          @let p = line.product;
          <li class="flex flex-wrap items-center gap-4 p-4">
            <img
              [src]="p.imageUrl"
              [alt]=""
              class="size-20 rounded-md bg-slate-100 object-cover"
              width="80"
              height="80"
            />
            <div class="min-w-48 flex-1">
              @if (line.issue === 'PRODUCT_INACTIVE') {
                <p class="font-medium">{{ p.name }}</p>
              } @else {
                <a
                  [routerLink]="['/products', p.productId]"
                  class="font-medium hover:text-brand-700"
                  >{{ p.name }}</a
                >
              }
              <p class="text-sm text-slate-600">{{ line.unitPrice | currency: 'USD' }} c/u</p>
              <app-stock-badge [availability]="p.availability" />
              @if (issueText(line); as text) {
                <p class="mt-1 text-sm font-medium text-stock-out">{{ text }}</p>
              }
            </div>
            <label class="flex items-center gap-2 text-sm">
              <span>Cantidad</span>
              <select
                class="rounded-md border border-slate-300 px-2 py-1"
                [value]="line.quantity"
                [disabled]="busy() === p.productId || line.issue === 'PRODUCT_INACTIVE'"
                (change)="changeQuantity(line, $any($event.target))"
              >
                @for (n of quantities; track n) {
                  <option [value]="n" [selected]="n === line.quantity">{{ n }}</option>
                }
              </select>
            </label>
            <p class="w-28 text-right font-semibold">{{ line.lineTotal | currency: 'USD' }}</p>
            <button
              appButton
              variant="danger"
              type="button"
              [disabled]="busy() === p.productId"
              (click)="remove(line)"
            >
              Quitar
            </button>
          </li>
        }
      </ul>

      <div class="mt-4 flex flex-wrap items-center justify-between gap-4">
        <button
          appButton
          variant="secondary"
          type="button"
          [disabled]="busy() !== null"
          (click)="clear()"
        >
          Vaciar carrito
        </button>
        <div class="text-right">
          <p class="text-sm text-slate-600">
            {{ cart().itemCount }} {{ cart().itemCount === 1 ? 'unidad' : 'unidades' }}
          </p>
          <p class="text-xl font-bold">Subtotal: {{ cart().subtotal | currency: 'USD' }}</p>
          <p class="text-xs text-slate-500">
            Envío y retiro sin costo. Precios y stock actualizados al momento.
          </p>
        </div>
      </div>

      <div class="mt-6 flex justify-end">
        @if (hasIssues()) {
          <p class="text-sm text-stock-out" role="status">
            Resolvé los problemas marcados para continuar.
          </p>
        } @else {
          <a appButton routerLink="/checkout">Continuar con la compra</a>
        }
      </div>
    }
  `,
})
export class CartPage implements OnInit {
  private readonly store = inject(CartStore);
  private readonly toast = inject(ToastService);

  protected readonly cart = this.store.cart;
  protected readonly hasIssues = this.store.hasIssues;
  protected readonly quantities = Array.from({ length: MAX_PER_LINE }, (_, i) => i + 1);
  protected readonly loading = signal(true);
  protected readonly busy = signal<string | null>(null);
  protected readonly error = signal<ApiError | null>(null);
  protected readonly issueText = lineIssueText;

  ngOnInit(): void {
    // Siempre se recarga: precio y stock pueden haber cambiado desde la última vez.
    this.store.load().subscribe({
      next: () => this.loading.set(false),
      error: (err) => {
        this.loading.set(false);
        this.error.set(toApiError(err));
      },
    });
  }

  protected changeQuantity(line: CartLine, select: HTMLSelectElement): void {
    const previous = line.quantity;
    const quantity = Number(select.value);
    // Si el backend rechaza la cantidad, el select vuelve a mostrar la que sigue vigente.
    this.run(
      line.product.productId,
      this.store.update(line.product.productId, quantity),
      () =>
        this.toast.success('Cantidad actualizada', {
          message: `${line.product.name}: ${quantity}`,
        }),
      () => {
        select.value = String(previous);
      },
    );
  }

  protected remove(line: CartLine): void {
    this.run(line.product.productId, this.store.remove(line.product.productId), () =>
      this.toast.info('Producto quitado del carrito', { message: line.product.name }),
    );
  }

  protected clear(): void {
    this.run('*', this.store.clear(), () => this.toast.info('Vaciaste el carrito'));
  }

  private run(
    key: string,
    request: Observable<Cart>,
    onSuccess: () => void,
    onError?: () => void,
  ): void {
    this.busy.set(key);
    request.subscribe({
      next: () => {
        this.busy.set(null);
        onSuccess();
      },
      error: (err) => {
        this.busy.set(null);
        this.toast.error(toApiError(err));
        onError?.();
        // El stock pudo cambiar: se recarga para mostrar el estado actual.
        this.store.load().subscribe({ error: () => undefined });
      },
    });
  }
}
