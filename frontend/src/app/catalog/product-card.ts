import { CurrencyPipe, DecimalPipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ProductSummary } from '../core/api/catalog.models';
import { Button } from '../shared/button';
import { StockBadge } from '../shared/stock-badge';

@Component({
  selector: 'app-product-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, CurrencyPipe, DecimalPipe, StockBadge, Button],
  template: `
    @let p = product();
    <article
      class="flex h-full flex-col overflow-hidden rounded-lg border border-slate-200 bg-white"
    >
      <a [routerLink]="['/products', p.productId]" class="block bg-slate-100">
        <img
          [src]="p.imageUrl"
          [alt]="p.name"
          class="aspect-4/3 w-full object-cover"
          loading="lazy"
          width="800"
          height="600"
        />
      </a>
      <div class="flex flex-1 flex-col gap-2 p-4">
        <p class="text-xs uppercase tracking-wide text-slate-500">
          {{ p.brand }} · {{ p.category }}
          @if (p.subcategory) {
            · {{ p.subcategory }}
          }
        </p>
        <h3 class="font-semibold leading-snug">
          <a
            [routerLink]="['/products', p.productId]"
            class="hover:text-brand-700 focus-visible:outline-2 focus-visible:outline-brand-600"
            >{{ p.name }}</a
          >
        </h3>
        @if (p.rating) {
          <p class="text-xs text-slate-600">
            ★ {{ p.rating | number: '1.1-1' }} ({{ p.reviewCount ?? 0 }} reseñas)
          </p>
        }
        <div class="mt-auto flex items-end justify-between gap-2 pt-2">
          <div>
            <p class="text-lg font-bold">{{ p.currentPrice | currency: 'USD' }}</p>
            @if (p.discountPercent && p.listPrice) {
              <p class="text-xs text-slate-500">
                <s>{{ p.listPrice | currency: 'USD' }}</s> −{{ p.discountPercent }}%
              </p>
            }
          </div>
          <app-stock-badge [availability]="p.availability" />
        </div>
        <button
          appButton
          type="button"
          class="mt-2 w-full"
          [disabled]="adding() || p.availability.status === 'out_of_stock'"
          (click)="add.emit(p)"
        >
          {{ adding() ? 'Agregando…' : 'Agregar al carrito' }}
        </button>
      </div>
    </article>
  `,
})
export class ProductCard {
  readonly product = input.required<ProductSummary>();
  readonly adding = input(false);
  readonly add = output<ProductSummary>();
}
