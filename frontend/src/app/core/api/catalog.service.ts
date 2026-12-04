import { httpResource } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { Category, ProductDetail, ProductPage, ProductQuery, Warehouse } from './catalog.models';

/**
 * Lecturas del catálogo como resources: se recargan solas cuando cambian los signals de entrada.
 * Los métodos crean el resource, así que se llaman en un contexto de inyección (inicializador de campo).
 */
@Injectable({ providedIn: 'root' })
export class CatalogService {
  categories() {
    return httpResource<Category[]>(() => '/api/categories', { defaultValue: [] });
  }

  warehouses() {
    return httpResource<Warehouse[]>(() => '/api/warehouses', { defaultValue: [] });
  }

  products(query: () => ProductQuery) {
    return httpResource<ProductPage>(() => ({ url: '/api/products', params: toParams(query()) }));
  }

  /** Detalle por id; sin id no hace la request. */
  product(productId: () => string | undefined) {
    return httpResource<ProductDetail>(() => {
      const id = productId();
      return id ? `/api/products/${encodeURIComponent(id)}` : undefined;
    });
  }
}

/** Solo los parámetros con valor, para no mandar `q=` ni `inStock=false`. */
export function toParams(query: ProductQuery): Record<string, string | number | boolean> {
  const params: Record<string, string | number | boolean> = {};
  for (const [key, value] of Object.entries(query)) {
    if (value !== undefined && value !== null && value !== '' && value !== false) {
      params[key] = value as string | number | boolean;
    }
  }
  return params;
}
