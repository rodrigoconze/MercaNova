// Tipos de la API de catálogo, alineados a mano con docs/openapi.yaml.

/** Schema Availability. */
export interface Availability {
  availableQty: number;
  status: 'in_stock' | 'low_stock' | 'out_of_stock';
}

/** Schema Category. */
export interface Category {
  categoryId: string;
  name: string;
  subcategories: { subcategoryId: string; name: string }[];
}

/** Schema Warehouse. */
export interface Warehouse {
  warehouseId: string;
  name: string;
  city: string;
  department?: string | null;
  pickupEnabled: boolean;
}

/** Schema ProductSummary. */
export interface ProductSummary {
  productId: string;
  sku: string;
  name: string;
  brand: string;
  category: string;
  /** En auriculares es el valor de la spec Form Factor; null = sin dato. */
  subcategory?: string | null;
  shortDescription?: string | null;
  keyFeatures?: string[];
  imageUrl?: string | null;
  rating?: number | null;
  reviewCount?: number | null;
  currentPrice: number;
  listPrice?: number;
  discountPercent?: number;
  availability: Availability;
}

/** Schema ProductPage. */
export interface ProductPage {
  items: ProductSummary[];
  page: number;
  pageSize: number;
  total: number;
}

/** Schema Spec. hasValue = false es "sin dato" (no significa "No"). */
export interface Spec {
  group: string;
  name: string;
  hasValue: boolean;
  valueText: string | null;
  valueNumber: number | null;
  unit: string | null;
}

/** Schema ProductDetail. */
export interface ProductDetail extends ProductSummary {
  description?: string | null;
  recommendedFor?: string[];
  notRecommendedFor?: string[];
  color?: string | null;
  weightKg?: number | null;
  dimensionsCm?: { width?: number | null; height?: number | null; depth?: number | null } | null;
  warrantyMonths?: number | null;
  returnDays?: number | null;
  launchDate?: string | null;
  specs?: Spec[];
  alternatives?: ProductSummary[];
  accessories?: ProductSummary[];
  priceUpdatedAt?: string;
}

export type ProductSort = 'relevance' | 'price_asc' | 'price_desc' | 'rating';

/** Query params de GET /api/products. */
export interface ProductQuery {
  q?: string;
  category?: string;
  brand?: string;
  minPrice?: number;
  maxPrice?: number;
  inStock?: boolean;
  sort?: ProductSort;
  page?: number;
  pageSize?: number;
}
