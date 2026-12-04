import { CurrencyPipe, DatePipe, DecimalPipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { CartStore } from '../core/api/cart.service';
import { Spec } from '../core/api/catalog.models';
import { CatalogService } from '../core/api/catalog.service';
import { toApiError } from '../core/errors';
import { ToastService } from '../shared/toast.service';
import { Button } from '../shared/button';
import { ErrorAlert } from '../shared/error-alert';
import { Spinner } from '../shared/spinner';
import { StockBadge } from '../shared/stock-badge';

/** Máximo por línea del carrito (lo valida el backend; acá solo limita el selector). */
const MAX_PER_LINE = 10;

@Component({
  selector: 'app-product-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    FormsModule,
    CurrencyPipe,
    DatePipe,
    DecimalPipe,
    StockBadge,
    Spinner,
    ErrorAlert,
    Button,
  ],
  template: `
    <a routerLink="/" class="mb-4 inline-block text-sm text-brand-700 hover:underline"
      >← Volver al catálogo</a
    >

    @if (product.error()) {
      <app-error-alert [error]="loadError()" />
    } @else if (product.hasValue()) {
      @let p = product.value();
      <div class="grid gap-8 lg:grid-cols-2">
        <img
          [src]="p.imageUrl"
          [alt]="p.name"
          class="aspect-4/3 w-full rounded-lg border border-slate-200 bg-slate-100 object-cover"
          width="800"
          height="600"
        />

        <section class="flex flex-col gap-3">
          <p class="text-sm uppercase tracking-wide text-slate-500">
            {{ p.brand }} · {{ p.category }}
            @if (p.subcategory) {
              · {{ p.subcategory }}
            }
          </p>
          <h1 class="text-2xl font-bold">{{ p.name }}</h1>
          <p class="text-xs text-slate-500">SKU {{ p.sku }}</p>
          @if (p.rating) {
            <p class="text-sm text-slate-600">
              ★ {{ p.rating | number: '1.1-1' }} ({{ p.reviewCount ?? 0 }} reseñas)
            </p>
          }
          <div class="flex items-center gap-3">
            <p class="text-3xl font-bold">{{ p.currentPrice | currency: 'USD' }}</p>
            @if (p.discountPercent && p.listPrice) {
              <p class="text-sm text-slate-500">
                <s>{{ p.listPrice | currency: 'USD' }}</s> −{{ p.discountPercent }}%
              </p>
            }
          </div>
          <app-stock-badge [availability]="p.availability" />
          @if (p.shortDescription) {
            <p class="text-slate-700">{{ p.shortDescription }}</p>
          }

          @if (p.availability.status !== 'out_of_stock') {
            <div class="mt-2 flex flex-wrap items-end gap-3">
              <label class="flex flex-col gap-1 text-sm">
                Cantidad
                <select [(ngModel)]="quantity" class="rounded-md border border-slate-300 px-3 py-2">
                  @for (n of quantities(); track n) {
                    <option [ngValue]="n">{{ n }}</option>
                  }
                </select>
              </label>
              <button
                appButton
                type="button"
                [disabled]="adding()"
                (click)="addToCart(p.productId)"
              >
                {{ adding() ? 'Agregando…' : 'Agregar al carrito' }}
              </button>
            </div>
          } @else {
            <p class="text-sm text-slate-600">
              Sin stock por ahora. Mirá las alternativas más abajo.
            </p>
          }

          <dl class="mt-4 grid grid-cols-2 gap-x-4 gap-y-1 text-sm">
            <dt class="text-slate-500">Garantía</dt>
            <dd>{{ p.warrantyMonths != null ? p.warrantyMonths + ' meses' : 'sin dato' }}</dd>
            <dt class="text-slate-500">Devoluciones</dt>
            <dd>{{ p.returnDays != null ? p.returnDays + ' días' : 'sin dato' }}</dd>
            <dt class="text-slate-500">Color</dt>
            <dd>{{ p.color ?? 'sin dato' }}</dd>
            <dt class="text-slate-500">Peso</dt>
            <dd>{{ p.weightKg != null ? (p.weightKg | number: '1.0-3') + ' kg' : 'sin dato' }}</dd>
            @if (p.launchDate) {
              <dt class="text-slate-500">Lanzamiento</dt>
              <dd>{{ p.launchDate | date: 'dd/MM/yyyy' }}</dd>
            }
          </dl>
        </section>
      </div>

      @if (p.description) {
        <section class="mt-8">
          <h2 class="mb-2 text-lg font-semibold">Descripción</h2>
          <p class="text-slate-700">{{ p.description }}</p>
        </section>
      }

      @if (p.recommendedFor?.length || p.notRecommendedFor?.length) {
        <section class="mt-6 grid gap-4 sm:grid-cols-2">
          @if (p.recommendedFor?.length) {
            <div>
              <h2 class="mb-1 font-semibold">Recomendado para</h2>
              <ul class="list-inside list-disc text-sm text-slate-700">
                @for (r of p.recommendedFor; track r) {
                  <li>{{ r }}</li>
                }
              </ul>
            </div>
          }
          @if (p.notRecommendedFor?.length) {
            <div>
              <h2 class="mb-1 font-semibold">No recomendado para</h2>
              <ul class="list-inside list-disc text-sm text-slate-700">
                @for (r of p.notRecommendedFor; track r) {
                  <li>{{ r }}</li>
                }
              </ul>
            </div>
          }
        </section>
      }

      @if (specGroups().length) {
        <section class="mt-8">
          <h2 class="mb-2 text-lg font-semibold">Especificaciones</h2>
          <div class="overflow-hidden rounded-lg border border-slate-200 bg-white">
            <table class="w-full text-sm">
              @for (g of specGroups(); track g.group) {
                <tbody>
                  <tr class="bg-slate-100">
                    <th colspan="2" scope="colgroup" class="px-4 py-2 text-left font-semibold">
                      {{ g.group }}
                    </th>
                  </tr>
                  @for (s of g.specs; track s.name) {
                    <tr class="border-t border-slate-100">
                      <th scope="row" class="w-1/2 px-4 py-2 text-left font-normal text-slate-600">
                        {{ s.name }}
                      </th>
                      <td class="px-4 py-2" [class.text-slate-400]="!s.hasValue">
                        {{ specValue(s) }}
                      </td>
                    </tr>
                  }
                </tbody>
              }
            </table>
          </div>
        </section>
      }

      @for (rel of related(); track rel.title) {
        @if (rel.items.length) {
          <section class="mt-8">
            <h2 class="mb-2 text-lg font-semibold">{{ rel.title }}</h2>
            <ul class="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
              @for (r of rel.items; track r.productId) {
                <li class="rounded-lg border border-slate-200 bg-white p-3">
                  <a
                    [routerLink]="['/products', r.productId]"
                    class="font-medium hover:text-brand-700"
                    >{{ r.name }}</a
                  >
                  <p class="text-sm">{{ r.currentPrice | currency: 'USD' }}</p>
                  <app-stock-badge [availability]="r.availability" />
                </li>
              }
            </ul>
          </section>
        }
      }
    } @else {
      <app-spinner label="Cargando producto…" />
    }
  `,
})
export class ProductDetail {
  private readonly cart = inject(CartStore);
  private readonly toast = inject(ToastService);

  /** Parámetro de ruta :productId. */
  readonly productId = input<string>();

  protected readonly product = inject(CatalogService).product(this.productId);
  protected readonly loadError = computed(() =>
    this.product.error() ? toApiError(this.product.error()) : null,
  );

  protected quantity = 1;
  protected readonly adding = signal(false);

  protected readonly quantities = computed(() => {
    const available = this.product.hasValue() ? this.product.value().availability.availableQty : 1;
    return Array.from({ length: Math.max(1, Math.min(MAX_PER_LINE, available)) }, (_, i) => i + 1);
  });

  protected readonly specGroups = computed(() => {
    const specs = this.product.hasValue() ? (this.product.value().specs ?? []) : [];
    const groups = new Map<string, Spec[]>();
    for (const spec of specs) {
      groups.set(spec.group, [...(groups.get(spec.group) ?? []), spec]);
    }
    return [...groups].map(([group, list]) => ({ group, specs: list }));
  });

  protected readonly related = computed(() => {
    const p = this.product.hasValue() ? this.product.value() : null;
    return [
      { title: 'Alternativas', items: p?.alternatives ?? [] },
      { title: 'Accesorios', items: p?.accessories ?? [] },
    ];
  });

  constructor() {
    // Al pasar a otro producto (alternativas, accesorios) el componente se reutiliza.
    effect(() => {
      this.productId();
      untracked(() => {
        this.quantity = 1;
      });
    });
  }

  /** Regla 4: una spec sin valor es "sin dato", nunca "No". */
  protected specValue(spec: Spec): string {
    if (!spec.hasValue) {
      return 'sin dato';
    }
    const value = spec.valueText ?? spec.valueNumber?.toString() ?? '';
    return spec.unit ? `${value} ${spec.unit}` : value;
  }

  protected addToCart(productId: string): void {
    this.adding.set(true);
    const quantity = this.quantity;
    this.cart.add(productId, quantity).subscribe({
      next: () => {
        this.adding.set(false);
        const name = this.product.hasValue() ? this.product.value().name : null;
        this.toast.success(
          quantity > 1 ? `Agregaste ${quantity} unidades al carrito` : 'Agregado al carrito',
          {
            message: name,
            action: { label: 'Ver carrito', link: '/cart' },
          },
        );
      },
      error: (err) => {
        this.adding.set(false);
        this.toast.error(toApiError(err));
        this.product.reload();
      },
    });
  }
}
