import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  signal,
} from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { CartStore } from '../core/api/cart.service';
import { ProductQuery, ProductSort, ProductSummary } from '../core/api/catalog.models';
import { CatalogService } from '../core/api/catalog.service';
import { toApiError } from '../core/errors';
import { ToastService } from '../shared/toast.service';
import { Button } from '../shared/button';
import { ErrorAlert } from '../shared/error-alert';
import { Spinner } from '../shared/spinner';
import { ProductCard } from './product-card';

const PAGE_SIZE = 24;
const SORTS: { value: ProductSort; label: string }[] = [
  { value: 'relevance', label: 'Relevancia' },
  { value: 'price_asc', label: 'Menor precio' },
  { value: 'price_desc', label: 'Mayor precio' },
  { value: 'rating', label: 'Mejor calificados' },
];

/** Catálogo con filtros. Los filtros viven en la URL (query params), así se pueden compartir y volver atrás. */
@Component({
  selector: 'app-product-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, ProductCard, Spinner, ErrorAlert, Button],
  template: `
    <h1 class="mb-4 text-2xl font-bold">Catálogo</h1>

    <form
      [formGroup]="form"
      (ngSubmit)="search()"
      class="mb-6 grid gap-3 rounded-lg border border-slate-200 bg-white p-4 sm:grid-cols-2 lg:grid-cols-6"
      role="search"
    >
      <label class="flex flex-col gap-1 text-sm lg:col-span-2">
        Buscar
        <input
          formControlName="q"
          type="search"
          maxlength="200"
          placeholder="Nombre, marca o característica (en inglés)"
          class="rounded-md border border-slate-300 px-3 py-2"
        />
      </label>
      <label class="flex flex-col gap-1 text-sm">
        Categoría
        <select formControlName="category" class="rounded-md border border-slate-300 px-3 py-2">
          <option value="">Todas</option>
          @for (c of categoryOptions(); track c.categoryId) {
            <option [value]="c.categoryId">{{ c.name }}</option>
          }
        </select>
      </label>
      <label class="flex flex-col gap-1 text-sm">
        Precio mínimo (USD)
        <input
          formControlName="minPrice"
          type="number"
          min="0"
          step="1"
          class="rounded-md border border-slate-300 px-3 py-2"
        />
      </label>
      <label class="flex flex-col gap-1 text-sm">
        Precio máximo (USD)
        <input
          formControlName="maxPrice"
          type="number"
          min="0"
          step="1"
          class="rounded-md border border-slate-300 px-3 py-2"
        />
      </label>
      <label class="flex flex-col gap-1 text-sm">
        Ordenar por
        <select formControlName="sort" class="rounded-md border border-slate-300 px-3 py-2">
          @for (s of sorts; track s.value) {
            <option [value]="s.value">{{ s.label }}</option>
          }
        </select>
      </label>
      <div class="flex flex-wrap items-center gap-4 sm:col-span-2 lg:col-span-6">
        <label class="flex items-center gap-2 text-sm">
          <input formControlName="inStock" type="checkbox" class="size-4" />
          Solo con stock
        </label>
        <button appButton type="submit">Buscar</button>
        <button appButton variant="secondary" type="button" (click)="reset()">Limpiar</button>
      </div>
    </form>

    @if (products.error()) {
      <app-error-alert [error]="loadError()" />
    } @else if (products.hasValue()) {
      @let page = products.value();
      <p class="mb-3 text-sm text-slate-600" aria-live="polite">
        {{ page.total }} {{ page.total === 1 ? 'producto' : 'productos' }}
      </p>
      @if (page.items.length === 0) {
        <p class="rounded-lg border border-dashed border-slate-300 p-8 text-center text-slate-600">
          No encontramos productos con esos filtros. Probá con menos filtros o con otras palabras.
        </p>
      } @else {
        <ul class="grid gap-4 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4">
          @for (p of page.items; track p.productId) {
            <li>
              <app-product-card
                [product]="p"
                [adding]="addingId() === p.productId"
                (add)="addToCart($event)"
              />
            </li>
          }
        </ul>
        <nav class="mt-6 flex items-center justify-center gap-4" aria-label="Paginación">
          <button
            appButton
            variant="secondary"
            type="button"
            [disabled]="page.page <= 1"
            (click)="goToPage(page.page - 1)"
          >
            Anterior
          </button>
          <span class="text-sm">Página {{ page.page }} de {{ lastPage() }}</span>
          <button
            appButton
            variant="secondary"
            type="button"
            [disabled]="page.page >= lastPage()"
            (click)="goToPage(page.page + 1)"
          >
            Siguiente
          </button>
        </nav>
      }
    } @else {
      <app-spinner label="Cargando productos…" />
    }
  `,
})
export class ProductList {
  private readonly router = inject(Router);
  private readonly cart = inject(CartStore);
  private readonly toast = inject(ToastService);
  private readonly catalog = inject(CatalogService);

  // Query params (withComponentInputBinding).
  readonly q = input<string>();
  readonly category = input<string>();
  readonly minPrice = input<string>();
  readonly maxPrice = input<string>();
  readonly inStock = input<string>();
  readonly sort = input<string>();
  readonly page = input<string>();

  protected readonly sorts = SORTS;
  private readonly categories = this.catalog.categories();
  protected readonly categoryOptions = computed(() =>
    this.categories.hasValue() ? this.categories.value() : [],
  );

  protected readonly query = computed<ProductQuery>(() => ({
    q: this.q() || undefined,
    category: this.category() || undefined,
    minPrice: toNumber(this.minPrice()),
    maxPrice: toNumber(this.maxPrice()),
    inStock: this.inStock() === 'true',
    sort: SORTS.some((s) => s.value === this.sort()) ? (this.sort() as ProductSort) : undefined,
    page: Math.max(1, toNumber(this.page()) ?? 1),
    pageSize: PAGE_SIZE,
  }));

  protected readonly products = this.catalog.products(this.query);
  protected readonly loadError = computed(() =>
    this.products.error() ? toApiError(this.products.error()) : null,
  );
  protected readonly lastPage = computed(() =>
    this.products.hasValue() ? Math.max(1, Math.ceil(this.products.value().total / PAGE_SIZE)) : 1,
  );

  protected readonly addingId = signal<string | null>(null);

  protected readonly form = inject(NonNullableFormBuilder).group({
    q: '',
    category: '',
    minPrice: '',
    maxPrice: '',
    inStock: false,
    sort: 'relevance' as ProductSort,
  });

  constructor() {
    // La URL manda: si cambia (navegación, atrás), el formulario la refleja.
    effect(() => {
      const query = this.query();
      this.form.setValue(
        {
          q: query.q ?? '',
          category: query.category ?? '',
          minPrice: query.minPrice?.toString() ?? '',
          maxPrice: query.maxPrice?.toString() ?? '',
          inStock: query.inStock ?? false,
          sort: query.sort ?? 'relevance',
        },
        { emitEvent: false },
      );
    });
  }

  protected search(): void {
    const v = this.form.getRawValue();
    this.navigate({
      q: v.q.trim() || null,
      category: v.category || null,
      minPrice: v.minPrice === '' ? null : v.minPrice,
      maxPrice: v.maxPrice === '' ? null : v.maxPrice,
      inStock: v.inStock ? 'true' : null,
      sort: v.sort === 'relevance' ? null : v.sort,
      page: null,
    });
  }

  protected reset(): void {
    this.router.navigate([], { queryParams: {} });
  }

  protected goToPage(page: number): void {
    this.navigate({ page: page > 1 ? page : null }, 'merge');
  }

  protected addToCart(product: ProductSummary): void {
    this.addingId.set(product.productId);
    this.cart.add(product.productId, 1).subscribe({
      next: () => {
        this.addingId.set(null);
        this.toast.success('Agregado al carrito', {
          message: product.name,
          action: { label: 'Ver carrito', link: '/cart' },
        });
      },
      error: (err) => {
        this.addingId.set(null);
        this.toast.error(toApiError(err));
        // El stock pudo cambiar: se vuelve a pedir la página para mostrarlo actualizado.
        this.products.reload();
      },
    });
  }

  private navigate(queryParams: Record<string, string | number | null>, handling?: 'merge'): void {
    this.router.navigate([], { queryParams, queryParamsHandling: handling ?? '' });
  }
}

function toNumber(value: string | undefined): number | undefined {
  if (value === undefined || value === '') {
    return undefined;
  }
  const n = Number(value);
  return Number.isFinite(n) ? n : undefined;
}
