// Tipos de la API del carrito, alineados a mano con docs/openapi.yaml.
import { ProductSummary, Warehouse } from './catalog.models';

export type CartLineIssue =
  'INSUFFICIENT_STOCK' | 'OUT_OF_STOCK' | 'PRODUCT_INACTIVE' | 'INSUFFICIENT_STOCK_AT_WAREHOUSE';

/** Schema CartLine. */
export interface CartLine {
  product: ProductSummary;
  quantity: number;
  unitPrice: number;
  lineTotal: number;
  issue?: CartLineIssue | null;
  /** Solo con issue INSUFFICIENT_STOCK_AT_WAREHOUSE en el preview: sucursales que cubren la línea. */
  pickupAlternatives?: Warehouse[];
}

/** Schema Cart. */
export interface Cart {
  lines: CartLine[];
  itemCount: number;
  subtotal: number;
  currency: 'USD';
}
