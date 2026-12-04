import { CartLine } from '../core/api/cart.models';

/** Texto para el problema de una línea, con el stock que informa la API. */
export function lineIssueText(line: CartLine): string | null {
  switch (line.issue) {
    case 'PRODUCT_INACTIVE':
      return 'Este producto ya no está a la venta. Quitalo del carrito para continuar.';
    case 'OUT_OF_STOCK':
      return 'Sin stock en este momento. Quitalo del carrito para continuar.';
    case 'INSUFFICIENT_STOCK':
      return `Solo hay ${line.product.availability.availableQty} disponibles. Bajá la cantidad para continuar.`;
    case 'INSUFFICIENT_STOCK_AT_WAREHOUSE':
      return 'La sucursal elegida no tiene stock suficiente para esta línea.';
    default:
      return null;
  }
}
