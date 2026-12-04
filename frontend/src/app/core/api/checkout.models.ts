// Tipos de la API de checkout y órdenes, alineados a mano con docs/openapi.yaml.
import { CartLine } from './cart.models';

export type FulfillmentMethod = 'SHIPPING' | 'PICKUP';

/** Schema Customer. */
export interface Customer {
  fullName: string;
  email: string;
  phone: string;
}

export interface ShippingAddress {
  street: string;
  city?: string | null;
  department?: string | null;
  notes?: string | null;
}

/** Schema Fulfillment. */
export interface Fulfillment {
  method: FulfillmentMethod;
  shippingAddress?: ShippingAddress | null;
  pickupWarehouseId?: string | null;
}

/** Schema CheckoutRequest. */
export interface CheckoutRequest {
  customer: Customer;
  fulfillment: Fulfillment;
}

/** Schema CheckoutPreview. */
export interface CheckoutPreview {
  previewId: string;
  lines: CartLine[];
  subtotal: number;
  shippingCost: number;
  total: number;
  currency?: 'USD';
  customer?: Customer;
  fulfillment?: Fulfillment;
  canConfirm: boolean;
  paymentNote?: string;
  expiresAt: string;
}

/** Schema OrderSummary. */
export interface OrderSummary {
  orderNumber: string;
  createdAt: string;
  status: 'CONFIRMED';
  total: number;
  itemCount: number;
  fulfillmentMethod?: FulfillmentMethod;
}

export interface OrderAllocation {
  warehouseId: string;
  warehouseName: string;
  quantity: number;
}

export interface OrderItem {
  productId: string;
  sku: string;
  productName: string;
  unitPrice: number;
  quantity: number;
  lineTotal: number;
  allocations: OrderAllocation[];
}

/** Schema Order. */
export interface Order extends OrderSummary {
  customer?: Customer;
  fulfillment?: Fulfillment;
  subtotal?: number;
  shippingCost?: number;
  currency?: string;
  items?: OrderItem[];
}
